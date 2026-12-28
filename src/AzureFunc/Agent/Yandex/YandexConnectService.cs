using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace GarageGroup.Internal.Timesheet;

internal sealed class YandexConnectService(YandexConnectOption? option, ILogger<YandexConnectService> logger, YandexConnectStore? connections = null) : IDisposable
{
    private static readonly Uri McpEndpoint = new("https://mcp.wiki.yandex.net");
    private static readonly Uri IdentityEndpoint = new("https://api.wiki.yandex.net/v1/users/me");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(45);

    private readonly HttpClientHandler httpHandler = new() { AllowAutoRedirect = false, UseCookies = false };
    private readonly YandexCliTokenProvider? tokens = option is null ? null : new(option.YcExecutable);

    internal async Task<YandexConnectReply> ReadAsync(ChatUpdate update, string? slug, CancellationToken cancellationToken)
    {
        if (FindSenderId(option, update) is not long senderId || option is null || tokens is null)
        {
            return new(YandexConnectStatus.Unavailable);
        }

        if (string.IsNullOrWhiteSpace(slug) || slug.Length > 500 ||
            slug.Any(static character => char.IsWhiteSpace(character) || character is '?' or '#' or ':'))
        {
            return new(YandexConnectStatus.Usage);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        var requestToken = timeout.Token;

        try
        {
            var connection = connections is null ? null : await connections.GetConnectionAsync(senderId, requestToken).ConfigureAwait(false);
            if (connection is null)
            {
                // No active binding yet: the command offers the Connect Yandex button instead.
                return new(YandexConnectStatus.Reconnect);
            }

            var token = await tokens.GetAsync(YandexConnectStore.GetProfileName(senderId), requestToken, connection.Home).ConfigureAwait(false);
            if (token is null)
            {
                return new(YandexConnectStatus.Reconnect);
            }

            using var httpClient = new HttpClient(httpHandler, disposeHandler: false);
            var identity = await ReadIdentityAsync(httpClient, option, token, requestToken).ConfigureAwait(false);
            if (identity.Status is not YandexConnectStatus.Success)
            {
                return new(identity.Status);
            }

            if (identity.Matches(connection.CloudUid) is false)
            {
                return new(YandexConnectStatus.Reconnect);
            }

            var transport = new HttpClientTransport(
                new()
                {
                    Endpoint = McpEndpoint,
                    Name = "Yandex Wiki",
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Authorization"] = "Bearer " + token,
                        ["X-Cloud-Org-Id"] = option.OrganizationId
                    }
                },
                httpClient,
                ownsHttpClient: false);

            await using var client = await McpClient.CreateAsync(transport, cancellationToken: requestToken).ConfigureAwait(false);
            var tools = await client.ListToolsAsync(cancellationToken: requestToken).ConfigureAwait(false);
            var tool = tools.FirstOrDefault(tool => IsPageReadTool(option.Wiki.PageReadTool, tool.ProtocolTool));
            if (tool is null || tool.JsonSchema.ValueKind is not JsonValueKind.Object ||
                tool.JsonSchema.TryGetProperty("properties", out var properties) is false ||
                properties.ValueKind is not JsonValueKind.Object || properties.TryGetProperty("slug", out _) is false)
            {
                return new(YandexConnectStatus.Failed);
            }

            var arguments = new Dictionary<string, object?> { ["slug"] = slug };
            if (properties.TryGetProperty("fields", out _))
            {
                arguments["fields"] = "content";
            }

            var result = await tool.CallAsync(arguments, cancellationToken: requestToken).ConfigureAwait(false);
            var page = GetPageText(result);
            return page is null ? new(YandexConnectStatus.PageUnavailable) : new(YandexConnectStatus.Success, page);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || cancellationToken.IsCancellationRequested is false)
        {
            // HTTP and CLI diagnostics can contain bearer tokens or private page details.
            logger.LogWarning("A Wiki pilot read failed ({FailureType})", exception.GetType().Name);
            return new(YandexConnectStatus.Failed);
        }
    }

