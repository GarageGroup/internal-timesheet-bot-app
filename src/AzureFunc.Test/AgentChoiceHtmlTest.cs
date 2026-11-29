using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentChoiceHtmlTest
{
    private const string FirstId = "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65";

    private const string SecondId = "1f4c2d7a-93b5-4e0c-8a61-5d2e7b9c4f10";

    private const string ThirdId = "c0a8d5e3-7b21-4f96-b3d4-2e6f1a9b8c57";

    [Fact]
    public static void Expand_DifferentNames_ExpectNumberedListWithIconsAndWithoutIdentifiers()
    {
        var actual = AgentChoiceHtml.Expand(
            "<p>Ответьте номером.</p>\n<choices>\n" +
            $"<choice id=\"{FirstId}\" type=\"Project\">E2E Role test</choice>\n" +
            $"<choice id=\"{SecondId}\" type=\"Opportunity\">Role &amp; <b>test</b></choice>\n" +
            $"<choice id=\"{ThirdId}\" type=\"Unknown\">Another</choice>\n" +
            "</choices>");

        Assert.Equal(
            "<p>Ответьте номером.</p>\n<ol>" +
            "<li>&#128193; <b>E2E Role test</b></li>" +
            "<li>&#129309; <b>Role &amp; test</b></li>" +
            "<li><b>Another</b></li>" +
            "</ol>",
            actual);

        Assert.DoesNotContain(FirstId, actual);

        // The message sanitizer accepts the list as it is; it only drops the line break between the blocks
        Assert.Equal(actual.Replace("\n", string.Empty), AgentRichHtml.Prepare(actual).Html);
    }

    // The items of the same name differ by the identifier, which the user does not see: every one of them is shown
    [Fact]
    public static void Expand_SameNames_ExpectEveryItemIsShownInTheOrderOfTheBlock()
    {
        var actual = AgentChoiceHtml.Expand(
            $"<choices><choice id=\"{FirstId}\" type=\"Incident\">Вилла не отображается</choice>" +
            $"<choice id=\"{SecondId}\" type=\"Incident\">Вилла не отображается</choice>" +
            $"<choice id=\"{ThirdId}\" type=\"Lead\">Some lead</choice></choices>");

        Assert.Equal(
            "<ol><li>&#128736;️ <b>Вилла не отображается</b></li>" +
            "<li>&#128736;️ <b>Вилла не отображается</b></li>" +
            "<li>&#127919; <b>Some lead</b></li></ol>",
            actual);
    }

    [Theory]
    [InlineData("Текст без блока")]
    [InlineData("<ol><li>Обычный список</li></ol>")]
    public static void Expand_TextWithoutBlock_ExpectTextIsKept(string text)
        =>
        Assert.Equal(text, AgentChoiceHtml.Expand(text));

    [Fact]
    public static void Expand_BlockWithoutItems_ExpectBlockIsRemoved()
        =>
        Assert.Equal("Текст ", AgentChoiceHtml.Expand("Текст <choices>\n</choices>"));
}
