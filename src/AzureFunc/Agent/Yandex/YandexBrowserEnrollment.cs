using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace GarageGroup.Internal.Timesheet;

internal sealed record class YandexBrowserEnrollment(string AuthorizationUrl, Uri Redirect, string State)
{
    internal static YandexBrowserEnrollment? Read(string? url)
    {
        if (url is not { Length: > 0 and <= 4096 } || Uri.TryCreate(url, UriKind.Absolute, out var authorization) is false ||
            authorization.Scheme != Uri.UriSchemeHttps || authorization.Host != "auth.yandex.cloud" || authorization.IsDefaultPort is false ||
            authorization.AbsolutePath != "/oauth/authorize" || authorization.UserInfo.Length != 0 || authorization.Fragment.Length != 0)
        {
            return null;
        }

        var query = HttpUtility.ParseQueryString(authorization.Query);
        if (query.GetValues("redirect_uri") is not [var redirectValue] || Uri.TryCreate(redirectValue, UriKind.Absolute, out var redirect) is false ||
            redirect.Scheme != Uri.UriSchemeHttp || redirect.Host != "127.0.0.1" || redirect.Port < 1024 ||
            redirect.AbsolutePath != "/auth/callback" || redirect.Query.Length != 0 || redirect.UserInfo.Length != 0 || redirect.Fragment.Length != 0 ||
            query.GetValues("state") is not [var state] || string.IsNullOrEmpty(state) ||
            query["client_id"] != "yc.oauth.public-sdk" || query["response_type"] != "code" ||
            query["code_challenge_method"] != "S256" || string.IsNullOrEmpty(query["code_challenge"]))
        {
            return null;
        }

        return new(url, redirect, state);
    }

    internal bool IsCallback(string? query)
    {
        if (query is not { Length: > 1 and <= 8192 } || query[0] != '?' ||
            query.Any(static c => c is < '!' or > '~' or '#' or '\\'))
        {
            return false;
        }

        var values = HttpUtility.ParseQueryString(query);
        return values.GetValues("state") is [var state] && string.Equals(State, state, StringComparison.Ordinal) &&
            values.GetValues("code") is [var code] && string.IsNullOrEmpty(code) is false && values["error"] is null;
    }

    internal async Task DeliverCallbackAsync(string query, CancellationToken cancellationToken)
    {
        if (IsCallback(query) is false)
        {
            throw new InvalidOperationException("Invalid Yandex enrollment callback.");
        }

        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, Redirect.Port, cancellationToken).ConfigureAwait(false);
        using var stream = socket.GetStream();
        // Keep the authorization code out of HTTP dependency telemetry.
        var request = Encoding.ASCII.GetBytes($"GET /auth/callback{query} HTTP/1.1\r\nHost: {Redirect.Authority}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var fields = (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false))?.Split(' ', 3);
        if (fields is not [var protocol, var code, _] || protocol.StartsWith("HTTP/1.", StringComparison.Ordinal) is false ||
            int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var status) is false || status is < 200 or >= 400)
        {
            throw new InvalidOperationException("Yandex CLI rejected the callback.");
        }
    }
}

internal static partial class YandexEnrollmentCli
{
    private const string NumericPrompt = "please enter your numeric choice";

    private static readonly (string Prompt, string Answer)[] SignInPrompts =
    [
        ("press 'enter' to continue", ""),
        ("configure a default Compute zone", "n"),
        ("configure a default Yandex Compute Cloud availability zone", "n")
    ];

    private static readonly (string Prompt, string Answer)[] DpopPrompts =
    [
        ("initialize file system auth keys", "y"),
        ("initialize YubiKey", "n")
    ];

    internal static async Task PrepareAsync(string executable, string profile, string home, string browserDirectory, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("Yandex enrollment requires the Linux Function worker.");
        }

        _ = Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var opener = Path.Combine(browserDirectory, "xdg-open");
        await File.WriteAllTextAsync(opener, "#!/bin/sh\nprintf '%s\\n' \"$1\" > \"$TIMESHEET_YANDEX_AUTH_FILE\"\n", cancellationToken).ConfigureAwait(false);
        File.SetUnixFileMode(opener, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await RunAsync(executable, ["config", "profile", "create", profile], home, null, [], cancellationToken).ConfigureAwait(false);
    }

    internal static Task SignInAsync(string executable, string profile, string federationId, string home, string browserDirectory, CancellationToken cancellationToken)
        => RunAsync(executable, ["init", "--profile", profile, "--federation-id", federationId], home, browserDirectory, SignInPrompts, cancellationToken);

    internal static async Task InitializeDpopAsync(string executable, string profile, string home, CancellationToken cancellationToken)
    {
        await RunAsync(executable, ["init", "--profile", profile, "--dpop"], home, null, DpopPrompts, cancellationToken).ConfigureAwait(false);

        // The CLI stores the chosen method in .authmethod: the file-system keys are required to refresh the token.
        var authMethod = Path.Combine(home, ".config", "yandex-cloud", ".authmethod");
        if (File.Exists(authMethod) is false ||
            string.Equals((await File.ReadAllTextAsync(authMethod, cancellationToken).ConfigureAwait(false)).Trim(), "file-system", StringComparison.OrdinalIgnoreCase) is false)
        {
            throw new InvalidOperationException("The Yandex CLI did not enable the file-system DPOP method.");
        }
    }

