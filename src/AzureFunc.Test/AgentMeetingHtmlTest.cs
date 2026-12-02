using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentMeetingHtmlTest
{
    private static readonly AgentMeetingLabels Labels = new(
        Count: static count => AgentMeetingHtml.SelectCountForm(count, "ru", "{0} встреча", "{0} встречи", "{0} встреч"),
        Cancelled: "отменена");

    [Fact]
    public static void Expand_PeriodBlock_ExpectTableWithDayRowsProjectSubjectPeopleAndTime()
    {
        const string Text =
            """
            <meetings from="2026-11-30" to="2026-12-06">
            <day date="2026-12-02">
            <meeting time="14:30–15:00" recurring><subject>Code Review</subject><people>Pavel Moskovoy, Anna &amp; Co</people></meeting>
            <meeting time="16:00–16:30"><project type="Project">AMBY. Support</project><subject>Test</subject><people>Kristina Yakovleva</people><place>Room 1</place></meeting>
            </day>
            <day date="2026-12-04"><meeting time="12:00–12:30" cancelled><subject>Sync</subject></meeting></day>
            </meetings>
            """;

        var actual = Assert.Single(AgentMeetingHtml.Expand(Text, Labels, "ru"));

        Assert.Equal(
            "<p>30.11.2026 – 06.12.2026</p><table bordered compact>" +
            "<tr><th align=\"left\">2 декабря, среда</th><th align=\"right\">2 встречи</th></tr>" +
            "<tr><td><b>Code Review</b> 🔁<br>Pavel Moskovoy, Anna &amp; Co</td><td align=\"right\">14:30–15:00</td></tr>" +
            "<tr><td>&#128193; <b>AMBY. Support</b><br>Test<br>Kristina Yakovleva<br>📍 Room 1</td><td align=\"right\">16:00–16:30</td></tr>" +
            "<tr><th align=\"left\">4 декабря, пятница</th><th align=\"right\">1 встреча</th></tr>" +
            "<tr><td><b>Sync</b><br><i>отменена</i></td><td align=\"right\">12:00–12:30</td></tr>" +
            "</table>",
            actual.Trim());
    }

    [Fact]
    public static void Expand_OneDayBlock_ExpectDateHeadingAndBoldTimeWithoutDayRow()
    {
        const string Text =
            """Вот встречи:<meetings><day date="2026-12-02"><meeting time="17:00–17:30"><subject>Test</subject></meeting></day></meetings>""";

        var actual = Assert.Single(AgentMeetingHtml.Expand(Text, Labels, "ru"));

        Assert.Equal(
            "Вот встречи:<p>2 декабря 2026, среда</p><table bordered compact>" +
            "<tr><td><b>Test</b></td><td align=\"right\"><b>17:00–17:30</b></td></tr></table>",
            actual);
    }

    [Fact]
    public static void Expand_TextWithoutBlock_ExpectTextAsItIs()
        =>
        Assert.Equal(["Встреч нет."], AgentMeetingHtml.Expand("Встреч нет.", Labels, "ru"));

    [Theory]
    [InlineData(1, "ru", "1 встреча")]
    [InlineData(3, "ru", "3 встречи")]
    [InlineData(5, "ru", "5 встреч")]
    [InlineData(11, "ru", "11 встреч")]
    [InlineData(12, "ru", "12 встреч")]
    [InlineData(21, "ru", "21 встреча")]
    [InlineData(22, "ru", "22 встречи")]
    [InlineData(1, "en", "1 meeting")]
    [InlineData(3, "en", "3 meetings")]
    public static void SelectCountForm_ExpectPluralFormOfTheLanguage(int count, string locale, string expected)
        =>
        Assert.Equal(
            expected,
            locale is "en"
                ? AgentMeetingHtml.SelectCountForm(count, locale, "{0} meeting", "{0} meetings", "{0} meetings")
                : AgentMeetingHtml.SelectCountForm(count, locale, "{0} встреча", "{0} встречи", "{0} встреч"));
}