    // Any Telegram sender in a private chat with the bot can use the pilot; the user list is not configured.
    internal static long? FindSenderId(YandexConnectOption? option, ChatUpdate update)
    {
        if (option is null || update.Chat.Type is not BotChatType.Private ||
            update.Message is not { From: { IsBot: false } sender } message ||
            message.Chat.Type is not BotChatType.Private || update.Chat.Id != message.Chat.Id)
        {
            return null;
        }

        return sender.Id;
    }

    internal static bool IsPageReadTool(string name, Tool tool)
        =>
        string.Equals(name, tool.Name, StringComparison.Ordinal) &&
        tool.Annotations is not { ReadOnlyHint: false } &&
        tool.Annotations is not { DestructiveHint: true };

    internal static string? GetPageText(CallToolResult result)
    {
        if (result.IsError is true)
        {
            return null;
        }

        if (result.Content is [TextContentBlock text])
        {
            // Yandex may return an error object with isError=false.
            using var document = JsonDocument.Parse(text.Text);
            return ReadPageText(document.RootElement);
        }

        return result.StructuredContent is { } page ? ReadPageText(page) : null;
    }

    public void Dispose()
    {
        tokens?.Dispose();
        httpHandler.Dispose();
    }

    internal static async Task<YandexConnectIdentity> ReadIdentityAsync(
        HttpClient httpClient, YandexConnectOption yandex, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, IdentityEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Cloud-Org-Id", yandex.OrganizationId);

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode is false)
        {
            return new(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? YandexConnectStatus.Reconnect
                : YandexConnectStatus.Failed);
        }

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var identity = ParseIdentity(document.RootElement);
        return identity.CloudUid is { Length: > 0 } cloudUid
            ? new(YandexConnectStatus.Success, cloudUid, identity.Username)
            : new(YandexConnectStatus.Reconnect);
    }

    // The Wiki current-user response keeps the Yandex login in "username" and the cloud identity in "identity.cloud_uid".
    // Empty values are treated as missing: the API schema allows null and empty strings.
    internal static (string? CloudUid, string? Username) ParseIdentity(JsonElement user)
    {
        string? cloudUid = null;
        string? username = null;
        if (user.ValueKind is JsonValueKind.Object)
        {
            if (user.TryGetProperty("identity", out var identity) && identity.ValueKind is JsonValueKind.Object &&
                identity.TryGetProperty("cloud_uid", out var uid) && uid.ValueKind is JsonValueKind.String)
            {
                cloudUid = uid.GetString() is { Length: > 0 } value ? value : null;
            }

            if (user.TryGetProperty("username", out var login) && login.ValueKind is JsonValueKind.String)
            {
                username = login.GetString() is { Length: > 0 } value ? value : null;
            }
        }

        return (cloudUid, username);
    }

    private static string? ReadPageText(JsonElement page)
    {
        if (page.ValueKind is not JsonValueKind.Object || page.TryGetProperty("error", out _) ||
            page.TryGetProperty("error_code", out _) || page.TryGetProperty("content", out var content) is false ||
            content.ValueKind is not JsonValueKind.String || string.IsNullOrWhiteSpace(content.GetString()))
        {
            return null;
        }

        var title = page.TryGetProperty("title", out var heading) && heading.ValueKind is JsonValueKind.String ? heading.GetString() : null;
        return string.IsNullOrWhiteSpace(title) ? content.GetString() : string.Concat(title, "\n\n", content.GetString());
    }
}

internal enum YandexConnectStatus
{
    Unavailable,
    Usage,
    Reconnect,
    PageUnavailable,
    Failed,
    Success
}

internal sealed record class YandexConnectIdentity(YandexConnectStatus Status, string? CloudUid = null, string? Username = null)
{
    // A connected sender must present the exact cloud_uid stored in the active connection row.
    internal bool Matches(string? cloudUid)
        => CloudUid is { Length: > 0 } && string.Equals(CloudUid, cloudUid, StringComparison.Ordinal);
}

internal sealed record class YandexConnectReply(YandexConnectStatus Status, string? Text = null);
