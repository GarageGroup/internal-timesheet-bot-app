using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GarageGroup.Internal.Timesheet;

// What the bot asks the calendar before a meeting is shown for confirmation: whether its people are free at its time.
// People are the addresses to ask about; Existing are those of them who are already in the meeting being changed
internal sealed record class AgentMeetingScheduleRequest(string[] People, string From, string To, string? TimeZone, string[] Existing);

// The free or busy status of a person at the time of a meeting, as get_schedule returns it
internal sealed record class AgentPersonStatus(string Email, bool IsUser, string Status);

internal static partial class AgentMeetingSchedule
{
    internal const string FunctionName = "get_schedule";

    internal const string CreateFunctionName = "create_meeting";

    internal const string UpdateFunctionName = "update_meeting";

    internal const string AttendeesName = "attendees";

    internal const string AddAttendeesName = "addAttendees";

    // The argument of a meeting attendee that stands for the user
    internal const string MeKeyword = "me";

    private const int MaxDepth = 6;

    // A new meeting: its attendees at its time. For a series it is the first meeting
    internal static AgentMeetingScheduleRequest? ForCreate(IReadOnlyDictionary<string, JsonElement> arguments)
    {
        var people = GetList(arguments, AttendeesName);
        var start = GetText(arguments, "start");
        var end = GetText(arguments, "end");

        return people.Length is 0 || start is null || end is null
            ? null
            : new(people, start, end, GetText(arguments, "timeZone"), []);
    }

    // A change of one meeting. A new time is checked for everyone who stays in the meeting and for the invited people;
    // without a new time only the invited people are checked, at the time the meeting has.
    // A change of a whole series is not checked: its meetings are on many days
    internal static AgentMeetingScheduleRequest? ForUpdate(IReadOnlyDictionary<string, JsonElement> arguments, string? meetingJson)
    {
        if (string.Equals(GetText(arguments, "scope"), "series", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var meeting = FindObject(meetingJson, "attendees");
        var oldStart = meeting is null ? null : GetText(meeting.Value, "start");
        var oldEnd = meeting is null ? null : GetText(meeting.Value, "end");

        var added = GetList(arguments, AddAttendeesName);
        var newStart = GetText(arguments, "start");
        var newEnd = GetText(arguments, "end");

        if (newStart is null && newEnd is null)
        {
            return added.Length is 0 || oldStart is null || oldEnd is null ? null : new(added, oldStart, oldEnd, TimeZone: null, []);
        }

        var start = newStart ?? oldStart;

        // A new start without an end keeps the duration, as the calendar does
        var end = newEnd ?? (newStart is null ? null : AddDuration(newStart, oldStart, oldEnd));
        if (start is null || end is null)
        {
            return null;
        }

        var removed = GetList(arguments, "removeAttendees");
        var existing = meeting is null
            ? []
            : ReadAttendees(meeting.Value)
                .Where(address => removed.Contains(address, StringComparer.OrdinalIgnoreCase) is false)
                .Where(address => added.Contains(address, StringComparer.OrdinalIgnoreCase) is false)
                .ToArray();

        string[] people = [.. existing, .. added];
        return people.Length is 0 ? null : new(people, start, end, GetText(arguments, "timeZone"), existing);
    }

    // The statuses of the people from the result of get_schedule. An MCP tool may return its JSON as a text inside the result
    internal static AgentPersonStatus[] ReadStatuses(string? scheduleJson)
    {
        var schedule = FindObject(scheduleJson, "people");
        if (schedule is null || schedule.Value.GetProperty("people").ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<AgentPersonStatus>();
        foreach (var person in schedule.Value.GetProperty("people").EnumerateArray())
        {
            if (person.ValueKind is JsonValueKind.Object && GetText(person, "email") is { } email && GetText(person, "status") is { } status)
            {
                var isUser = person.TryGetProperty("isUser", out var flag) && flag.ValueKind is JsonValueKind.True;
                result.Add(new(email, isUser, status));
            }
        }

        return [.. result];
    }

    // The status of an attendee the model passed: by the address, and for 'me' the status of the user
    internal static string? FindStatus(AgentPersonStatus[] statuses, string attendee)
    {
        var value = attendee.Trim();
        var isMe = string.Equals(value, MeKeyword, StringComparison.OrdinalIgnoreCase);

        return Array.Find(statuses, status => isMe ? status.IsUser : string.Equals(status.Email, value, StringComparison.OrdinalIgnoreCase))?.Status;
    }

    // The addresses of the attendees of a meeting from get_meeting, without the user
    private static IEnumerable<string> ReadAttendees(JsonElement meeting)
    {
        if (meeting.GetProperty("attendees").ValueKind is not JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var attendee in meeting.GetProperty("attendees").EnumerateArray())
        {
            if (attendee.ValueKind is JsonValueKind.Object && GetText(attendee, "email") is { } email &&
                (attendee.TryGetProperty("isUser", out var isUser) && isUser.ValueKind is JsonValueKind.True) is false)
            {
                yield return email;
            }
        }
    }

    // The end of a meeting moved to a new start: the new start plus the old duration, written the way the start is
    internal static string? AddDuration(string newStart, string? oldStart, string? oldEnd)
    {
        if (DateTimeOffset.TryParse(oldStart, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from) is false ||
            DateTimeOffset.TryParse(oldEnd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var to) is false || to <= from)
        {
            return null;
        }

        var value = newStart.Trim();
        var duration = to - from;

        if (OffsetRegex().IsMatch(value))
        {
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset)
                ? withOffset.Add(duration).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)
                : null;
        }

        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? local.Add(duration).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)
            : null;
    }

