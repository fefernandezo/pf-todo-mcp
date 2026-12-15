using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PfTodoMcp.Graph;

namespace PfTodoMcp.Tools;

/// <summary>Herramientas MCP sobre Microsoft To Do.</summary>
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

    [McpServerTool(Name = "list_task_lists", Title = "Listar listas de To Do", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lista las listas de tareas de Microsoft To Do del usuario. La lista marcada isDefault es 'Tareas'.")]
    public Task<List<TaskListDto>> ListTaskLists(CancellationToken ct) => Run(async () =>
        (await graph.GetListsAsync(ct))
            .Select(l => new TaskListDto(l.Id, l.DisplayName, l.WellknownListName == "defaultList", l.IsShared))
            .ToList());

    [McpServerTool(Name = "list_tasks", Title = "Listar tareas", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lista las tareas de una lista de To Do. Por defecto solo las pendientes de la lista 'Tareas'.")]
    public Task<List<TaskDto>> ListTasks(
        [Description("Id o nombre de la lista. Si se omite, se usa la lista por defecto.")] string? list = null,
        [Description("Incluir también las tareas completadas.")] bool includeCompleted = false,
        [Description("Máximo de tareas a devolver (1 a 200).")] int max = 50,
        CancellationToken ct = default) => Run(async () =>
    {
        var target = await graph.ResolveListAsync(list, ct);
        var tasks = await graph.GetTasksAsync(target.Id, includeCompleted, Math.Clamp(max, 1, 200), ct);
        return tasks.Select(t => ToDto(t, target)).ToList();
    });

    [McpServerTool(Name = "create_task", Title = "Crear tarea", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Crea una tarea en Microsoft To Do. Las fechas se interpretan en la zona horaria del servidor.")]
    public Task<TaskDto> CreateTask(
        [Description("Título de la tarea.")] string title,
        [Description("Id o nombre de la lista. Si se omite, se usa la lista por defecto.")] string? list = null,
        [Description("Notas o detalle de la tarea (texto plano).")] string? notes = null,
        [Description("Fecha de vencimiento, formato AAAA-MM-DD.")] string? dueDate = null,
        [Description("Recordatorio en hora local, formato AAAA-MM-DDTHH:MM.")] string? reminder = null,
        [Description("Importancia: low, normal o high.")] string? importance = null,
        CancellationToken ct = default) => Run(async () =>
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new McpException("El título no puede estar vacío.");

        var target = await graph.ResolveListAsync(list, ct);
        var body = new JsonObject { ["title"] = title.Trim() };
        ApplyFields(body, notes, dueDate, reminder, importance, clearDueDate: false, clearReminder: false);

        var created = await graph.CreateTaskAsync(target.Id, body, ct);
        return ToDto(created, target);
    });

    [McpServerTool(Name = "update_task", Title = "Editar tarea", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Cambia el título, notas, vencimiento, recordatorio o importancia de una tarea. Solo cambia los campos indicados.")]
    public Task<TaskDto> UpdateTask(
        [Description("Id de la tarea (de list_tasks).")] string taskId,
        [Description("Id o nombre de la lista donde está la tarea. Si se omite, se usa la lista por defecto.")] string? list = null,
        [Description("Nuevo título.")] string? title = null,
        [Description("Nuevas notas (reemplazan las anteriores).")] string? notes = null,
        [Description("Nueva fecha de vencimiento, formato AAAA-MM-DD.")] string? dueDate = null,
        [Description("Nuevo recordatorio en hora local, formato AAAA-MM-DDTHH:MM.")] string? reminder = null,
        [Description("Importancia: low, normal o high.")] string? importance = null,
        [Description("Quitar la fecha de vencimiento.")] bool clearDueDate = false,
        [Description("Quitar el recordatorio.")] bool clearReminder = false,
        CancellationToken ct = default) => Run(async () =>
    {
        var target = await graph.ResolveListAsync(list, ct);
        var patch = new JsonObject();
        if (!string.IsNullOrWhiteSpace(title))
            patch["title"] = title.Trim();
        ApplyFields(patch, notes, dueDate, reminder, importance, clearDueDate, clearReminder);

        if (patch.Count == 0)
            throw new McpException("No se indicó ningún cambio.");

        var updated = await graph.UpdateTaskAsync(target.Id, taskId, patch, ct);
        return ToDto(updated, target);
    });

    [McpServerTool(Name = "complete_task", Title = "Completar tarea", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Marca una tarea como completada, o la vuelve a dejar pendiente con reopen=true.")]
    public Task<TaskDto> CompleteTask(
        [Description("Id de la tarea (de list_tasks).")] string taskId,
        [Description("Id o nombre de la lista donde está la tarea. Si se omite, se usa la lista por defecto.")] string? list = null,
        [Description("true para volver a dejarla pendiente.")] bool reopen = false,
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
                _ => throw new McpException("La importancia debe ser low, normal o high."),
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
        dates.ToLocal(t.DueDateTime)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        t.IsReminderOn ? dates.ToLocal(t.ReminderDateTime)?.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : null,
        t.CreatedDateTime is { } c ? TimeZoneInfo.ConvertTime(c, dates.Zone).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : null,
        dates.ToLocal(t.CompletedDateTime)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>Traduce errores de Graph a mensajes que Claude pueda mostrar.</summary>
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
                HttpStatusCode.NotFound => e.GraphMessage ?? "No se encontró la tarea o la lista.",
                HttpStatusCode.Unauthorized => "La sesión con Microsoft venció. Vuelve a conectar el conector.",
                HttpStatusCode.Forbidden => "Microsoft no dio permiso para esta operación (revisa el permiso Tasks.ReadWrite).",
                HttpStatusCode.TooManyRequests => "Microsoft Graph está limitando las peticiones. Intenta en un momento.",
                _ => $"Microsoft Graph respondió {(int)e.Status}: {e.GraphMessage ?? e.Code}",
            });
        }
    }
}
