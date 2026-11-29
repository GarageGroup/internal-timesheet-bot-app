using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentChoiceHtmlTest
{
    private const string FirstId = "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65";

    private const string SecondId = "1f4c2d7a-93b5-4e0c-8a61-5d2e7b9c4f10";

    private const string ThirdId = "c0a8d5e3-7b21-4f96-b3d4-2e6f1a9b8c57";

    private static AgentEntityCache RememberProjects()
    {
        var cache = new AgentEntityCache();
        cache.Remember(
            15,
            $$"""
            {"projects":[
              {"id":"{{FirstId}}","name":"Вилла не отображается","type":"Incident","number":"GCS-1","finProjectName":"FVI support"},
              {"id":"{{SecondId}}","name":"Вилла не отображается","type":"Incident","number":"GCS-2"},
              {"id":"{{ThirdId}}","name":"R&D <test>","type":"Lead","finProjectName":"Presales (MS)"}]}
            """);

        return cache;
    }

    [Fact]
    public static void Expand_DifferentNames_ExpectNumberedListWithIconsAndWithoutIdentifiers()
    {
        var actual = AgentChoiceHtml.Expand(
            "<p>Ответьте номером.</p>\n<choices>\n" +
            $"<choice id=\"{FirstId}\" type=\"Project\">E2E Role test</choice>\n" +
            $"<choice id=\"{SecondId}\" type=\"Opportunity\" fin=\"Presales (MS)\">Role &amp; <b>test</b></choice>\n" +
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

    [Fact]
    public static void Expand_SameNames_ExpectNumberOrFinProjectOnlyForRepeatedItems()
    {
        var actual = AgentChoiceHtml.Expand(
            "<choices>" +
            "<choice id=\"1\" type=\"Incident\" number=\"GCS-1\" fin=\"FVI support\">Вилла не отображается</choice>" +
            "<choice id=\"2\" type=\"Incident\" number=\"GCS-2\">вилла не отображается</choice>" +
            "<choice id=\"3\" type=\"Lead\" fin=\"Presales (MS)\">Some lead</choice>" +
            "<choice id=\"4\" type=\"Lead\" fin=\"Presales (Yandex)\">Some lead</choice>" +
            "<choice id=\"5\" type=\"Lead\" fin=\"Presales (MS)\">Unique lead</choice>" +
            "<choice id=\"6\" type=\"Project\">Same</choice>" +
            "<choice id=\"7\" type=\"Project\">Same</choice>" +
            "</choices>");

        Assert.Equal(
            "<ol>" +
            "<li>&#128736;️ <b>Вилла не отображается</b> (GCS-1)</li>" +
            "<li>&#128736;️ <b>вилла не отображается</b> (GCS-2)</li>" +
            "<li>&#127919; <b>Some lead</b> (Presales (MS))</li>" +
            "<li>&#127919; <b>Some lead</b> (Presales (Yandex))</li>" +
            "<li>&#127919; <b>Unique lead</b></li>" +
            "<li>&#128193; <b>Same</b></li>" +
            "<li>&#128193; <b>Same</b></li>" +
            "</ol>",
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

    [Fact]
    public static void Enrich_ItemsKnownFromToolResults_ExpectNumberAndFinProjectFromTheResultsAndIdentifiersAreKept()
    {
        var cache = RememberProjects();

        var actual = AgentChoiceHtml.Enrich(
            "<choices>" +
            $"<choice id=\"{FirstId}\" type=\"Incident\">Вилла не отображается</choice>" +
            $"<choice id=\"{SecondId}\" type=\"Incident\" number=\"WRONG\" fin=\"Made up\">Вилла не отображается</choice>" +
            $"<choice id=\"{ThirdId}\" type=\"Lead\">R&amp;D &lt;test&gt;</choice>" +
            "<choice id=\"00000000-0000-0000-0000-000000000001\" type=\"Lead\">Unknown</choice>" +
            "</choices>",
            id => cache.Find(15, id));

        Assert.Equal(
            "<choices>" +
            $"<choice id=\"{FirstId}\" type=\"Incident\" number=\"GCS-1\" fin=\"FVI support\">Вилла не отображается</choice>" +
            $"<choice id=\"{SecondId}\" type=\"Incident\" number=\"GCS-2\">Вилла не отображается</choice>" +
            $"<choice id=\"{ThirdId}\" type=\"Lead\" fin=\"Presales (MS)\">R&amp;D &lt;test&gt;</choice>" +
            "<choice id=\"00000000-0000-0000-0000-000000000001\" type=\"Lead\">Unknown</choice>" +
            "</choices>",
            actual);
    }

    [Fact]
    public static void EnrichAndExpand_TwoIncidentsOfTheSameName_ExpectTheirNumbersInTheList()
    {
        var cache = RememberProjects();

        var enriched = AgentChoiceHtml.Enrich(
            $"<choices><choice id=\"{FirstId}\" type=\"Incident\">Вилла не отображается</choice>" +
            $"<choice id=\"{SecondId}\" type=\"Incident\">Вилла не отображается</choice></choices>",
            id => cache.Find(15, id));

        Assert.Equal(
            "<ol><li>&#128736;️ <b>Вилла не отображается</b> (GCS-1)</li>" +
            "<li>&#128736;️ <b>Вилла не отображается</b> (GCS-2)</li></ol>",
            AgentChoiceHtml.Expand(enriched));
    }
}
