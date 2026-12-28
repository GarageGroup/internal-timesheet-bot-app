using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace GarageGroup.Internal.Timesheet;

// The profile of one Telegram sender: the files under the CLI home directory (.config/yandex-cloud) that yc
// needs to issue IAM tokens. Only this set is collected from a temporary home and stored in the table;
// everything else the CLI writes (logs, the command history, locks) stays in the temporary home and is deleted with it.
internal static class YandexProfileFiles
{
    // Every CLI run gets its own home in the shared system temporary directory, so it must be inaccessible to other accounts.
    internal static DirectoryInfo CreateHome()
    {
        var home = Directory.CreateTempSubdirectory("timesheet-yandex-profile-");
        if (OperatingSystem.IsLinux())
        {
            home.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        }

        return home;
    }

    internal static Dictionary<string, byte[]> Collect(string home)
    {
        var root = GetConfigDirectory(home);
        if (Directory.Exists(root) is false)
        {
            return [];
        }

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = path[(root.Length + 1)..].Replace('\\', '/');
            if (IsProfileFile(relative))
            {
                files.Add(relative, File.ReadAllBytes(path));
            }
        }

        return files;
    }

    internal static void Write(string home, IReadOnlyDictionary<string, byte[]> files)
    {
        var root = GetConfigDirectory(home);
        foreach (var (relative, content) in files)
        {
            if (IsRelativePath(relative) is false)
            {
                throw new ArgumentException("Invalid Yandex profile file path: " + relative, nameof(files));
            }

            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }
    }

    // The JSON maps a relative path to the base64 content of the file; the paths are sorted, so the same files always pack equally.
    internal static string Pack(IReadOnlyDictionary<string, byte[]> files)
    {
        var packed = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (relative, content) in files)
        {
            packed.Add(relative, Convert.ToBase64String(content));
        }

        return JsonSerializer.Serialize(packed);
    }

    // Returns null when the value is not a valid profile: the sender must connect again.
    internal static Dictionary<string, byte[]>? Unpack(string credentials)
    {
        Dictionary<string, string>? packed;
        try
        {
            packed = JsonSerializer.Deserialize<Dictionary<string, string>>(credentials);
        }
        catch (JsonException)
        {
            return null;
        }

        if (packed is null)
        {
            return null;
        }

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (relative, content) in packed)
        {
            if (IsRelativePath(relative) is false)
            {
                return null;
            }

            try
            {
                files.Add(relative, Convert.FromBase64String(content));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        return files;
    }

    internal static bool SameFiles(IReadOnlyDictionary<string, byte[]>? left, IReadOnlyDictionary<string, byte[]>? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (relative, content) in left)
        {
            if (right.TryGetValue(relative, out var other) is false || content.AsSpan().SequenceEqual(other) is false)
            {
                return false;
            }
        }

        return true;
    }

    private static string GetConfigDirectory(string home)
        => Path.Combine(home, ".config", "yandex-cloud");

    // The CLI profile files: the configuration, the file-system DPoP keys and the stored credentials.
    private static bool IsProfileFile(string relative)
    {
        if (relative.StartsWith("logs/", StringComparison.Ordinal))
        {
            return false;
        }

        var name = relative[(relative.LastIndexOf('/') + 1)..];
        if (name is "history.jsonl" or ".install" || name.EndsWith(".lock", StringComparison.Ordinal))
        {
            return false;
        }

        return relative == "config.yaml" || relative.StartsWith("credentials/", StringComparison.Ordinal) ||
            name.EndsWith(".private", StringComparison.Ordinal) ||
            name.EndsWith(".public", StringComparison.Ordinal) ||
            name.EndsWith(".authmethod", StringComparison.Ordinal);
    }

    // A relative path inside the config directory: no parent or absolute segments and no Windows separators.
    private static bool IsRelativePath(string path)
    {
        if (path.Length is 0 or > 256 || path[0] == '/' || path.Contains('\\') || path.Contains(':'))
        {
            return false;
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length is 0 or > 128 || segment is "." or "..")
            {
                return false;
            }
        }

        return true;
    }
}
