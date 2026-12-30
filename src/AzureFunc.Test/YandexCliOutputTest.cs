using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class YandexCliOutputTest
{
    [Fact]
    public static void Redact_IamToken_ExpectTokenRedacted()
    {
        Assert.Equal("iam-token: t***", YandexCliOutput.Redact("iam-token: t1.eW91cl90b2tlbl9nb2VzX2hlcmU="));
    }

    [Fact]
    public static void Redact_IamTokenInsideSentence_ExpectOnlyTokenRedacted()
    {
        Assert.Equal("refreshed token t*** for profile tg-11", YandexCliOutput.Redact("refreshed token t1.eW91cl90b2tlbl9nb2VzX2hlcmU= for profile tg-11"));
    }

    [Theory]
    [InlineData("Authorization: Bearer abc.def.ghi", "Authorization: Bearer ***")]
    [InlineData("authorization: bearer abc123", "authorization: Bearer ***")]
    public static void Redact_BearerHeader_ExpectHeaderRedacted(string stderr, string expected)
    {
        Assert.Equal(expected, YandexCliOutput.Redact(stderr));
    }

    [Theory]
    [InlineData("refresh_token=t1.9euespjonasdnasdasd", "refresh_token=***")]
    [InlineData("update access_token: YVj1AbCdEfGh123", "update access_token: ***")]
    [InlineData("client_secret=Yb1xSecretValue123", "client_secret=***")]
    [InlineData("redirect?code=4259428&state=ok", "redirect?code=***&state=ok")]
    [InlineData("\"code\": \"4259428\"", "\"code\": \"***")]
    public static void Redact_NamedSecretValue_ExpectValueRedacted(string stderr, string expected)
    {
        Assert.Equal(expected, YandexCliOutput.Redact(stderr));
    }

    [Fact]
    public static void Redact_LongBase64Blob_ExpectBlobRedacted()
    {
        Assert.Equal("token blob: ***", YandexCliOutput.Redact("token blob: eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.payload.sig"));
    }

    [Fact]
    public static void Redact_RegularStderrText_ExpectTextPreserved()
    {
        Assert.Equal("Generating DPOP\nSuccessfully refreshed token", YandexCliOutput.Redact("Generating DPOP\nSuccessfully refreshed token"));
    }

    [Fact]
    public static void Redact_MixedStderrText_ExpectOnlySecretsRedacted()
    {
        Assert.Equal(
            "Error: refresh failed\nrefresh_token=***\nexit status 1",
            YandexCliOutput.Redact("Error: refresh failed\nrefresh_token=tGh9AbCdEf\nexit status 1"));
    }

    [Fact]
    public static async Task ReadTail_ShortStderr_ExpectWholeText()
    {
        using var reader = new StreamReader(new MemoryStream("Successfully refreshed token"u8.ToArray()));

        Assert.Equal("Successfully refreshed token", await YandexCliOutput.ReadTailAsync(reader, YandexCliOutput.TailLimit));
    }

    [Fact]
    public static async Task ReadTail_LongStderr_ExpectOnlyTailKept()
    {
        var text = new string('a', 1200) + new string('b', 1200) + new string('c', 1200) + new string('d', 1200) + "END";
        using var reader = new StreamReader(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));

        var tail = await YandexCliOutput.ReadTailAsync(reader, YandexCliOutput.TailLimit);

        Assert.Equal(YandexCliOutput.TailLimit, tail.Length);
        Assert.Equal(text.Substring(text.Length - YandexCliOutput.TailLimit), tail);
        Assert.EndsWith("END", tail);
    }

    [Fact]
    public static async Task ReadTail_LongStderr_ExpectLastCharsOnly()
    {
        var text = new string('x', 100) + "THE-END";
        using var reader = new StreamReader(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));

        var tail = await YandexCliOutput.ReadTailAsync(reader, 50);

        Assert.Equal(50, tail.Length);
        Assert.Equal("THE-END", tail[^7..]);
    }
}
