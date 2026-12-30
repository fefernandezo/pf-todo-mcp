using System.Globalization;
using System.Text.Json.Nodes;
using PfTodoMcp.Graph;
using PfTodoMcp.Options;

namespace PfTodoMcp.Tools;

/// <summary>Converts dates between what the user writes (local time) and Graph's dateTimeTimeZone format.</summary>
internal sealed class TodoDates
{
    private static readonly string[] ReminderFormats =
        ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"];

    public TodoDates(string timeZoneId)
    {
        Zone = TimeZoneHelper.TryFind(timeZoneId)
               ?? throw new ArgumentException($"Unknown time zone: {timeZoneId}", nameof(timeZoneId));
        GraphZoneName = TimeZoneHelper.ToWindowsId(timeZoneId);
    }

    public TimeZoneInfo Zone { get; }
    public string GraphZoneName { get; }

    public static DateOnly ParseDueDate(string value) =>
        DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : throw new FormatException($"Invalid due date '{value}'. Use the YYYY-MM-DD format.");

    public static DateTime ParseReminder(string value) =>
        DateTime.TryParseExact(value.Trim(), ReminderFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Unspecified)
            : throw new FormatException($"Invalid reminder '{value}'. Use the YYYY-MM-DDTHH:MM format (local time).");

    public JsonObject ToGraph(DateTime local) => new()
    {
        ["dateTime"] = local.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
        ["timeZone"] = GraphZoneName,
    };

    public JsonObject ToGraph(DateOnly date) => ToGraph(date.ToDateTime(TimeOnly.MinValue));

    /// <summary>Converts a Graph dateTimeTimeZone (usually UTC) to the configured local time.</summary>
    public DateTime? ToLocal(GraphDateTimeTimeZone? value)
    {
        if (value is null || !DateTime.TryParse(value.DateTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return null;

        var source = string.IsNullOrEmpty(value.TimeZone) ? TimeZoneInfo.Utc : TimeZoneHelper.TryFind(value.TimeZone) ?? TimeZoneInfo.Utc;
        return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified), source, Zone);
    }

    /// <summary>
    /// Reads a Graph date that To Do treats as a calendar date (dueDateTime, completedDateTime).
    /// </summary>
    /// <remarks>
    /// To Do keeps only the date for these fields. A due date written through Graph, and every
    /// completion date, comes back as that date at 00:00 UTC, so converting it to a zone west of UTC
    /// (Santiago is UTC-3/-4) would land on the previous day. A value at exactly 00:00 UTC is therefore
    /// read as the date itself. Any other value (a due date set in the To Do app is local midnight
    /// converted to UTC) is converted to the configured zone.
    /// </remarks>
    public DateOnly? ToLocalDate(GraphDateTimeTimeZone? value)
    {
        if (value is null || !DateTime.TryParse(value.DateTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return null;

        var source = string.IsNullOrEmpty(value.TimeZone) ? TimeZoneInfo.Utc : TimeZoneHelper.TryFind(value.TimeZone) ?? TimeZoneInfo.Utc;
        var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified), source);
        return utc.TimeOfDay == TimeSpan.Zero
            ? DateOnly.FromDateTime(utc)
            : DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Zone));
    }
}
