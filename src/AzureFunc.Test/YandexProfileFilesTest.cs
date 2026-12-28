using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class YandexProfileFilesTest
{
    [Fact]
    public static void Collect_CliConfigDirectory_ExpectOnlyProfileFiles()
    {
        using var home = new TempHome();
        WriteConfigFile(home, "config.yaml", "profile: tg-11");
        WriteConfigFile(home, ".install", "installed");
        WriteConfigFile(home, "history.jsonl", "{}");
        WriteConfigFile(home, "tg-11.authmethod", "federated");
        WriteConfigFile(home, "tg-11.lock", "locked");
        WriteConfigFile(home, "tg-11.private", "private-key");
        WriteConfigFile(home, "tg-11.public", "public-key");
        WriteConfigFile(home, "credentials/tg-11", "refresh-token");
        WriteConfigFile(home, "credentials/tg-11-rt", "rotated-token");
        WriteConfigFile(home, "credentials/tg-11.lock", "locked");
        WriteConfigFile(home, "logs/yc.log", "log");

        var files = YandexProfileFiles.Collect(home.FullPath);

        Assert.Equal(
            new[] { "config.yaml", "credentials/tg-11", "credentials/tg-11-rt", "tg-11.authmethod", "tg-11.private", "tg-11.public" },
            files.Keys.Order().ToArray());
        Assert.Equal("refresh-token", Encoding.UTF8.GetString(files["credentials/tg-11"]));
    }

    [Fact]
    public static void Collect_MissingConfigDirectory_ExpectNoFiles()
    {
        using var home = new TempHome();

        Assert.Empty(YandexProfileFiles.Collect(home.FullPath));
    }

    [Fact]
    public static void Write_CollectedFiles_ExpectSameFilesInNewHome()
    {
        using var source = new TempHome();
        WriteConfigFile(source, "config.yaml", "profile: tg-11");
        WriteConfigFile(source, "tg-11.private", "private-key");
        WriteConfigFile(source, "credentials/tg-11", "refresh-token");

        var files = YandexProfileFiles.Collect(source.FullPath);
        using var target = new TempHome();
        YandexProfileFiles.Write(target.FullPath, files);

        Assert.True(YandexProfileFiles.SameFiles(files, YandexProfileFiles.Collect(target.FullPath)));
        Assert.Equal(
            "refresh-token",
            File.ReadAllText(Path.Combine(target.FullPath, ".config", "yandex-cloud", "credentials", "tg-11")));
    }

    [Fact]
    public static void Write_UnsafeRelativePath_ExpectArgumentException()
    {
        using var home = new TempHome();
        var files = new Dictionary<string, byte[]> { ["../config.yaml"] = "profile"u8.ToArray() };

        _ = Assert.Throws<ArgumentException>(() => YandexProfileFiles.Write(home.FullPath, files));
        Assert.False(Directory.Exists(Path.Combine(home.FullPath, ".config")));
    }

    [Fact]
    public static void Pack_SameFilesInDifferentOrder_ExpectStableJsonWithoutPlainSecrets()
    {
        var first = new Dictionary<string, byte[]>
        {
            ["config.yaml"] = "profile: tg-11"u8.ToArray(),
            ["credentials/tg-11"] = "refresh-token"u8.ToArray()
        };
        var second = new Dictionary<string, byte[]>
        {
            ["credentials/tg-11"] = "refresh-token"u8.ToArray(),
            ["config.yaml"] = "profile: tg-11"u8.ToArray()
        };

        var packed = YandexProfileFiles.Pack(first);

        Assert.Equal(packed, YandexProfileFiles.Pack(second));
        Assert.StartsWith("""{"config.yaml":""", packed);
        Assert.DoesNotContain("refresh-token", packed);
    }

    [Fact]
    public static void Unpack_PackedCredentials_ExpectSameFiles()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["config.yaml"] = "profile: tg-11"u8.ToArray(),
            ["credentials/tg-11"] = "refresh-token"u8.ToArray()
        };

        var unpacked = YandexProfileFiles.Unpack(YandexProfileFiles.Pack(files));

        Assert.True(YandexProfileFiles.SameFiles(files, unpacked));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("""{"config.yaml":5}""")]
    [InlineData("""{"config.yaml":"not base64!"}""")]
    [InlineData("""{"/config.yaml":"cHJvZmlsZQ=="}""")]
    [InlineData("""{"../config.yaml":"cHJvZmlsZQ=="}""")]
    [InlineData("""{"a\\b":"cHJvZmlsZQ=="}""")]
    [InlineData("""{"credentials//tg-11":"cHJvZmlsZQ=="}""")]
    public static void Unpack_InvalidCredentials_ExpectNull(string credentials)
    {
        Assert.Null(YandexProfileFiles.Unpack(credentials));
    }

    [Fact]
    public static void Unpack_EmptyCredentials_ExpectNoFiles()
    {
        var files = YandexProfileFiles.Unpack("{}");

        Assert.NotNull(files);
        Assert.Empty(files);
    }

    [Fact]
    public static void SameFiles_ChangedContent_ExpectFalse()
    {
        var left = new Dictionary<string, byte[]> { ["credentials/tg-11"] = "refresh-token"u8.ToArray() };
        var same = new Dictionary<string, byte[]> { ["credentials/tg-11"] = "refresh-token"u8.ToArray() };
        var changed = new Dictionary<string, byte[]> { ["credentials/tg-11"] = "rotated-token"u8.ToArray() };
        var missing = new Dictionary<string, byte[]> { ["credentials/tg-12"] = "refresh-token"u8.ToArray() };
        var extra = new Dictionary<string, byte[]>
        {
            ["credentials/tg-11"] = "refresh-token"u8.ToArray(),
            ["credentials/tg-11-rt"] = "rotated-token"u8.ToArray()
        };

        Assert.True(YandexProfileFiles.SameFiles(left, same));
        Assert.True(YandexProfileFiles.SameFiles(null, null));
        Assert.False(YandexProfileFiles.SameFiles(left, changed));
        Assert.False(YandexProfileFiles.SameFiles(left, missing));
        Assert.False(YandexProfileFiles.SameFiles(left, extra));
        Assert.False(YandexProfileFiles.SameFiles(left, null));
    }

    private static void WriteConfigFile(TempHome home, string relative, string content)
    {
        var path = Path.Combine(home.FullPath, ".config", "yandex-cloud", relative.Replace('/', Path.DirectorySeparatorChar));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private sealed class TempHome : IDisposable
    {
        internal string FullPath { get; } = Directory.CreateTempSubdirectory("timesheet-yandex-test-").FullName;

        public void Dispose()
        {
            try
            {
                Directory.Delete(FullPath, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
