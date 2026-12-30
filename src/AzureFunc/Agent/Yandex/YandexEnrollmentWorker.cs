using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Resources;
using System.Threading;
using System.Threading.Tasks;
using Azure.Data.Tables;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal sealed class YandexEnrollmentWorker(YandexConnectStore store, YandexConnectOption yandex, IBotApi bot, ILogger logger)
{
    private static readonly ResourceManager Messages = new("GarageGroup.Internal.Timesheet.Resources.AgentMessage", typeof(AgentMessageResource).Assembly);

    internal async Task RunAsync(string id, CancellationToken cancellationToken)
    {
        var session = await store.ReadAsync(id, cancellationToken).ConfigureAwait(false);
        if (YandexConnectStore.IsLive(session) is false || session!.GetString("Status") != YandexConnectStore.Queued)
        {
            return;
        }

        session["Status"] = YandexConnectStore.Starting;
        if (await store.UpdateAsync(session, cancellationToken).ConfigureAwait(false) is false)
        {
            return;
        }

        var profile = YandexConnectStore.GetProfileName(YandexConnectStore.GetUserId(session));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var remaining = session.GetDateTimeOffset("Expires")!.Value - DateTimeOffset.UtcNow;
        limit.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        var stop = limit.Token;
        var connected = false;
        DirectoryInfo? browserDirectory = null;
        DirectoryInfo? profileHome = null;

        try
        {
            browserDirectory = Directory.CreateTempSubdirectory("timesheet-yandex-browser-");
            profileHome = YandexProfileFiles.CreateHome();
            var home = profileHome.FullName;
            await YandexEnrollmentCli.PrepareAsync(yandex.YcExecutable, profile, home, browserDirectory.FullName, stop).ConfigureAwait(false);

            var finished = await AuthorizeAsync(id, profile, home, browserDirectory.FullName, stop).ConfigureAwait(false);
            await YandexEnrollmentCli.InitializeDpopAsync(yandex.YcExecutable, profile, home, stop).ConfigureAwait(false);
            using var provider = new YandexCliTokenProvider(yandex.YcExecutable, logger);
            var token = await provider.GetAsync(profile, stop, home).ConfigureAwait(false);
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            if (token is null)
            {
                throw new InvalidOperationException("The Yandex CLI did not return a token.");
            }

            var identity = await YandexConnectService.ReadIdentityAsync(http, yandex, token, stop).ConfigureAwait(false);
            if (identity.Status is not YandexConnectStatus.Success || identity.CloudUid is not { Length: > 0 })
            {
                throw new InvalidOperationException("The enrolled account did not return a Yandex identity.");
            }

            var files = YandexProfileFiles.Collect(home);
            if (files.Count is 0)
            {
                throw new InvalidOperationException("The Yandex CLI did not create profile files.");
            }

            finished["CloudUid"] = identity.CloudUid;
            if (identity.Username is { Length: > 0 } username)
            {
                finished["Username"] = username;
            }

            // The profile files leave the temporary home only in this encrypted form.
            store.SetSensitive(finished, "Credentials", YandexProfileFiles.Pack(files));
            await store.ActivateAsync(finished, stop).ConfigureAwait(false);
            connected = true;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Yandex enrollment ended before confirmation ({FailureType}): {FailureMessage}", exception.GetType().Name, exception.Message);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                var latest = await store.ReadAsync(id, cleanup.Token).ConfigureAwait(false);
                connected = latest?.GetString("Status") == YandexConnectStore.Connected;
                if (latest is not null && connected is false)
                {
                    YandexConnectStore.ClearSensitive(latest);
                    latest["Status"] = YandexConnectStore.Failed;
                    _ = await store.UpdateAsync(latest, cleanup.Token).ConfigureAwait(false);
                }
            }
            catch (Exception cleanupError)
            {
                logger.LogWarning("Yandex enrollment cleanup failed ({FailureType})", cleanupError.GetType().Name);
            }
        }
        finally
        {
            DeleteDirectory(browserDirectory, "browser files");
            DeleteDirectory(profileHome, "profile files");
        }

        using var notify = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var locale = CultureInfo.GetCultureInfo(AgentSignInPage.GetLocale(session.GetString("Locale")));
            var text = Messages.GetString(connected ? "YandexConnectFinished" : "YandexConnectFailed", locale) ?? string.Empty;
            var result = await bot.SendMessageAsync(new(session.GetInt64("ChatId")!.Value, text), notify.Token).ConfigureAwait(false);
            _ = result.SuccessOrThrow(static failure => failure.ToException());
        }
        catch (Exception exception)
        {
            logger.LogWarning("Yandex enrollment notification failed ({FailureType})", exception.GetType().Name);
        }
    }

    private void DeleteDirectory(DirectoryInfo? directory, string files)
    {
        try
        {
            directory?.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The enrollment is finished either way; the next worker start cleans the temporary directory.
            logger.LogWarning("Yandex enrollment {Files} could not be removed ({FailureType})", files, exception.GetType().Name);
        }
    }

    private async Task<TableEntity> AuthorizeAsync(string id, string profile, string home, string browserDirectory, CancellationToken cancellationToken)
    {
        using var stopCli = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var initialization = YandexEnrollmentCli.SignInAsync(yandex.YcExecutable, profile, store.Option.FederationId, home, browserDirectory, stopCli.Token);
        try
        {
            var file = Path.Combine(browserDirectory, "authorization");
            var browser = await WaitAsync(async () => File.Exists(file)
                ? YandexBrowserEnrollment.Read((await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false)).Trim())
                : null, initialization, cancellationToken).ConfigureAwait(false);
            var session = await store.ReadAsync(id, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Yandex enrollment expired.");
            store.SetSensitive(session, "Authorization", browser.AuthorizationUrl);
            session["Status"] = YandexConnectStore.Ready;
            if (await store.UpdateAsync(session, cancellationToken).ConfigureAwait(false) is false)
            {
                throw new InvalidOperationException("Yandex enrollment changed while starting.");
            }

            var received = await WaitAsync(async () =>
            {
                var row = await store.ReadAsync(id, cancellationToken).ConfigureAwait(false);
                return row?.GetString("Status") == YandexConnectStore.Received ? row : null;
            }, initialization, cancellationToken).ConfigureAwait(false);
            var callback = store.GetSensitive(received, "Callback") ?? throw new InvalidOperationException("Yandex callback missing.");
            await browser.DeliverCallbackAsync(callback, cancellationToken).ConfigureAwait(false);
            await initialization.ConfigureAwait(false);
            return received;
        }
        finally
        {
            await stopCli.CancelAsync().ConfigureAwait(false);
            try
            {
                await initialization.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or IOException)
            {
                // The caller handles the enrollment result. Do not retain a background CLI process.
            }
        }
    }

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> read, Task process, CancellationToken cancellationToken) where T : class
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.IsCompleted)
            {
                await process.ConfigureAwait(false);
                throw new InvalidOperationException("The Yandex CLI exited before the callback.");
            }
            if (await read().ConfigureAwait(false) is { } result)
            {
                return result;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }
    }
}
