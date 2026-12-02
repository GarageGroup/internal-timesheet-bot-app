using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal sealed class AgentSignInService(
    AgentSignInOption option,
    string signInAudience,
    IAgentSignInStore store,
    IEntraTokenClient tokenClient,
    IAgentTokenProtector protector,
    IAgentUserBinder userBinder,
    TimeProvider timeProvider,
    ILogger logger)
    : IAgentSignInService, IAgentUserTokenProvider
{
    private static readonly TimeSpan AccessTokenReserve = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<(long UserId, string Scope), CachedAccessToken> accessTokens = new();

    public async ValueTask<Uri> CreateSignInUrlAsync(AgentSignInRequest request, CancellationToken cancellationToken)
    {
        var state = CreateRandomValue();
        var codeVerifier = CreateRandomValue();

        await store.SavePendingAsync(
            new(
                State: state,
                User: request.User,
                UserDisplayName: request.UserDisplayName,
                CodeVerifier: codeVerifier,
                Locale: request.Locale,
                SourceUpdateJson: request.SourceUpdateJson,
                ExpiresAt: timeProvider.GetUtcNow().Add(option.PendingTtl)),
            cancellationToken).ConfigureAwait(false);

        var codeChallenge = ToBase64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

        // The code is returned in the request body: API Management overrides the 'code' query parameter with the function key
        var builder = new StringBuilder("https://login.microsoftonline.com/")
            .Append(Uri.EscapeDataString(option.TenantId))
            .Append("/oauth2/v2.0/authorize?response_type=code&response_mode=form_post&prompt=select_account")
            .Append("&client_id=").Append(Uri.EscapeDataString(option.ClientId))
            .Append("&redirect_uri=").Append(Uri.EscapeDataString(option.RedirectUri.AbsoluteUri))
            .Append("&scope=").Append(Uri.EscapeDataString(GetSignInScope()))
            .Append("&state=").Append(state)
            .Append("&code_challenge_method=S256&code_challenge=").Append(codeChallenge);

        return new(builder.ToString());
    }

    public async ValueTask SetSignInMessageAsync(Uri signInUrl, int messageId, CancellationToken cancellationToken)
    {
        var state = HttpUtility.ParseQueryString(signInUrl.Query)["state"];
        if (string.IsNullOrEmpty(state))
        {
            return;
        }

        var pending = await store.GetPendingAsync(state, cancellationToken).ConfigureAwait(false);
        if (pending is not null)
        {
            await store.SavePendingAsync(pending with { SignInMessageId = messageId }, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask<AgentPendingSignIn?> FindPendingAsync(string state, CancellationToken cancellationToken)
    {
        var pending = await store.GetPendingAsync(state, cancellationToken).ConfigureAwait(false);
        if (pending is null)
        {
            return null;
        }

        if (pending.ExpiresAt > timeProvider.GetUtcNow())
        {
            return pending;
        }

        await store.DeletePendingAsync(state, cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async ValueTask<AgentSignInResult> CompleteAsync(string state, string code, CancellationToken cancellationToken)
    {
        var pending = await FindPendingAsync(state, cancellationToken).ConfigureAwait(false);
        if (pending is null)
        {
            return new(null, AgentSignInFailure.LinkInvalid);
        }

        // The link is one-time: it is removed even if the code exchange fails
        await store.DeletePendingAsync(state, cancellationToken).ConfigureAwait(false);

        var userId = pending.User.TelegramUserId;

        EntraTokenSet tokenSet;
        try
        {
            tokenSet = await tokenClient.RedeemCodeAsync(code, pending.CodeVerifier, GetSignInScope(), cancellationToken).ConfigureAwait(false);
        }
        catch (EntraTokenException exception)
        {
            logger.LogWarning(exception, "Failed to redeem the authorization code of the Telegram user {userId}", userId);
            return new(null, AgentSignInFailure.LinkInvalid);
        }

        if (string.IsNullOrEmpty(tokenSet.RefreshToken))
        {
            logger.LogError("The token endpoint has not returned a refresh token. The offline_access scope must be granted");
            return new(null, AgentSignInFailure.Unknown);
        }

        // Entra adds the object identifier to an ID token only for the profile scope, but always to an access token of a user
        if ((GetEntraObjectId(tokenSet.IdToken) ?? GetEntraObjectId(tokenSet.AccessToken)) is not Guid entraObjectId)
        {
            logger.LogError("Neither the ID token nor the access token contains the object identifier of the user");
            return new(null, AgentSignInFailure.Unknown);
        }

        AgentUserBindingStatus bindingStatus;
        try
        {
            bindingStatus = await userBinder.BindAsync(new(entraObjectId, userId), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Failed to bind the Telegram user {userId} to the user {entraObjectId}", userId, entraObjectId);
            return new(null, AgentSignInFailure.Unknown);
        }

        if (bindingStatus is not AgentUserBindingStatus.Bound)
        {
            logger.LogWarning(
                "The Telegram user {userId} was not bound to the user {entraObjectId}: {bindingStatus}", userId, entraObjectId, bindingStatus);

            return new(
                null,
                bindingStatus is AgentUserBindingStatus.UserNotFound
                    ? AgentSignInFailure.UserNotFound
                    : AgentSignInFailure.TelegramUserAlreadyLinked);
        }

        await SaveTokensAsync(userId, GetScope(signInAudience), tokenSet, cancellationToken).ConfigureAwait(false);
        return new(pending);
    }

    public async ValueTask SignOutAsync(long telegramUserId, CancellationToken cancellationToken)
    {
        RemoveCachedTokens(telegramUserId);
        await store.DeleteRefreshTokenAsync(telegramUserId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string?> GetAccessTokenAsync(AgentUserContext user, string audience, CancellationToken cancellationToken)
    {
        var scope = GetScope(audience);
        var userId = user.TelegramUserId;

        if (accessTokens.TryGetValue((userId, scope), out var cached) && cached.ExpiresAt > timeProvider.GetUtcNow())
        {
            return cached.Value;
        }

        var protectedRefreshToken = await store.GetRefreshTokenAsync(userId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(protectedRefreshToken))
        {
            return null;
        }

        var refreshToken = protector.Unprotect(protectedRefreshToken, userId);
        if (string.IsNullOrEmpty(refreshToken))
        {
            logger.LogWarning("The stored refresh token of the Telegram user {userId} could not be decrypted", userId);
            await SignOutAsync(userId, cancellationToken).ConfigureAwait(false);

            return null;
        }

        EntraTokenSet tokenSet;
        try
        {
            tokenSet = await tokenClient.RefreshAsync(refreshToken, scope + " offline_access", cancellationToken).ConfigureAwait(false);
        }
        catch (EntraTokenException exception) when (exception.IsGrantInvalid)
        {
            logger.LogInformation(exception, "The refresh token of the Telegram user {userId} is no longer valid", userId);
            await SignOutAsync(userId, cancellationToken).ConfigureAwait(false);

            return null;
        }

        await SaveTokensAsync(userId, scope, tokenSet, cancellationToken).ConfigureAwait(false);
        return tokenSet.AccessToken;
    }

    private async ValueTask SaveTokensAsync(long userId, string scope, EntraTokenSet tokenSet, CancellationToken cancellationToken)
    {
        // Entra rotates refresh tokens, so the latest one replaces the stored value
        if (string.IsNullOrEmpty(tokenSet.RefreshToken) is false)
        {
            await store.SaveRefreshTokenAsync(userId, protector.Protect(tokenSet.RefreshToken, userId), cancellationToken).ConfigureAwait(false);
        }

        var lifetime = tokenSet.ExpiresIn - AccessTokenReserve;
        if (lifetime > TimeSpan.Zero)
        {
            accessTokens[(userId, scope)] = new(tokenSet.AccessToken, timeProvider.GetUtcNow().Add(lifetime));
        }
    }

    private void RemoveCachedTokens(long userId)
    {
        foreach (var key in accessTokens.Keys)
        {
            if (key.UserId == userId)
            {
                _ = accessTokens.TryRemove(key, out _);
            }
        }
    }

    private string GetSignInScope()
        =>
        "openid offline_access " + GetScope(signInAudience);

    private static string GetScope(string audience)
        =>
        audience.TrimEnd('/') + "/.default";

    // The tokens come directly from the token endpoint over TLS, so their signature does not have to be validated
    private static Guid? GetEntraObjectId(string? token)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 3 })
        {
            return null;
        }

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');

            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));

            return document.RootElement.ValueKind is JsonValueKind.Object &&
                document.RootElement.TryGetProperty("oid", out var oid) &&
                oid.ValueKind is JsonValueKind.String &&
                Guid.TryParse(oid.GetString(), out var objectId)
                    ? objectId
                    : null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    private static string CreateRandomValue()
        =>
        ToBase64Url(RandomNumberGenerator.GetBytes(32));

    private static string ToBase64Url(byte[] value)
        =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record class CachedAccessToken(string Value, DateTimeOffset ExpiresAt);
}
