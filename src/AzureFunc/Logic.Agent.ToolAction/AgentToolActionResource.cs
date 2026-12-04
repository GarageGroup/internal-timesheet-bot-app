namespace GarageGroup.Internal.Timesheet;

internal static class AgentToolActionResource
{
    public const string BaseName = "AgentToolAction";

    // Prefixes of optional resources: '<prefix><function>', '<prefix><function>_<argument>', '<prefix><argument>', '<prefix><value>'
    public const string TitlePrefix = "Title_";

    public const string ArgumentPrefix = "Arg_";

    public const string ValuePrefix = "Value_";

    // '<prefix><argument>' names another argument whose value is used as the label of this one
    public const string LabelFromPrefix = "LabelFrom_";

    // '<prefix><repeat>' describes a meeting series repeated every N periods, {0} is N
    public const string RepeatIntervalPrefix = "RepeatEvery_";

    public const string WeekOfMonthPrefix = "WeekOfMonth_";

    // The name of a time zone by its IANA id: "TimeZone_Europe/Moscow" is "Москва"
    public const string TimeZonePrefix = "TimeZone_";

    // The grammatical gender of a day of the week: the week of the month agrees with it in Russian
    public const string GenderPrefix = "Gender_";

    // '<prefix><function>_<argument>' hides an argument that repeats another one, such as the name of a project next to its identifier
    public const string HiddenPrefix = "Hidden_";

    public const string DefaultTitle = "DefaultTitle";

    public const string PreviewHint = "PreviewHint";

    public const string PreviewHintMany = "PreviewHintMany";

    // The heading of several actions prepared at once: {0} is their number
    public const string PreviewTitleMany = "PreviewTitleMany";

    public const string ConfirmButton = "ConfirmButton";

    public const string CancelButton = "CancelButton";

    public const string Cancelled = "Cancelled";

    public const string NotFound = "NotFound";

    public const string Succeeded = "Succeeded";

    public const string Failed = "Failed";

    public const string PartiallySucceeded = "PartiallySucceeded";

    public const string SignInRequired = "SignInRequired";

    public const string UnexpectedError = "UnexpectedError";

    public const string TimesheetTotal = "TimesheetTotal";

    public const string TimesheetPeriodTotal = "TimesheetPeriodTotal";

    public const string HoursUnit = "HoursUnit";

    // The number of meetings of a day: {0} is the number, the three forms follow the plural rules of the language
    public const string MeetingCountOne = "MeetingCountOne";

    public const string MeetingCountFew = "MeetingCountFew";

    public const string MeetingCountMany = "MeetingCountMany";

    public const string MeetingCancelled = "MeetingCancelled";

    // The people of a meeting that are not named in the list: {0} is their number
    public const string MeetingMorePeople = "MeetingMorePeople";
}
