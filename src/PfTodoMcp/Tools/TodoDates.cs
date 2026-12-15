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
               ?? throw new ArgumentException($"Zona horaria desconocida: {timeZoneId}", nameof(timeZoneId));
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
}
