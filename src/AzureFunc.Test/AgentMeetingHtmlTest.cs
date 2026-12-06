using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentMeetingHtmlTest
{
    private static readonly AgentMeetingLabels Labels = new(
        Count: static count => AgentMeetingHtml.SelectCountForm(count, "ru", "{0} встреча", "{0} встречи", "{0} встреч"),
        Cancelled: "отменена")
    {
        MorePeople = "и ещё {0}"
    };

    [Fact]
    public static void Expand_PeriodBlock_ExpectTableForEveryDayWithTimeTitleAndSecondRowOfDetails()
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
            "<p>30.11.2026 – 06.12.2026</p>" +
            "<p><b>2 декабря, среда</b> · 2 встречи</p><table bordered compact>" +
            "<tr><td>14:30–15:00</td><td><b>Code Review</b> 🔁</td></tr>" +
            "<tr><td colspan=\"2\">↳ 👥 Pavel Moskovoy, Anna &amp; Co</td></tr>" +
            "<tr><td>16:00–16:30</td><td><b>Test</b></td></tr>" +
            "<tr><td colspan=\"2\">↳ &#128193; AMBY. Support<br>  👥 Kristina Yakovleva<br>  📍 Room 1</td></tr>" +
            "</table>" +
            "<p><b>4 декабря, пятница</b> · 1 встреча</p><table bordered compact>" +
            "<tr><td>12:00–12:30</td><td><b>Sync</b> <i>отменена</i></td></tr>" +
            "</table>",
            actual.Trim());
    }

    [Fact]
    public static void Expand_OneDayBlock_ExpectDateHeadingAndOneTable()
    {
        const string Text =
            """Вот встречи:<meetings><day date="2026-12-02"><meeting time="17:00–17:30"><subject>Test</subject></meeting></day></meetings>""";

        var actual = Assert.Single(AgentMeetingHtml.Expand(Text, Labels, "ru"));

        Assert.Equal(
            "Вот встречи:<p>2 декабря 2026, среда</p><table bordered compact>" +
            "<tr><td>17:00–17:30</td><td><b>Test</b></td></tr></table>",
            actual);
    }

    [Theory]
    [InlineData("A, B, C, D, E", "A, B, C, D, E")]
    [InlineData("A, B, C, D, E, F", "A, B, C, D, E и ещё 1")]
    [InlineData("A, B, C, D, E, F, G", "A, B, C, D, E и ещё 2")]
    [InlineData(" A, , B, C, D, E, F, ", "A, B, C, D, E и ещё 1")]
    public static void ShortenPeople_ExpectFirstFiveAndTheRestCounted(string people, string expected)
        =>
        Assert.Equal(expected, AgentMeetingHtml.ShortenPeople(people, Labels));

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
