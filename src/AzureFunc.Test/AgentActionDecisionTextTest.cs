using System.Globalization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentActionDecisionTextTest
{
    [Theory]
    [InlineData("✅ Подтвердить", true)]
    [InlineData("подтвердить", true)]
    [InlineData("  ПОДТВЕРДИТЬ!  ", true)]
    [InlineData("✅ Confirm", true)]
    [InlineData("confirm.", true)]
    [InlineData("❌ Отменить", false)]
    [InlineData("отменить", false)]
    [InlineData("❌ Cancel", false)]
    [InlineData("Cancel", false)]
    public static void TryParse_DecisionText_ExpectDecision(string text, bool expected)
    {
        Assert.True(AgentActionDecisionText.TryParse(text, out var isConfirmed));
        Assert.Equal(expected, isConfirmed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("✅")]
    [InlineData("да")]
    [InlineData("подтверди списание за вчера")]
    [InlineData("отменить подписку на уведомления")]
    [InlineData("не подтвердить")]
    [InlineData("1")]
    public static void TryParse_AnotherText_ExpectFalse(string? text)
        =>
        Assert.False(AgentActionDecisionText.TryParse(text, out _));

    // The buttons of the card are the texts of the resources, so every one of them must be recognized as a decision
    [Theory]
    [InlineData("ru")]
    [InlineData("en")]
    public static void TryParse_ButtonTextsOfTheResources_ExpectDecisions(string culture)
    {
        var factory = new ResourceManagerStringLocalizerFactory(
            Options.Create(new LocalizationOptions { ResourcesPath = "Resources" }), NullLoggerFactory.Instance);

        var localizer = factory.Create(AgentToolActionResource.BaseName, typeof(AgentActionDecisionText).Assembly.GetName().Name!);

        var previousCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new(culture);

        try
        {
            Assert.True(AgentActionDecisionText.TryParse(localizer[AgentToolActionResource.ConfirmButton], out var isConfirmed));
            Assert.True(isConfirmed);

            Assert.True(AgentActionDecisionText.TryParse(localizer[AgentToolActionResource.CancelButton], out var isCancelConfirmed));
            Assert.False(isCancelConfirmed);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }
}
