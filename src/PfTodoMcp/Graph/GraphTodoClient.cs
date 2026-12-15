using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PfTodoMcp.Graph;

internal sealed class GraphRequestException(HttpStatusCode status, string? code, string? message)
    : Exception($"Graph {(int)status} {code}: {message}")
{
    public HttpStatusCode Status { get; } = status;
    public string? Code { get; } = code;
    public string? GraphMessage { get; } = message;
}

/// <summary>Entrega el access token de Graph del usuario de la petición actual.</summary>
internal interface IGraphTokenSource
{
    string GetToken();
}

/// <summary>Cliente mínimo de Microsoft To Do sobre Graph v1.0 (/me/todo).</summary>
internal sealed class GraphTodoClient(HttpClient http, IGraphTokenSource tokens)
{
    public const string BaseUrl = "https://graph.microsoft.com/v1.0/";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<List<GraphTaskList>> GetListsAsync(CancellationToken ct) =>
        await GetAllAsync<GraphTaskList>("me/todo/lists?$top=100", max: 500, ct);

    /// <summary>Acepta un id de lista, un nombre de lista (sin distinguir mayúsculas) o null para la lista por defecto ("Tareas").</summary>
    public async Task<GraphTaskList> ResolveListAsync(string? listIdOrName, CancellationToken ct)
    {
        var lists = await GetListsAsync(ct);
        GraphTaskList? match = string.IsNullOrWhiteSpace(listIdOrName)
            ? lists.FirstOrDefault(l => l.WellknownListName == "defaultList")
            : lists.FirstOrDefault(l => l.Id == listIdOrName)
              ?? lists.FirstOrDefault(l => string.Equals(l.DisplayName, listIdOrName.Trim(), StringComparison.OrdinalIgnoreCase));

        return match ?? throw new GraphRequestException(HttpStatusCode.NotFound, "listNotFound",
            string.IsNullOrWhiteSpace(listIdOrName)
                ? "No se encontró la lista por defecto de To Do."
                : $"No existe una lista llamada '{listIdOrName}'. Listas disponibles: {string.Join(", ", lists.Select(l => l.DisplayName))}");
    }

    public Task<List<GraphTask>> GetTasksAsync(string listId, bool includeCompleted, int max, CancellationToken ct)
    {
        var top = Math.Clamp(max, 1, 100);
        var url = $"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks?$top={top}";
        if (!includeCompleted)
            url += "&$filter=" + Uri.EscapeDataString("status ne 'completed'");
        return GetAllAsync<GraphTask>(url, max, ct);
    }

    public Task<GraphTask> GetTaskAsync(string listId, string taskId, CancellationToken ct) =>
        SendAsync<GraphTask>(HttpMethod.Get, TaskUrl(listId, taskId), null, ct);

    public Task<GraphTask> CreateTaskAsync(string listId, JsonObject task, CancellationToken ct) =>
        SendAsync<GraphTask>(HttpMethod.Post, $"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks", task, ct);

    public Task<GraphTask> UpdateTaskAsync(string listId, string taskId, JsonObject patch, CancellationToken ct) =>
        SendAsync<GraphTask>(HttpMethod.Patch, TaskUrl(listId, taskId), patch, ct);

    private static string TaskUrl(string listId, string taskId) =>
        $"me/todo/lists/{Uri.EscapeDataString(listId)}/tasks/{Uri.EscapeDataString(taskId)}";

    private async Task<List<T>> GetAllAsync<T>(string url, int max, CancellationToken ct)
    {
        var results = new List<T>();
        string? next = url;
        while (next is not null && results.Count < max)
        {
            var page = await SendAsync<GraphCollection<T>>(HttpMethod.Get, next, null, ct);
            results.AddRange(page.Value);
            next = page.NextLink;
        }
        return results.Count > max ? results[..max] : results;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, JsonObject? body, CancellationToken ct)
    {
        // nextLink de Graph viene absoluto; se acepta solo si apunta a Graph.
        var uri = new Uri(url, UriKind.RelativeOrAbsolute);
        if (uri.IsAbsoluteUri && !url.StartsWith(BaseUrl, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Se recibió un enlace de paginación fuera de Microsoft Graph.");
        if (!uri.IsAbsoluteUri)
            uri = new Uri(new Uri(BaseUrl), url);

        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetToken());
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            GraphError? error = null;
            try { error = (await response.Content.ReadFromJsonAsync<GraphErrorEnvelope>(Json, ct))?.Error; }
            catch (JsonException) { }
            throw new GraphRequestException(response.StatusCode, error?.Code, error?.Message);
        }

        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
               ?? throw new GraphRequestException(response.StatusCode, "emptyResponse", "Graph devolvió una respuesta vacía.");
    }
}
