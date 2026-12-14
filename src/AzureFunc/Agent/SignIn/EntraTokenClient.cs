using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

// The application authenticates with a client assertion: a Managed Identity token that is registered as a federated credential.
// For a local run it authenticates with a client secret instead
internal sealed class EntraTokenClient(
    HttpClient httpClient,
    AgentSignInOption option,
    Func<CancellationToken, ValueTask<string>>? clientAssertionProvider,
    ILogger? logger = null)
    : IEntraTokenClient
{
    internal const string ClientAssertionScope = "api://AzureADTokenExchange/.default";

    private const string ClientAssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    // Entra sometimes answers a valid refresh request with this error after several seconds, and accepts the same
    // refresh token in the next request. No other rejected request is sent again
    private const string ServiceFailureCode = "AADSTS1100001";

    internal TimeSpan RefreshRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    public ValueTask<EntraTokenSet> RedeemCodeAsync(string code, string codeVerifier, string scope, CancellationToken cancellationToken)
        =>
        SendAsync(
            new()
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["code_verifier"] = codeVerifier,
                ["redirect_uri"] = option.RedirectUri.AbsoluteUri,
                ["scope"] = scope
            },
            cancellationToken);

    public async ValueTask<EntraTokenSet> RefreshAsync(string refreshToken, string scope, CancellationToken cancellationToken)
    {
        try
        {
            return await SendRefreshAsync(refreshToken, scope, cancellationToken).ConfigureAwait(false);
        }
        catch (EntraTokenException exception) when (exception.IsServiceFailure)
        {
            logger?.LogWarning(exception, "The token service has failed to refresh a token. The request will be sent once more");
        }

        await Task.Delay(RefreshRetryDelay, cancellationToken).ConfigureAwait(false);

        try
        {
            var tokenSet = await SendRefreshAsync(refreshToken, scope, cancellationToken).ConfigureAwait(false);
            logger?.LogInformation("The repeated token refresh request has succeeded");

            return tokenSet;
        }
        catch (EntraTokenException exception) when (exception.IsServiceFailure)
        {
            logger?.LogWarning(exception, "The repeated token refresh request has failed with the same error of the token service");
            throw;
        }
    }

    private ValueTask<EntraTokenSet> SendRefreshAsync(string refreshToken, string scope, CancellationToken cancellationToken)
        =>
        SendAsync(
            new()
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["scope"] = scope
            },
            cancellationToken);

    private async ValueTask<EntraTokenSet> SendAsync(Dictionary<string, string> parameters, CancellationToken cancellationToken)
    {
        parameters["client_id"] = option.ClientId;

        if (string.IsNullOrEmpty(option.ClientSecret) is false)
        {
            parameters["client_secret"] = option.ClientSecret;
        }
        else if (clientAssertionProvider is not null)
        {
            parameters["client_assertion_type"] = ClientAssertionType;
            parameters["client_assertion"] = await clientAssertionProvider.Invoke(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException("Neither a client secret nor a client assertion provider is configured.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"https://login.microsoftonline.com/{Uri.EscapeDataString(option.TenantId)}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(parameters)
        };

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        TokenJson? token;
        try
        {
            token = JsonSerializer.Deserialize<TokenJson>(content, JsonSerializerOptions.Web);
        }
        catch (JsonException exception)
        {
            throw new EntraTokenException(
                $"The token endpoint has returned an unexpected response with the status {(int)response.StatusCode}.",
                isGrantInvalid: false,
                exception);
        }

        if (response.IsSuccessStatusCode is false || string.IsNullOrEmpty(token?.AccessToken))
        {
            // The description is logged by the caller; it never contains tokens
            throw new EntraTokenException(
                $"The token request has failed: {token?.Error}. {token?.ErrorDescription}",
                isGrantInvalid: string.Equals(token?.Error, "invalid_grant", StringComparison.Ordinal) ||
                    string.Equals(token?.Error, "interaction_required", StringComparison.Ordinal))
            {
                IsServiceFailure = token?.ErrorDescription?.Contains(ServiceFailureCode, StringComparison.Ordinal) is true
            };
        }

        return new(token.AccessToken, token.RefreshToken, TimeSpan.FromSeconds(token.ExpiresIn))
        {
            IdToken = token.IdToken
        };
    }

    private sealed record class TokenJson
    {
        [System.Text.Json.Serialization.JsonPropertyName("access_token")]
        public string? AccessToken { get; init; }

        [System.Text.Json.Serialization.JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }

        [System.Text.Json.Serialization.JsonPropertyName("id_token")]
        public string? IdToken { get; init; }

        [System.Text.Json.Serialization.JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }

        [System.Text.Json.Serialization.JsonPropertyName("error")]
        public string? Error { get; init; }

        [System.Text.Json.Serialization.JsonPropertyName("error_description")]
        public string? ErrorDescription { get; init; }
    }
}