    private static async Task RunAsync(
        string executable, string[] arguments, string home, string? browserDirectory, (string Prompt, string Answer)[] prompts, CancellationToken cancellationToken)
    {
        var authorizationFile = browserDirectory is null ? null : Path.Combine(browserDirectory, "authorization");
        var startInfo = new ProcessStartInfo(prompts.Length == 0 ? executable : "script")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        YandexCliTokenProvider.ConfigureEnvironment(startInfo, home);
        if (browserDirectory is not null)
        {
            startInfo.Environment["PATH"] = browserDirectory + Path.PathSeparator + startInfo.Environment["PATH"];
            startInfo.Environment["TIMESHEET_YANDEX_AUTH_FILE"] = Path.Combine(browserDirectory, "authorization");
        }
        startInfo.Environment["LC_ALL"] = "C";
        var commandArguments = prompts.Length == 0 ? arguments :
            ["-qefc", string.Join(' ', arguments.Prepend(executable).Select(Quote)), "/dev/null"];
        foreach (var argument in commandArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("The Yandex CLI did not start.");
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
            if (prompts.Length == 0)
            {
                process.StandardInput.Close();
            }
            await AnswerPromptsAsync(process, prompts, authorizationFile, cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException("The Yandex CLI enrollment step failed.");
            }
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
                }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task AnswerPromptsAsync(Process process, (string Prompt, string Answer)[] prompts, string? authorizationFile, CancellationToken cancellationToken)
    {
        var buffer = new char[1024];
        var answered = new bool[prompts.Length];
        var window = string.Empty;
        while (await process.StandardOutput.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) is var length && length > 0)
        {
            window += new string(buffer, 0, length);
            if (window.Length > 4096)
            {
                window = window[^4096..];
            }

            // An interactive terminal (script) enables colors: strip the escape sequences before matching the prompts and choices.
            window = AnsiEscape().Replace(window, string.Empty);

            // The CLI prints the authorization URL to the console: keep it even when the browser opener is not our stub.
            if (authorizationFile is not null && File.Exists(authorizationFile) is false &&
                AuthorizationUrl().Match(window) is { Success: true } url)
            {
                var temporary = authorizationFile + ".tmp";
                await File.WriteAllTextAsync(temporary, url.Value, cancellationToken).ConfigureAwait(false);
                File.Move(temporary, authorizationFile, overwrite: true);
            }

            for (var index = 0; index < prompts.Length; index++)
            {
                if (answered[index] is false && window.Contains(prompts[index].Prompt, StringComparison.OrdinalIgnoreCase))
                {
                    answered[index] = true;
                    await process.StandardInput.WriteLineAsync(prompts[index].Answer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            var numeric = window.IndexOf(NumericPrompt, StringComparison.OrdinalIgnoreCase);
            if (numeric >= 0)
            {
                var prefix = window[..numeric];
                var choice = SelectNumericChoice(prefix);
                await process.StandardInput.WriteLineAsync(choice.AsMemory(), cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
                window = window[(numeric + NumericPrompt.Length)..];
            }
        }
    }

    // Chooses the numeric answer for a "please enter your numeric choice" prompt from the console output before it.
    internal static string SelectNumericChoice(string prefix)
    {
        if (prefix.Contains("Pick desired action", StringComparison.OrdinalIgnoreCase) ||
            prefix.Contains("re-initialize", StringComparison.OrdinalIgnoreCase))
        {
            // The first choice of yc init is the profile action: pick re-initialize to reuse the prepared profile.
            return "1";
        }

        var existing = ExistingCloudOrFolder().Match(prefix);
        if (existing.Success)
        {
            return existing.Groups[1].Value;
        }

        if (prefix.Contains("DPOP authentication method", StringComparison.OrdinalIgnoreCase))
        {
            // The CLI offers the DPoP methods as a list: only file-system issues the refresh token.
            var fileSystem = FileSystemDpopChoice().Match(prefix);
            return fileSystem.Success ? fileSystem.Groups[1].Value : "2";
        }

        if (prefix.Contains("[1]", StringComparison.Ordinal))
        {
            // The list has another layout: the first offered item is fine for the pilot.
            return "1";
        }

        throw new InvalidOperationException("The Yandex CLI did not offer an existing cloud or folder.");
    }

    [GeneratedRegex(@"https://auth\.yandex\.cloud/oauth/authorize\?[^\s\x1B\x07""']+")]
    private static partial Regex AuthorizationUrl();

    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\)|[@-Z\\-_])")]
    private static partial Regex AnsiEscape();

    [GeneratedRegex(@"(?m)^[\t ]*\[([1-9][0-9]*)\][^\r\n]*\(id = [a-z0-9]+\)")]
    private static partial Regex ExistingCloudOrFolder();

    // The file-system item of the DPOP method list: the line looks like " [2] file-system".
    [GeneratedRegex(@"(?mi)^[\t ]*\[([1-9][0-9]*)\][\t ]*file-system[\t ]*\r?$")]
    private static partial Regex FileSystemDpopChoice();

    private static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
}
