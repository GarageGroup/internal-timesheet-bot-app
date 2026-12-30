using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Timesheet;

// Keeps a bounded tail of the Yandex CLI output and redacts secrets (IAM tokens, bearer headers,
// OAuth values, long base64-like blobs) before the tail is written to logs.
internal static partial class YandexCliOutput
{
    // The stderr suffix kept for diagnostics: the CLI can write long logs, only the tail matters.
    internal const int TailLimit = 4096;

    internal static string Redact(string value)
    {
        var redacted = IamTokenPattern().Replace(value, "t***");
        redacted = BearerPattern().Replace(redacted, "Bearer ***");
        redacted = NamedSecretPattern().Replace(redacted, "$1$2***");
        return LongTokenPattern().Replace(redacted, "***");
    }

    // Reads the stream to the end without a cancellation token so the tail survives a cancelled
    // CLI run: the pipe closes after the caller stops the process and the read always completes.
    internal static async Task<string> ReadTailAsync(StreamReader reader, int limit)
    {
        var buffer = new char[2048];
        var tail = new StringBuilder();
        while (true)
        {
            var read = await reader.ReadBlockAsync(buffer).ConfigureAwait(false);
            if (read is 0)
            {
                return tail.ToString();
            }

            _ = tail.Append(buffer, 0, read);
            if (tail.Length > limit)
            {
                // Keep only the suffix: the beginning of a long stderr is not needed.
                _ = tail.Remove(0, tail.Length - limit);
            }
        }
    }

    // A Yandex IAM token looks like "t1.<base64>" and can contain dots and padding inside.
    [GeneratedRegex(@"t[0-9]+\.[A-Za-z0-9_.=\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex IamTokenPattern();

    [GeneratedRegex(@"Bearer\s+\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    // Redacts OAuth-style values: refresh_token=..., access_token: ..., "code": "...", client_secret=...
    [GeneratedRegex(
        @"\b(refresh_token|access_token|client_secret|code)\b([""']?\s*[:=]\s*[""']?)[^\s&,;)]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedSecretPattern();

    // A generic catch-all for long base64-like runs that no specific rule matched.
    [GeneratedRegex(@"[A-Za-z0-9+/=_.\-]{40,}", RegexOptions.CultureInvariant)]
    private static partial Regex LongTokenPattern();
}
