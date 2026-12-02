using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GarageGroup.Internal.Timesheet;

// Words of the meeting table in the language of the user. Count returns "3 встречи" or "3 meetings"
internal sealed record class AgentMeetingLabels(Func<int, string> Count, string Cancelled);

// The model describes meetings as data in a <meetings> block, and this class turns the block into a table
// that looks like the table of time entries:
//
// <meetings from="2026-11-30" to="2026-12-06">
//   <day date="2026-12-02">
//     <meeting time="14:30–15:00" recurring>
//       <project type="Project">AMBY. Support</project><subject>Sync</subject><people>Anna Petrova, Ivan Sidorov</people>
//     </meeting>
//   </day>
// </meetings>
//
// With 'from' and 'to' the block is a list of a period and every day gets its own heading row, without them it is one day
internal static partial class AgentMeetingHtml
{
    private const string TableOpen = "<table bordered compact>";

    private const string TableClose = "</table>";

    private const string RecurringMark = " 🔁";

    // Returns the answer with every block replaced by a table. A long list is returned as several messages
    internal static IReadOnlyList<string> Expand(string text, AgentMeetingLabels labels, string? locale)
    {
        var messages = new List<string>();
        var current = new StringBuilder();
        var currentIndex = 0;

        foreach (Match match in BlockRegex().Matches(text))
        {
            _ = current.Append(text, currentIndex, match.Index - currentIndex);
            currentIndex = match.Index + match.Length;

            var tables = Render(match, labels, locale);
            for (var index = 0; index < tables.Count; index++)
            {
                if (index > 0)
                {
                    messages.Add(current.ToString());
                    _ = current.Clear();
                }

                _ = current.Append(tables[index]);
            }
        }

        _ = current.Append(text, currentIndex, text.Length - currentIndex);
        if (string.IsNullOrWhiteSpace(current.ToString()) is false || messages.Count is 0)
        {
            messages.Add(current.ToString());
        }

        return messages;
    }

    private static List<string> Render(Match block, AgentMeetingLabels labels, string? locale)
    {
        var days = ReadDays(block.Groups["body"].Value);
        if (days.Count is 0)
        {
            return [];
        }

        var attributes = block.Groups["attributes"].Value;
        var from = ReadDate(FromRegex().Match(attributes).Groups["value"].Value);
        var to = ReadDate(ToRegex().Match(attributes).Groups["value"].Value);
        var isPeriod = days.Count > 1 || (from is not null && to is not null);

        var heading = isPeriod switch
        {
            false => Paragraph(AgentDateFormat.Format(days[0].Date, locale)),
            _ when from is not null && to is not null => Paragraph(AgentDateFormat.FormatPeriod(from.Value, to.Value)),
            _ => string.Empty
        };

        var tables = new List<string>();
        var table = new StringBuilder(heading).Append(TableOpen);
        var rowCount = 0;

        foreach (var day in days)
        {
            var dayRow = isPeriod
                ? $"<tr><th align=\"left\">{Encode(AgentDateFormat.FormatDay(day.Date, locale))}</th>" +
                  $"<th align=\"right\">{Encode(labels.Count(day.Meetings.Count))}</th></tr>"
                : null;

            var isDayRowPending = dayRow is not null;

            foreach (var meeting in day.Meetings)
            {
                var row = CreateMeetingRow(meeting, labels, isTimeBold: isPeriod is false);
                var length = row.Length + (isDayRowPending ? dayRow!.Length : 0) + TableClose.Length;

                if (rowCount > 0 && (rowCount + 2 > AgentTimesheetHtml.MaxRowsPerMessage || table.Length + length > AgentTimesheetHtml.MaxLengthPerMessage))
                {
                    tables.Add(table.Append(TableClose).ToString());
                    table = new StringBuilder(TableOpen);
                    rowCount = 0;

                    // The rest of the day goes to the next message, so the day heading is repeated there
                    isDayRowPending = dayRow is not null;
                }

                if (isDayRowPending)
                {
                    _ = table.Append(dayRow);
                    rowCount++;
                    isDayRowPending = false;
                }

                _ = table.Append(row);
                rowCount++;
            }
        }

        tables.Add(table.Append(TableClose).ToString());
        return tables;
    }

    // The project with its icon or the title in bold, then the title under the project, the people and the place; the time on the right
    internal static string CreateMeetingRow(AgentMeeting meeting, AgentMeetingLabels labels, bool isTimeBold)
    {
        var lines = new List<string>();
        var recurring = meeting.IsRecurring ? RecurringMark : string.Empty;

        if (meeting.Project.Length > 0)
        {
            var icon = AgentProjectTypeIcon.Find(meeting.ProjectType) is string found ? Encode(found) + " " : string.Empty;
            lines.Add(icon + "<b>" + Encode(meeting.Project) + "</b>" + recurring);

            if (meeting.Subject.Length > 0)
            {
                lines.Add(Encode(meeting.Subject));
            }
        }
        else
        {
            lines.Add("<b>" + Encode(meeting.Subject) + "</b>" + recurring);
        }

        if (meeting.IsCancelled)
        {
            lines.Add("<i>" + Encode(labels.Cancelled) + "</i>");
        }

        if (meeting.People.Length > 0)
        {
            lines.Add(Encode(meeting.People));
        }

        if (meeting.Place.Length > 0)
        {
            lines.Add("📍 " + Encode(meeting.Place));
        }

        return new StringBuilder("<tr><td>")
            .AppendJoin("<br>", lines)
            .Append("</td><td align=\"right\">")
            .Append(isTimeBold ? "<b>" : string.Empty)
            .Append(Encode(meeting.Time))
            .Append(isTimeBold ? "</b>" : string.Empty)
            .Append("</td></tr>")
            .ToString();
    }

