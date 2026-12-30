using System;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class YandexBrowserEnrollmentTest
{
    [Theory]
    [InlineData("?state=expected&code=sample", true)]
    [InlineData("?state=other&code=sample", false)]
    [InlineData("?state=expected&state=other&code=sample", false)]
    [InlineData("?state=expected&code=sample&code=other", false)]
    [InlineData("?state=expected&error=access_denied", false)]
    [InlineData("?state=expected&code=sample\r\nX-Test: value", false)]
    public static void IsCallback_ValidatesStateAndCode_RejectsAmbiguousInput(string query, bool expected)
    {
        var enrollment = new YandexBrowserEnrollment("https://login.example.test", new Uri("http://127.0.0.1:41234/auth/callback"), "expected");
        Assert.Equal(expected, enrollment.IsCallback(query));
    }

    [Theory]
    [InlineData(
        "Welcome! This command will take you through the configuration process.\r\nDo you want to initialize file system auth keys? [y/N] Successfully initialized file system auth keys\r\nChoose default DPOP authentication method (must be initialized):\r\n [1] none\r\n [2] file-system\r\n",
        "2")]
    [InlineData(
        "Choose default DPOP authentication method (must be initialized):\r\n [1] none\r\n [2] yubikey\r\n",
        "2")]
    [InlineData(
        "Pick desired action:\r\n [1] re-initialize the 'tg-11' profile with new settings\r\n [2] create new\r\n",
        "1")]
    [InlineData(
        "Please select cloud to use:\r\n [1] Garage Group (id = a1b2c3d4)\r\n [2] Other Cloud (id = e5f6a7b8)\r\n",
        "1")]
    [InlineData(
        "Please select folder to use:\r\n [1] default\r\n [2] other\r\n",
        "1")]
    public static void SelectNumericChoice_ConsolePrompts_ExpectExpectedChoice(string prefix, string expected)
    {
        Assert.Equal(expected, YandexEnrollmentCli.SelectNumericChoice(prefix));
    }

    [Fact]
    public static void SelectNumericChoice_EmptyPrefix_ExpectInvalidOperationException()
    {
        _ = Assert.Throws<InvalidOperationException>(() => YandexEnrollmentCli.SelectNumericChoice(string.Empty));
    }
}
