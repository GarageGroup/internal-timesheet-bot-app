using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GarageGroup.Internal.Timesheet;

// Remembers objects returned by the tools (projects, time entries) so that identifiers in a prepared action
// can be shown to the user as names. The names come from the API, not from the model, so the preview can be trusted
// An object returned by a tool: its one-line description and, for objects without a name, its fields
internal sealed record class AgentEntity(string Display, AgentActionArgument[]? Details = null)
{
    // The project the time logged for this lead, opportunity or incident is accounted for; null for a project
    public string? FinProject { get; init; }
}

internal sealed partial class AgentEntityCache
{
    private const int MaxEntitiesPerUser = 500;

    private const int MaxDepth = 6;

    // Shorter ids, such as codes and numbers, are not ids of objects worth a name in the preview
    private const int MinOpaqueIdLength = 32;

    // Fields that describe an object without a name, in the order they are shown
    private static readonly string[] SummaryFields = ["date", "projectName", "duration", "description"];

    // A value that the preview replaces with a localized text, for example the project type
    internal static string CreateValueToken(string value)
        =>
        $"\u27E6{value}\u27E7";

    [GeneratedRegex("\u27E6([A-Za-z0-9_]+)\u27E7", RegexOptions.CultureInvariant)]
    internal static partial Regex ValueTokenRegex();

    private readonly ConcurrentDictionary<long, UserEntities> users = new();

