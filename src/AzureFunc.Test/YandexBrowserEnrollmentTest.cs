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
}
