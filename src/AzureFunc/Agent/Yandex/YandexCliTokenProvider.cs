using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Timesheet;

internal sealed partial class YandexCliTokenProvider(string executable, ILogger? logger = null) : IDisposable
{
    // The CLI invocations are serialized within the worker process.
    private readonly SemaphoreSlim cliLock = new(1);

    internal async Task<string?> GetAsync(string profile, CancellationToken cancellationToken, string? credentialHome = null)
    {
        await cliLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            ConfigureEnvironment(startInfo, credentialHome);

            foreach (var argument in new[] { "iam", "create-token", "--profile", profile, "--no-browser" })
            {
                startInfo.ArgumentList.Add(argument);
            }

            var started = Stopwatch.StartNew();
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = YandexCliOutput.ReadTailAsync(process.StandardError, YandexCliOutput.TailLimit);

            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                var tokens = (await output.ConfigureAwait(false))
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(static line => TokenPattern().IsMatch(line))
                    .ToArray();
                var tail = YandexCliOutput.Redact(await errors.ConfigureAwait(false));

                if (process.ExitCode is 0 && tokens is [var token])
                {
                    // The token itself never appears in the log.
                    logger?.LogInformation(
                        "Yandex CLI create-token succeeded in {Elapsed} ms",
                        (int)started.Elapsed.TotalMilliseconds);
                    return token;
                }

                logger?.LogWarning(
                    "Yandex CLI create-token failed (exit={ExitCode}, {Elapsed} ms): {Tail}",
                    process.ExitCode, (int)started.Elapsed.TotalMilliseconds, tail);
                return null;
            }
            catch (OperationCanceledException)
            {
                // Stop the CLI so its exit code and the stderr tail can be logged.
                await StopAsync(process).ConfigureAwait(false);
                var tail = await ReadTailSafeAsync(errors).ConfigureAwait(false);
                logger?.LogWarning(
                    "Yandex CLI create-token was cancelled after {Elapsed} ms; exit={ExitCode}; stderr={Tail}",
                    (int)started.Elapsed.TotalMilliseconds, process.HasExited ? process.ExitCode : -1, tail);
                throw;
            }
            finally
            {
                await StopAsync(process).ConfigureAwait(false);
            }
        }
        finally
        {
            cliLock.Release();
        }
    }

    public void Dispose()
        => cliLock.Dispose();

    private static async Task StopAsync(Process process)
    {
        if (process.HasExited is false)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The CLI exited before it could be stopped.
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadTailSafeAsync(Task<string> errors)
    {
        try
        {
            return YandexCliOutput.Redact(await errors.ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The diagnostics must not hide the original cancellation.
            return string.Empty;
        }
    }

    internal static void ConfigureEnvironment(ProcessStartInfo startInfo, string? credentialHome)
    {
        startInfo.Environment.Remove("YC_IAM_TOKEN");
        startInfo.Environment.Remove("YC_TOKEN");
        if (credentialHome is not null)
        {
            // The Linux CLI stores credentials and DPoP keys under its own home directory.
            startInfo.Environment["HOME"] = credentialHome;
            startInfo.Environment.Remove("XDG_CONFIG_HOME");
        }
    }

    [GeneratedRegex(@"\At[0-9]+\.[A-Za-z0-9_.=\-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();
}