    public void Remember(long telegramUserId, string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            Remember(users.GetOrAdd(telegramUserId, static _ => new()), document.RootElement, depth: 0);
        }
        catch (JsonException)
        {
            // The tool result is not JSON: there is nothing to remember
        }
    }

    // Remembers an object that is not returned by a tool, such as a rule of the user kept by the bot
    public void Remember(long telegramUserId, string id, AgentEntity entity)
        =>
        users.GetOrAdd(telegramUserId, static _ => new()).Set(Guid.TryParse(id, out var guid) ? guid.ToString("D") : id, entity);

    public string? FindDisplay(long telegramUserId, string id)
        =>
        Find(telegramUserId, id)?.Display;

    public AgentEntity? Find(long telegramUserId, string id)
        =>
        users.TryGetValue(telegramUserId, out var entities) ? entities.Find(id) : null;

    private static void Remember(UserEntities entities, JsonElement element, int depth)
    {
        if (depth > MaxDepth)
        {
            return;
        }

        if (element.ValueKind is JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Remember(entities, item, depth + 1);
            }

            return;
        }

        // An MCP tool returns its JSON as the text of the result, so a string that holds JSON is read as well
        if (element.ValueKind is JsonValueKind.String && element.GetString() is { Length: > 1 } json && json[0] is '{' or '[')
        {
            try
            {
                using var nested = JsonDocument.Parse(json);
                Remember(entities, nested.RootElement, depth + 1);
            }
            catch (JsonException)
            {
                // The text only looks like JSON
            }

            return;
        }

        if (element.ValueKind is not JsonValueKind.Object)
        {
            return;
        }

        // The calendar gives the time zone of the user with the meetings: a meeting in another time zone is confirmed in the user's time
        // The time zone a meeting was set in ('original') has no id and is not the user's
        if (GetText(element, "timeZone") is { Length: > 0 } userTimeZone &&
            (element.TryGetProperty("meetings", out _) || element.TryGetProperty("utcOffset", out _) && element.TryGetProperty("id", out _)))
        {
            entities.Set(UserTimeZoneKey, new(userTimeZone));
        }

        // A person found by the calendar is remembered by the address, so the preview shows the name instead of it
        if (GetText(element, "email") is { } email && email.Contains('@') && GetText(element, "name") is { Length: > 0 } personName)
        {
            entities.Set(email.Trim(), new(personName));
        }

        if (element.TryGetProperty("id", out var idElement) && idElement.ValueKind is JsonValueKind.String &&
            BuildDisplay(element) is string display)
        {
            var text = idElement.GetString().OrEmpty();

            // A Dataverse object has a GUID. A calendar meeting has a long opaque id and is remembered only with its name
            if (Guid.TryParse(text, out var id))
            {
                entities.Set(id.ToString("D"), new(display, BuildDetails(element)) { FinProject = FindFinProject(element) });
            }
            else if (text.Length >= MinOpaqueIdLength && element.TryGetProperty("name", out _))
            {
                entities.Set(text, new(display, KeepSeries(BuildMeetingDetails(element), entities.Find(text)?.Details)));
            }
        }

        foreach (var property in element.EnumerateObject())
        {
            Remember(entities, property.Value, depth + 1);
        }
    }

    private static string? BuildDisplay(JsonElement element)
    {
        if (element.TryGetProperty("name", out var name) && name.ValueKind is JsonValueKind.String &&
            string.IsNullOrWhiteSpace(name.GetString()) is false)
        {
            return name.GetString();
        }

        var parts = SummaryFields.Select(field => GetSummaryText(element, field)).Where(static text => string.IsNullOrWhiteSpace(text) is false).ToArray();
        return parts.Length > 0 ? string.Join(" · ", parts) : null;
    }

    internal const string FinProjectDetailName = "finProject";

    // An item of a project list has a name, a type and, unless it is a project, the project it is accounted for
    private static string? FindFinProject(JsonElement element)
    {
        if (element.TryGetProperty("name", out _) is false ||
            string.Equals(GetText(element, "type"), ProjectTypeName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var finProject = GetText(element, "finProjectName");
        return string.IsNullOrWhiteSpace(finProject) ? null : finProject;
    }

    private const string ProjectTypeName = "Project";

    // A time entry is described with the same fields as the arguments that create it: date, project, duration, description
    private static AgentActionArgument[]? BuildDetails(JsonElement element)
    {
        if (element.TryGetProperty("name", out _))
        {
            return null;
        }

        var details = new List<AgentActionArgument>();
        AddDetail(details, "date", GetText(element, "date"));

        var projectName = GetText(element, "projectName");
        if (string.IsNullOrWhiteSpace(projectName) is false)
        {
            var projectType = GetText(element, "projectType");

            details.Add(new("id", GetText(element, "projectId") ?? projectName, projectName));
            AddDetail(details, "type", projectType);

            // A lead, an opportunity and an incident are related to a project the time is accounted for.
            // For a time entry of a project it is the project itself, so it is not repeated
            if (string.Equals(projectType, ProjectTypeName, StringComparison.OrdinalIgnoreCase) is false)
            {
                AddDetail(details, FinProjectDetailName, GetText(element, "finProjectName"));
            }
        }

        AddDetail(details, "duration", GetText(element, "duration"));
        AddDetail(details, "description", GetText(element, "description"));

        return details.Count > 1 ? [.. details] : null;
    }

    // A calendar meeting is described with the arguments that change it, so a change shows the old value struck out
    private static AgentActionArgument[]? BuildMeetingDetails(JsonElement element)
    {
        if (string.IsNullOrWhiteSpace(GetText(element, "subject")) || string.IsNullOrWhiteSpace(GetText(element, "start")))
        {
            return null;
        }

        var details = new List<AgentActionArgument>();
        AddDetail(details, "subject", GetText(element, "subject"));
        AddDetail(details, "start", GetText(element, "start"));
        AddDetail(details, "end", GetText(element, "end"));
        AddDetail(details, "location", GetText(element, "location"));
        AddDetail(details, "description", GetText(element, "description"));

        if (element.TryGetProperty("isOnlineMeeting", out var isOnline) && isOnline.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            details.Add(new("isOnlineMeeting", isOnline.ValueKind is JsonValueKind.True ? "true" : "false"));
        }

        if (element.TryGetProperty("project", out var project) && project.ValueKind is JsonValueKind.Object &&
            GetText(project, "id") is { Length: > 0 } projectId)
        {
            details.Add(new("projectId", projectId, GetText(project, "name")));
            AddDetail(details, "projectType", GetText(project, "type"));
        }

        AddDetail(details, "timesheetComment", GetText(element, "timesheetComment"));

        // get_meeting gives the time zone the meeting was set in when it is not the user's
        if (element.TryGetProperty("original", out var original) && original.ValueKind is JsonValueKind.Object)
        {
            AddDetail(details, AgentMeetingPreview.OriginalTimeZoneDetailName, GetText(original, "timeZone"));
        }

        // get_meeting gives the rule of a series: a change of the series shows its old rule struck out
        if (element.TryGetProperty("series", out var series) && series.ValueKind is JsonValueKind.Object &&
            GetText(series, "repeat") is { Length: > 0 } repeat)
        {
            AddDetail(details, SeriesRepeatName, repeat switch
            {
                "absoluteMonthly" or "relativeMonthly" => "monthly",
                _ => repeat
            });

            if (series.TryGetProperty("daysOfWeek", out var days) && days.ValueKind is JsonValueKind.Array)
            {
                AddDetail(details, "repeatDays", string.Join(", ", days.EnumerateArray().Select(static day => day.GetString()?.ToLowerInvariant())));
            }

            AddDetail(details, "repeatInterval", GetText(series, "interval"));
            AddDetail(details, "repeatWeekOfMonth", GetText(series, "weekOfMonth"));
            AddDetail(details, "repeatUntil", GetText(series, "endDate"));
            AddDetail(details, "repeatCount", GetText(series, "count"));
        }

        return [.. details];
    }

    internal const string SeriesRepeatName = "repeat";

    // Not an id of any object: the time zone of the user's Outlook
    internal const string UserTimeZoneKey = "\u0001timeZone";

    public string? FindUserTimeZone(long telegramUserId)
        =>
        FindDisplay(telegramUserId, UserTimeZoneKey);

    // list_meetings has no rule of a series: the rule get_meeting gave for the same meeting is kept
    private static AgentActionArgument[]? KeepSeries(AgentActionArgument[]? details, AgentActionArgument[]? oldDetails)
    {
        if (details is null || oldDetails is null ||
            Array.Exists(details, static detail => detail.Name is SeriesRepeatName or AgentMeetingPreview.OriginalTimeZoneDetailName) ||
            Array.Exists(oldDetails, static detail => detail.Name is SeriesRepeatName or AgentMeetingPreview.OriginalTimeZoneDetailName) is false)
        {
            return details;
        }

        return [.. details, .. oldDetails.Where(static detail => detail.Name is SeriesRepeatName or "repeatDays" or "repeatInterval" or "repeatWeekOfMonth" or "repeatUntil" or "repeatCount" or AgentMeetingPreview.OriginalTimeZoneDetailName)];
    }

    private static void AddDetail(List<AgentActionArgument> details, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) is false)
        {
            details.Add(new(name, value));
        }
    }

    // The project is shown as "<type> <name>", the same way as everywhere else
    private static string? GetSummaryText(JsonElement element, string field)
    {
        var text = GetText(element, field);
        if (field is not "projectName" || string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var projectType = GetText(element, "projectType");
        return string.IsNullOrWhiteSpace(projectType) || ValueTokenRegex().IsMatch(CreateValueToken(projectType)) is false
            ? text
            : $"{CreateValueToken(projectType)} {text}";
    }

    private static string? GetText(JsonElement element, string field)
    {
        if (element.TryGetProperty(field, out var value) is false)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetDecimal().ToString("0.##", CultureInfo.InvariantCulture),
            _ => null
        };
    }

    private sealed class UserEntities
    {
        private readonly Dictionary<string, AgentEntity> values = new(StringComparer.OrdinalIgnoreCase);

        private readonly Queue<string> order = new();

        internal void Set(string id, AgentEntity entity)
        {
            lock (values)
            {
                if (values.ContainsKey(id) is false)
                {
                    order.Enqueue(id);
                    if (order.Count > MaxEntitiesPerUser)
                    {
                        _ = values.Remove(order.Dequeue());
                    }
                }

                values[id] = entity;
            }
        }

        internal AgentEntity? Find(string id)
        {
            lock (values)
            {
                var key = Guid.TryParse(id, out var guid) ? guid.ToString("D") : id;
                return values.TryGetValue(key, out var entity) ? entity : null;
            }
        }
    }
}
