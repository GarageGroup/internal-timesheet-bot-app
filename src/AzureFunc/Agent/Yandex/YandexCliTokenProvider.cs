using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

internal sealed partial class YandexCliTokenProvider(string executable) : IDisposable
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

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken);

            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                var tokens = (await output.ConfigureAwait(false))
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(static line => TokenPattern().IsMatch(line))
                    .ToArray();
                await errors.ConfigureAwait(false);

                return process.ExitCode is 0 && tokens is [var token] ? token : null;
            }
            finally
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
        }
        finally
        {
            cliLock.Release();
        }
    }

    public void Dispose()
        => cliLock.Dispose();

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
