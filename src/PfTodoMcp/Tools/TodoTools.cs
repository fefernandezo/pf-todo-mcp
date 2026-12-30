using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PfTodoMcp.Graph;

namespace PfTodoMcp.Tools;

/// <summary>MCP tools for Microsoft To Do.</summary>
[McpServerToolType]
internal sealed class TodoTools(GraphTodoClient graph, TodoDates dates)
{
    public sealed record TaskListDto(string Id, string Name, bool IsDefault, bool IsShared);

    public sealed record TaskDto(
        string Id,
        string ListId,
        string ListName,
        string Title,
        string Status,
        string Importance,
        string? Notes,
        string? DueDate,
        string? Reminder,
        string? CreatedAt,
        string? CompletedAt);

    [McpServerTool(Name = "list_task_lists", Title = "List To Do lists", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the user's Microsoft To Do task lists. The list marked isDefault is the default 'Tasks' list.")]
    public Task<List<TaskListDto>> ListTaskLists(CancellationToken ct) => Run(async () =>
        (await graph.GetListsAsync(ct))
            .Select(l => new TaskListDto(l.Id, l.DisplayName, l.WellknownListName == "defaultList", l.IsShared))
            .ToList());

    [McpServerTool(Name = "list_tasks", Title = "List tasks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the tasks in a To Do list. By default, only the open tasks of the default 'Tasks' list.")]
    public Task<List<TaskDto>> ListTasks(
        [Description("List id or name. If omitted, the default list is used.")] string? list = null,
        [Description("Also include completed tasks.")] bool includeCompleted = false,
        [Description("Maximum number of tasks to return (1 to 200).")] int max = 50,
        CancellationToken ct = default) => Run(async () =>
    {
        var target = await graph.ResolveListAsync(list, ct);
        var tasks = await graph.GetTasksAsync(target.Id, includeCompleted, Math.Clamp(max, 1, 200), ct);
        return tasks.Select(t => ToDto(t, target)).ToList();
    });

    [McpServerTool(Name = "create_task", Title = "Create task", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Creates a task in Microsoft To Do. Dates are interpreted in the server's time zone.")]
    public Task<TaskDto> CreateTask(
        [Description("Task title.")] string title,
        [Description("List id or name. If omitted, the default list is used.")] string? list = null,
        [Description("Task notes or details (plain text).")] string? notes = null,
        [Description("Due date, YYYY-MM-DD format.")] string? dueDate = null,
        [Description("Reminder in local time, YYYY-MM-DDTHH:MM format.")] string? reminder = null,
        [Description("Importance: low, normal or high.")] string? importance = null,
        CancellationToken ct = default) => Run(async () =>
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new McpException("The title cannot be empty.");

        var target = await graph.ResolveListAsync(list, ct);
        var body = new JsonObject { ["title"] = title.Trim() };
        ApplyFields(body, notes, dueDate, reminder, importance, clearDueDate: false, clearReminder: false);

        var created = await graph.CreateTaskAsync(target.Id, body, ct);
        return ToDto(created, target);
    });

    [McpServerTool(Name = "update_task", Title = "Edit task", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes a task's title, notes, due date, reminder or importance. Only the given fields change.")]
    public Task<TaskDto> UpdateTask(
        [Description("Task id (from list_tasks).")] string taskId,
        [Description("Id or name of the list that holds the task. If omitted, the default list is used.")] string? list = null,
        [Description("New title.")] string? title = null,
        [Description("New notes (replace the previous ones).")] string? notes = null,
        [Description("New due date, YYYY-MM-DD format.")] string? dueDate = null,
        [Description("New reminder in local time, YYYY-MM-DDTHH:MM format.")] string? reminder = null,
        [Description("Importance: low, normal or high.")] string? importance = null,
        [Description("Remove the due date.")] bool clearDueDate = false,
        [Description("Remove the reminder.")] bool clearReminder = false,
        CancellationToken ct = default) => Run(async () =>
    {
        var target = await graph.ResolveListAsync(list, ct);
        var patch = new JsonObject();
        if (!string.IsNullOrWhiteSpace(title))
            patch["title"] = title.Trim();
        ApplyFields(patch, notes, dueDate, reminder, importance, clearDueDate, clearReminder);

        if (patch.Count == 0)
            throw new McpException("No change was given.");

        var updated = await graph.UpdateTaskAsync(target.Id, taskId, patch, ct);
        return ToDto(updated, target);
    });

    [McpServerTool(Name = "complete_task", Title = "Complete task", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Marks a task as completed, or reopens it with reopen=true.")]
    public Task<TaskDto> CompleteTask(
        [Description("Task id (from list_tasks).")] string taskId,
        [Description("Id or name of the list that holds the task. If omitted, the default list is used.")] string? list = null,
        [Description("true to reopen the task.")] bool reopen = false,
        CancellationToken ct = default) => Run(async () =>
    {
        var target = await graph.ResolveListAsync(list, ct);
        var patch = new JsonObject { ["status"] = reopen ? "notStarted" : "completed" };
        var updated = await graph.UpdateTaskAsync(target.Id, taskId, patch, ct);
        return ToDto(updated, target);
    });

    private void ApplyFields(JsonObject body, string? notes, string? dueDate, string? reminder, string? importance,
        bool clearDueDate, bool clearReminder)
    {
        try
        {
            if (notes is not null)
                body["body"] = new JsonObject { ["content"] = notes, ["contentType"] = "text" };

            if (clearDueDate)
                body["dueDateTime"] = null;
            else if (!string.IsNullOrWhiteSpace(dueDate))
                body["dueDateTime"] = dates.ToGraph(TodoDates.ParseDueDate(dueDate));

            if (clearReminder)
            {
                body["isReminderOn"] = false;
                body["reminderDateTime"] = null;
            }
            else if (!string.IsNullOrWhiteSpace(reminder))
            {
                body["isReminderOn"] = true;
                body["reminderDateTime"] = dates.ToGraph(TodoDates.ParseReminder(reminder));
            }
        }
        catch (FormatException e)
        {
            throw new McpException(e.Message);
        }

        if (!string.IsNullOrWhiteSpace(importance))
        {
            var normalized = importance.Trim().ToLowerInvariant() switch
            {
                "low" or "baja" => "low",
                "normal" or "media" => "normal",
                "high" or "alta" => "high",
                _ => throw new McpException("Importance must be low, normal or high."),
            };
            body["importance"] = normalized;
        }
    }

    private TaskDto ToDto(GraphTask t, GraphTaskList list) => new(
        t.Id,
        list.Id,
        list.DisplayName,
        t.Title,
        t.Status,
        t.Importance,
        string.IsNullOrWhiteSpace(t.Body?.Content) ? null : t.Body.Content.Trim(),
        dates.ToLocalDate(t.DueDateTime)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        t.IsReminderOn ? dates.ToLocal(t.ReminderDateTime)?.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : null,
        t.CreatedDateTime is { } c ? TimeZoneInfo.ConvertTime(c, dates.Zone).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : null,
        dates.ToLocalDate(t.CompletedDateTime)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>Turns Graph errors into messages Claude can show.</summary>
    private static async Task<T> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (GraphRequestException e)
        {
            throw new McpException(e.Status switch
            {
                HttpStatusCode.NotFound => e.GraphMessage ?? "The task or list was not found.",
                HttpStatusCode.Unauthorized => "The Microsoft session expired. Reconnect the connector.",
                HttpStatusCode.Forbidden => "Microsoft denied this operation (check the Tasks.ReadWrite permission).",
                HttpStatusCode.TooManyRequests => "Microsoft Graph is throttling requests. Try again in a moment.",
                _ => $"Microsoft Graph responded {(int)e.Status}: {e.GraphMessage ?? e.Code}",
            });
        }
    }
}
