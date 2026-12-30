using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace PfTodoMcp.Tests;

public sealed class TodoToolsTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private McpClient _client = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var tokens = await _app.ConnectAsync();
        _client = await _app.McpClientAsync(tokens.AccessToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _app.DisposeAsync();
    }

    private async Task<JsonNode> CallAsync(string tool, Dictionary<string, object?>? args = null)
    {
        var result = await _client.CallToolAsync(tool, args, cancellationToken: Ct);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.False(result.IsError == true, text);
        return JsonNode.Parse(text)!;
    }

    [Fact]
    public async Task Lists_task_lists_and_marks_the_default()
    {
        var lists = (await CallAsync("list_task_lists")).AsArray();
        Assert.Equal(2, lists.Count);
        Assert.True(lists[0]!["isDefault"]!.GetValue<bool>());
        Assert.Equal("Shopping", lists[1]!["name"]!.GetValue<string>());
        Assert.Equal("Bearer graph-access-1", _app.Graph.Calls.Last().Authorization);
    }

    [Fact]
    public async Task Lists_open_tasks_of_default_list_in_Chile_time()
    {
        var tasks = (await CallAsync("list_tasks")).AsArray();

        var call = _app.Graph.Calls.Last();
        Assert.StartsWith("/v1.0/me/todo/lists/L1/tasks", call.PathAndQuery);
        Assert.Contains("status%20ne%20%27completed%27", call.PathAndQuery);

        var task = Assert.Single(tasks)!;
        Assert.Equal("T1", task["id"]!.GetValue<string>());
        Assert.Equal("Tasks", task["listName"]!.GetValue<string>());
        Assert.Equal("Temuco client", task["notes"]!.GetValue<string>());
        // 2026-12-20T03:00 UTC is midnight on the 20th in Santiago (UTC-3 in summer).
        Assert.Equal("2026-12-20", task["dueDate"]!.GetValue<string>());
    }

    [Fact]
    public async Task Resolves_list_by_name_case_insensitively_and_includes_completed()
    {
        await CallAsync("list_tasks", new() { ["list"] = "shopping", ["includeCompleted"] = true });
        var call = _app.Graph.Calls.Last();
        Assert.StartsWith("/v1.0/me/todo/lists/L2/tasks", call.PathAndQuery);
        Assert.DoesNotContain("filter", call.PathAndQuery);
    }

    [Fact]
    public async Task Creates_task_with_due_date_reminder_and_importance()
    {
        var task = await CallAsync("create_task", new()
        {
            ["title"] = "  Call manufacturer  ",
            ["notes"] = "Review quote",
            ["dueDate"] = "2026-12-20",
            ["reminder"] = "2026-12-19T09:30",
            ["importance"] = "alta", // Spanish alias for "high"
        });

        var call = _app.Graph.Calls.Last();
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/v1.0/me/todo/lists/L1/tasks", call.PathAndQuery);
        var body = call.Body!;
        Assert.Equal("Call manufacturer", body["title"]!.GetValue<string>());
        Assert.Equal("high", body["importance"]!.GetValue<string>());
        Assert.Equal("2026-12-20T00:00:00", body["dueDateTime"]!["dateTime"]!.GetValue<string>());
        Assert.Equal("Pacific SA Standard Time", body["dueDateTime"]!["timeZone"]!.GetValue<string>());
        Assert.Equal("2026-12-19T09:30:00", body["reminderDateTime"]!["dateTime"]!.GetValue<string>());
        Assert.True(body["isReminderOn"]!.GetValue<bool>());
        Assert.Equal("text", body["body"]!["contentType"]!.GetValue<string>());

        Assert.Equal("NEW", task["id"]!.GetValue<string>());
        Assert.Equal("2026-12-20", task["dueDate"]!.GetValue<string>());
        Assert.Equal("2026-12-19T09:30", task["reminder"]!.GetValue<string>());
    }

    [Fact]
    public async Task Malformed_date_returns_readable_error_without_calling_Graph()
    {
        var before = _app.Graph.Calls.Count;
        var result = await _client.CallToolAsync("create_task",
            new Dictionary<string, object?> { ["title"] = "x", ["dueDate"] = "20/12/2026" }, cancellationToken: Ct);

        Assert.True(result.IsError);
        Assert.Contains("YYYY-MM-DD", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.DoesNotContain(_app.Graph.Calls.Skip(before), c => c.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task Completes_and_reopens_tasks()
    {
        var done = await CallAsync("complete_task", new() { ["taskId"] = "T1" });
        Assert.Equal("completed", _app.Graph.Calls.Last().Body!["status"]!.GetValue<string>());
        Assert.Equal(HttpMethod.Patch, _app.Graph.Calls.Last().Method);
        Assert.Equal("completed", done["status"]!.GetValue<string>());
        // To Do reports the completion as 2026-12-21 at 00:00 UTC, which is a date, not a moment.
        Assert.Equal("2026-12-21", done["completedAt"]!.GetValue<string>());

        await CallAsync("complete_task", new() { ["taskId"] = "T1", ["reopen"] = true });
        Assert.Equal("notStarted", _app.Graph.Calls.Last().Body!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Update_sends_only_given_fields_and_can_clear_due_date()
    {
        await CallAsync("update_task", new() { ["taskId"] = "T1", ["title"] = "New title", ["clearDueDate"] = true });
        var body = _app.Graph.Calls.Last().Body!.AsObject();
        Assert.Equal(["dueDateTime", "title"], body.Select(kv => kv.Key).Order().ToArray());
        Assert.Null(body["dueDateTime"]);
    }

    [Fact]
    public async Task Missing_task_or_list_returns_error()
    {
        var missingTask = await _client.CallToolAsync("complete_task", new Dictionary<string, object?> { ["taskId"] = "NOPE" }, cancellationToken: Ct);
        Assert.True(missingTask.IsError);

        var missingList = await _client.CallToolAsync("list_tasks", new Dictionary<string, object?> { ["list"] = "Travel" }, cancellationToken: Ct);
        Assert.True(missingList.IsError);
        Assert.Contains("Shopping", Assert.IsType<TextContentBlock>(Assert.Single(missingList.Content)).Text);
    }
}