    [GeneratedRegex(@"(?:[Zz]|[+-]\d{2}:?\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex OffsetRegex();

    private static string? GetText(IReadOnlyDictionary<string, JsonElement> arguments, string name)
        =>
        arguments.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()) is false
            ? value.GetString()!.Trim()
            : null;

    private static string? GetText(JsonElement element, string name)
        =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()) is false
            ? value.GetString()!.Trim()
            : null;

    private static string[] GetList(IReadOnlyDictionary<string, JsonElement> arguments, string name)
        =>
        arguments.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.Array
            ? [.. value.EnumerateArray()
                .Where(static item => item.ValueKind is JsonValueKind.String && string.IsNullOrWhiteSpace(item.GetString()) is false)
                .Select(static item => item.GetString()!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)]
            : [];

    // The first object of the tool result that has the property
    private static JsonElement? FindObject(string? json, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return FindObject(document.RootElement, propertyName, depth: 0);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? FindObject(JsonElement element, string propertyName, int depth)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object when element.TryGetProperty(propertyName, out _):
                return element.Clone();

            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (FindObject(property.Value, propertyName, depth + 1) is JsonElement found)
                    {
                        return found;
                    }
                }

                return null;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (FindObject(item, propertyName, depth + 1) is JsonElement found)
                    {
                        return found;
                    }
                }

                return null;

            case JsonValueKind.String when element.GetString() is { Length: > 1 } text && text[0] is '{' or '[':
                try
                {
                    using var nested = JsonDocument.Parse(text);
                    return FindObject(nested.RootElement, propertyName, depth + 1);
                }
                catch (JsonException)
                {
                    return null;
                }

            default:
                return null;
        }
    }
}

// The icon of a free or busy status. It follows the name of a person, the way the icon of an answer to an invitation does
internal static class AgentScheduleIcon
{
    private static readonly Dictionary<string, string> Icons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["free"] = "🟢",
        ["tentative"] = "🟡",
        ["busy"] = "🔴",
        ["oof"] = "🌴",
        ["workingElsewhere"] = "🏠",
        ["unknown"] = "⚪"
    };

    internal static string? Find(string? status)
        =>
        status is not null && Icons.TryGetValue(status.Trim(), out var icon) ? icon : null;

    // "Anna 🟢" is the name and the icon with the space in front of it: the name may have a translation of its own
    internal static (string Text, string Icon) Split(string item)
    {
        foreach (var icon in Icons.Values)
        {
            if (item.EndsWith(" " + icon, StringComparison.Ordinal))
            {
                return (item[..^(icon.Length + 1)], " " + icon);
            }
        }

        return (item, string.Empty);
    }
}
