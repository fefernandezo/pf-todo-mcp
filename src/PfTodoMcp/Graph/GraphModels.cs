using System.Text.Json.Serialization;

namespace PfTodoMcp.Graph;

// Subconjunto de los recursos de Microsoft To Do en Graph v1.0.

internal sealed class GraphCollection<T>
{
    [JsonPropertyName("value")] public List<T> Value { get; set; } = [];
    [JsonPropertyName("@odata.nextLink")] public string? NextLink { get; set; }
}

internal sealed class GraphTaskList
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("displayName")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("isOwner")] public bool IsOwner { get; set; }
    [JsonPropertyName("isShared")] public bool IsShared { get; set; }
    [JsonPropertyName("wellknownListName")] public string? WellknownListName { get; set; }
}

internal sealed class GraphTask
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("importance")] public string Importance { get; set; } = "";
    [JsonPropertyName("isReminderOn")] public bool IsReminderOn { get; set; }
    [JsonPropertyName("body")] public GraphItemBody? Body { get; set; }
    [JsonPropertyName("dueDateTime")] public GraphDateTimeTimeZone? DueDateTime { get; set; }
    [JsonPropertyName("reminderDateTime")] public GraphDateTimeTimeZone? ReminderDateTime { get; set; }
    [JsonPropertyName("completedDateTime")] public GraphDateTimeTimeZone? CompletedDateTime { get; set; }
    [JsonPropertyName("createdDateTime")] public DateTimeOffset? CreatedDateTime { get; set; }
    [JsonPropertyName("lastModifiedDateTime")] public DateTimeOffset? LastModifiedDateTime { get; set; }
}

internal sealed class GraphItemBody
{
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("contentType")] public string? ContentType { get; set; }
}

internal sealed class GraphDateTimeTimeZone
{
    [JsonPropertyName("dateTime")] public string DateTime { get; set; } = "";
    [JsonPropertyName("timeZone")] public string TimeZone { get; set; } = "";
}

internal sealed class GraphErrorEnvelope
{
    [JsonPropertyName("error")] public GraphError? Error { get; set; }
}

internal sealed class GraphError
{
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}
