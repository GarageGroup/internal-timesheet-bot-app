using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Extensions.Localization;

namespace GarageGroup.Internal.Timesheet;

using static AgentToolActionResource;

// A meeting in another time zone than the user's is shown by its own time, its time zone and the time of the user:
// "Время 12:30–13:00", "Пояс встречи Москва, UTC+3", "По моему времени 11:30–12:00". The same rows in every card
partial class AgentMeetingPreview
{
    internal const string UserTimeZoneDetailName = "userTimeZone";

    internal const string OriginalTimeZoneDetailName = "originalTimeZone";

    private const string MeetingTimeZoneName = "meetingTimeZone";

    private const string MyTimeName = "myTime";

    private sealed record class MeetingZones(TimeZoneInfo Meeting, TimeZoneInfo? User, TimeSpan? UserOffset)
    {
        internal TimeSpan? UserOffsetAt(DateTime utc)
            =>
            User?.GetUtcOffset(utc) ?? UserOffset;

        // The time zone of the meeting is the user's one: the card has no rows of time zones
        internal bool IsUserZone(DateTime utc)
            =>
            User is not null ? Meeting.HasSameRules(User) : UserOffset == Meeting.GetUtcOffset(utc);

        // A time the user passed without a named time zone is the time of the user
        internal DateTime? UserTimeToUtc(DateTime local)
            =>
            User is not null ? ToUtc(local, User) : UserOffset is TimeSpan offset ? DateTime.SpecifyKind(local - offset, DateTimeKind.Utc) : null;
    }

    // The time zone of the meeting is the one the user named or the one the meeting was set in.
    // The time zone of the user is the one the calendar gave or the offset of the old time of the meeting
    private static MeetingZones? FindZones(string? meetingZone, AgentActionArgument[] arguments, string? oldStart)
    {
        if (string.IsNullOrWhiteSpace(meetingZone) || TimeZoneInfo.TryFindSystemTimeZoneById(meetingZone.Trim(), out var zone) is false)
        {
            return null;
        }

        var timeZone = Array.Find(arguments, static argument => argument.Name is TimeZoneName);
        var userZoneId = Array.Find(timeZone?.Details ?? [], static detail => detail.Name is UserTimeZoneDetailName)?.Value;
        var userZone = string.IsNullOrWhiteSpace(userZoneId) || TimeZoneInfo.TryFindSystemTimeZoneById(userZoneId.Trim(), out var found) is false ? null : found;

        return new(zone, userZone, FindOffset(oldStart));
    }

    // The date, the time in the time zone of the meeting, that time zone and the time of the user
    private static IEnumerable<AgentActionArgument> BuildZoneRows(
        DateTime startUtc, DateTime? endUtc, MeetingZones zones, string? dateName, IStringLocalizer localizer)
    {
        var start = TimeZoneInfo.ConvertTimeFromUtc(startUtc, zones.Meeting);
        DateTime? end = endUtc is null ? null : TimeZoneInfo.ConvertTimeFromUtc(endUtc.Value, zones.Meeting);

        if (dateName is not null)
        {
            yield return new(dateName, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        yield return new(TimeName, FormatTimeOrStart(start, end));
        yield return new(MeetingTimeZoneName, FormatZoneName(zones.Meeting, startUtc, localizer));

        if (zones.UserOffsetAt(startUtc) is TimeSpan offset)
        {
            yield return new(MyTimeName, FormatTimeOrStart(startUtc + offset, endUtc + offset));
        }
    }

    private static string FormatTimeOrStart(DateTime start, DateTime? end)
        =>
        end is null ? start.ToString("HH:mm", CultureInfo.InvariantCulture) : FormatTime(start, end.Value);

    // "Москва, UTC+3": the name of the time zone and its offset on the date of the meeting
    private static string FormatZoneName(TimeZoneInfo zone, DateTime utc, IStringLocalizer localizer)
    {
        var ianaId = zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        var name = Find(localizer, TimeZonePrefix + ianaId) ?? ianaId[(ianaId.LastIndexOf('/') + 1)..].Replace('_', ' ');

        return name + "," + FormatOffset(zone.GetUtcOffset(utc));
    }

    // " UTC+3", " UTC+5:30", " UTC"
    private static string FormatOffset(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
        {
            return " UTC";
        }

        var sign = offset < TimeSpan.Zero ? "−" : "+";
        offset = offset.Duration();

        return $" UTC{sign}{offset.Hours.ToString(CultureInfo.InvariantCulture)}" +
            (offset.Minutes is 0 ? string.Empty : ":" + offset.Minutes.ToString("00", CultureInfo.InvariantCulture));
    }

    // A time the clocks skip in that time zone is moved by the calendar: it is taken as it would be an hour later
    private static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        var value = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return zone.IsInvalidTime(value) ? TimeZoneInfo.ConvertTimeToUtc(value.AddHours(1), zone) : TimeZoneInfo.ConvertTimeToUtc(value, zone);
    }

    // The instant of a time the calendar gave with an offset
    private static DateTime? ParseUtc(string? value)
        =>
        string.IsNullOrWhiteSpace(value) || OffsetRegex().IsMatch(value.Trim()) is false ||
        DateTimeOffset.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) is false
            ? null
            : parsed.UtcDateTime;
}