    // Russian has three forms: 1 встреча, 2 встречи, 5 встреч, 21 встреча
    internal static string SelectCountForm(int count, string? locale, string one, string few, string many)
    {
        var format = locale?.StartsWith("en", StringComparison.OrdinalIgnoreCase) is true
            ? count is 1 ? one : many
            : (count % 10, count % 100) switch
            {
                (1, not 11) => one,
                (2 or 3 or 4, < 12 or > 14) => few,
                _ => many
            };

        return string.Format(CultureInfo.CurrentCulture, format, count);
    }

    private static List<AgentMeetingDay> ReadDays(string body)
    {
        var days = new Dictionary<DateOnly, List<AgentMeeting>>();

        foreach (Match dayMatch in DayRegex().Matches(body))
        {
            if (ReadDate(dayMatch.Groups["date"].Value) is not DateOnly date)
            {
                continue;
            }

            var meetings = days.TryGetValue(date, out var existing) ? existing : days[date] = [];
            foreach (Match meetingMatch in MeetingRegex().Matches(dayMatch.Groups["body"].Value))
            {
                var attributes = meetingMatch.Groups["attributes"].Value;
                var content = meetingMatch.Groups["body"].Value;
                var project = ProjectRegex().Match(content);

                meetings.Add(
                    new(
                        Time: Decode(TimeRegex().Match(attributes).Groups["value"].Value),
                        Subject: Decode(SubjectRegex().Match(content).Groups["value"].Value),
                        Project: Decode(project.Groups["value"].Value),
                        ProjectType: Decode(project.Groups["type"].Value),
                        People: Decode(PeopleRegex().Match(content).Groups["value"].Value),
                        Place: Decode(PlaceRegex().Match(content).Groups["value"].Value),
                        IsRecurring: RecurringRegex().IsMatch(attributes),
                        IsCancelled: CancelledRegex().IsMatch(attributes)));
            }
        }

        return [.. days.Where(static day => day.Value.Count > 0).OrderBy(static day => day.Key).Select(static day => new AgentMeetingDay(day.Key, day.Value))];
    }

    private static DateOnly? ReadDate(string value)
        =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    // The values are plain text: tags the model may have put inside are removed, entities are decoded once
    private static string Decode(string value)
        =>
        WebUtility.HtmlDecode(InnerTagRegex().Replace(value, string.Empty)).Trim();

    private static string Encode(string value)
        =>
        AgentRichHtml.Encode(value);

    private static string Paragraph(string text)
        =>
        "<p>" + Encode(text) + "</p>";

    internal sealed record class AgentMeeting(
        string Time, string Subject, string Project, string ProjectType, string People, string Place, bool IsRecurring, bool IsCancelled);

    private sealed record class AgentMeetingDay(DateOnly Date, List<AgentMeeting> Meetings);

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline;

    [GeneratedRegex(@"<meetings(?<attributes>[^>]*)>(?<body>.*?)</meetings>", Options)]
    private static partial Regex BlockRegex();

    [GeneratedRegex("""<day\s+date="(?<date>[^"]*)"[^>]*>(?<body>.*?)</day>""", Options)]
    private static partial Regex DayRegex();

    [GeneratedRegex(@"<meeting(?<attributes>(?:\s[^>]*)?)>(?<body>.*?)</meeting>", Options)]
    private static partial Regex MeetingRegex();

    [GeneratedRegex("""<project(?:\s+type="(?<type>[^"]*)")?[^>]*>(?<value>.*?)</project>""", Options)]
    private static partial Regex ProjectRegex();

    [GeneratedRegex(@"<subject>(?<value>.*?)</subject>", Options)]
    private static partial Regex SubjectRegex();

    [GeneratedRegex(@"<people>(?<value>.*?)</people>", Options)]
    private static partial Regex PeopleRegex();

    [GeneratedRegex(@"<place>(?<value>.*?)</place>", Options)]
    private static partial Regex PlaceRegex();

    [GeneratedRegex("""\btime="(?<value>[^"]*)" """, Options | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex TimeRegex();

    [GeneratedRegex("""\bfrom="(?<value>[^"]*)" """, Options | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex FromRegex();

    [GeneratedRegex("""\bto="(?<value>[^"]*)" """, Options | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ToRegex();

    [GeneratedRegex(@"\brecurring\b", Options)]
    private static partial Regex RecurringRegex();

    [GeneratedRegex(@"\bcancelled\b", Options)]
    private static partial Regex CancelledRegex();

    [GeneratedRegex(@"<[^>]*>", Options)]
    private static partial Regex InnerTagRegex();
}
