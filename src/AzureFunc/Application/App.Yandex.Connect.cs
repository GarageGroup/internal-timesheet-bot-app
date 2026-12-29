using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Resources;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Web;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

public static class YandexConnectFunctions
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly ResourceManager Messages = new("GarageGroup.Internal.Timesheet.Resources.AgentMessage", typeof(AgentMessageResource).Assembly);

    [Function(nameof(YandexConnectLaunch))]
    public static async Task<HttpResponseData> YandexConnectLaunch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "wiki-connect")] HttpRequestData request,
        FunctionContext context)
    {
        if (GetStore(context) is null || request.Url.Scheme != Uri.UriSchemeHttps)
        {
            return Response(request, HttpStatusCode.NotFound);
        }

        var language = HttpUtility.ParseQueryString(request.Url.Query)["lang"] == "ru" ? "ru" : "en";
        var locale = CultureInfo.GetCultureInfo(language);
        var title = WebUtility.HtmlEncode(Messages.GetString("YandexConnectButton", locale));
        var text = WebUtility.HtmlEncode(Messages.GetString("YandexConnectBrowser", locale));
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        var response = Response(request, HttpStatusCode.OK);
        response.Headers.Add("Content-Type", "text/html; charset=utf-8");
        response.Headers.Add("Content-Security-Policy", $"default-src 'none'; script-src 'nonce-{nonce}'; frame-ancestors 'none'; base-uri 'none'");
        await response.WriteStringAsync($$"""
            <!doctype html><html lang="{{language}}"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <title>{{title}}</title><main><h1>{{title}}</h1><p>{{text}}</p><a id="open" hidden>{{title}}</a></main>
            <script nonce="{{nonce}}">
              const code = location.hash.slice(1);
              history.replaceState(null, '', location.pathname + location.search);
              if (/^[a-f0-9]{64}$/.test(code)) {
                const link = document.getElementById('open');
                link.href = 'timesheet-wiki-connect://open/' + code;
                link.hidden = false;
              }
            </script></html>
            """, context.CancellationToken).ConfigureAwait(false);
        return response;
    }

    [Function(nameof(YandexConnectRedeem))]
    public static async Task<HttpResponseData> YandexConnectRedeem(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "wiki-connect/session")] HttpRequestData request,
        [DurableClient] DurableTaskClient durable,
        FunctionContext context)
    {
        var store = GetStore(context);
        var code = GetBearer(request);
        if (store is null || YandexConnectStore.IsId(code) is false)
        {
            return Response(request, HttpStatusCode.NotFound);
        }

        var stop = context.CancellationToken;
        var id = YandexConnectStore.Hash(code!);
        var row = await store.ReadAsync(id, stop).ConfigureAwait(false);
        if (YandexConnectStore.IsLive(row) is false || row!.GetString("Status") != YandexConnectStore.Pending)
        {
            return Response(request, HttpStatusCode.NotFound);
        }

        var secret = YandexConnectStore.CreateSecret();
        var expires = DateTimeOffset.UtcNow.AddMinutes(4);
        row["HelperHash"] = YandexConnectStore.Hash(secret);
        row["Expires"] = expires;
        row["Status"] = YandexConnectStore.Queued;
        if (await store.UpdateAsync(row, stop).ConfigureAwait(false) is false)
        {
            return Response(request, HttpStatusCode.Conflict);
        }

        _ = await durable.ScheduleNewOrchestrationInstanceAsync(nameof(YandexConnectOrchestrator), id, cancellation: stop).ConfigureAwait(false);
        return await JsonAsync(request, new { id, secret, expires }, stop).ConfigureAwait(false);
    }

    [Function(nameof(YandexConnectSession))]
    public static async Task<HttpResponseData> YandexConnectSession(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", "post", Route = "wiki-connect/session/{id}")] HttpRequestData request,
        string id,
        FunctionContext context)
    {
        var store = GetStore(context);
        var secret = GetBearer(request);
        if (store is null || YandexConnectStore.IsId(id) is false || YandexConnectStore.IsId(secret) is false)
        {
            return Response(request, HttpStatusCode.NotFound);
        }

        var stop = context.CancellationToken;
        var row = await store.ReadAsync(id, stop).ConfigureAwait(false);
        if (YandexConnectStore.IsAuthorized(row, secret) is false)
        {
            return Response(request, HttpStatusCode.NotFound);
        }

        var status = row!.GetString("Status");
        if (request.Method == "GET")
        {
            return await JsonAsync(request, new
            {
                status,
                authorizationUrl = status == YandexConnectStore.Ready ? store.GetSensitive(row, "Authorization") : null
            }, stop).ConfigureAwait(false);
        }

        if (status != YandexConnectStore.Ready)
        {
            return Response(request, HttpStatusCode.Conflict);
        }
        var buffer = new byte[8193];
        var count = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, stop).ConfigureAwait(false);
        var browser = YandexBrowserEnrollment.Read(store.GetSensitive(row, "Authorization"));
        var query = count < buffer.Length ? Encoding.ASCII.GetString(buffer, 0, count) : null;
        if (browser?.IsCallback(query) is not true)
        {
            return Response(request, HttpStatusCode.BadRequest);
        }

        store.SetSensitive(row, "Callback", query!);
        row["Status"] = YandexConnectStore.Received;
        return Response(request, await store.UpdateAsync(row, stop).ConfigureAwait(false) ? HttpStatusCode.Accepted : HttpStatusCode.Conflict);
    }

    [Function(nameof(YandexConnectOrchestrator))]
    public static Task YandexConnectOrchestrator([OrchestrationTrigger] TaskOrchestrationContext context)
        => context.CallActivityAsync(nameof(YandexConnectActivity), context.GetInput<string>());

    [Function(nameof(YandexConnectActivity))]
    public static Task YandexConnectActivity([ActivityTrigger] string id, FunctionContext context)
    {
        var services = context.InstanceServices;
        var yandex = services.GetRequiredService<AgentOption>().Yandex;
        var store = GetStore(context);
        if (store is null || yandex is null || YandexConnectStore.IsId(id) is false)
        {
            return Task.CompletedTask;
        }

        return new YandexEnrollmentWorker(store, yandex, services.GetRequiredService<BotProvider>().BotApi,
            services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(YandexEnrollmentWorker))).RunAsync(id, context.CancellationToken);
    }

    private static YandexConnectStore? GetStore(FunctionContext context)
        => context.InstanceServices.GetRequiredService<YandexConnectRuntime>().Store;

    private static string? GetBearer(HttpRequestData request)
    {
        if (request.Url.Scheme != Uri.UriSchemeHttps || request.Headers.TryGetValues("Authorization", out var values) is false ||
            values.ToArray() is not [var header] || header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) is false)
        {
            return null;
        }

        return header[7..];
    }

    private static HttpResponseData Response(HttpRequestData request, HttpStatusCode status)
    {
        var response = request.CreateResponse(status);
        response.Headers.Add("Cache-Control", "no-store");
        response.Headers.Add("Referrer-Policy", "no-referrer");
        response.Headers.Add("X-Content-Type-Options", "nosniff");
        return response;
    }

    private static async Task<HttpResponseData> JsonAsync(HttpRequestData request, object value, System.Threading.CancellationToken cancellationToken)
    {
        var response = Response(request, HttpStatusCode.OK);
        response.Headers.Add("Content-Type", "application/json; charset=utf-8");
        await response.WriteStringAsync(JsonSerializer.Serialize(value, JsonOptions), cancellationToken).ConfigureAwait(false);
        return response;
    }
}
