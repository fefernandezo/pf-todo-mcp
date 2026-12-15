using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using PfTodoMcp.Auth;

namespace PfTodoMcp.Tests;

public sealed class OAuthFlowTests : IDisposable
{
    private readonly TestApp _app = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Mcp_without_token_returns_401_with_resource_metadata()
    {
        using var http = _app.Browser();
        var response = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var header = response.Headers.WwwAuthenticate.ToString();
        Assert.Contains("resource_metadata=\"https://todo.test/.well-known/oauth-protected-resource/mcp\"", header);
    }

    [Fact]
    public async Task Resource_and_authorization_server_metadata_are_correct()
    {
        using var http = _app.Browser();
        var prm = await http.GetFromJsonAsync<JsonObject>("/.well-known/oauth-protected-resource/mcp", Ct);
        Assert.Equal("https://todo.test/mcp", prm!["resource"]!.GetValue<string>());
        Assert.Equal("https://todo.test", prm["authorization_servers"]![0]!.GetValue<string>());

        var asm = await http.GetFromJsonAsync<JsonObject>("/.well-known/oauth-authorization-server", Ct);
        Assert.Equal("https://todo.test", asm!["issuer"]!.GetValue<string>());
        Assert.Equal("https://todo.test/register", asm["registration_endpoint"]!.GetValue<string>());
        Assert.Contains("S256", asm["code_challenge_methods_supported"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Contains("offline_access", asm["scopes_supported"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Contains("none", asm["token_endpoint_auth_methods_supported"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public async Task Resource_metadata_is_served_even_when_host_is_not_public()
    {
        using var http = _app.CreateClient(); // http://localhost
        foreach (var path in new[] { "/.well-known/oauth-protected-resource/mcp", "/.well-known/oauth-protected-resource" })
        {
            var prm = await http.GetFromJsonAsync<JsonObject>(path, Ct);
            Assert.Equal("https://todo.test/mcp", prm!["resource"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task Registration_rejects_foreign_redirect_uri()
    {
        using var http = _app.Browser();
        var response = await http.PostAsJsonAsync("/register", new { redirect_uris = new[] { "https://evil.example/callback" } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_redirect_uri", (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Registration_accepts_Claude_Code_loopback_on_any_port()
    {
        using var http = _app.Browser();
        var clientId = await TestApp.RegisterAsync(http, "http://localhost:51234/callback");
        Assert.False(string.IsNullOrEmpty(clientId));
    }

    [Fact]
    public async Task Authorize_with_unknown_client_id_shows_error_and_does_not_redirect()
    {
        using var http = _app.Browser();
        var response = await http.GetAsync($"/authorize?client_id=inventado&redirect_uri={Uri.EscapeDataString(TestApp.ClaudeCallback)}&response_type=code", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Authorize_without_pkce_redirects_with_error()
    {
        using var http = _app.Browser();
        var clientId = await TestApp.RegisterAsync(http, TestApp.ClaudeCallback);
        var response = await http.GetAsync($"/authorize?client_id={clientId}&redirect_uri={Uri.EscapeDataString(TestApp.ClaudeCallback)}&response_type=code&state=x", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var query = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
        Assert.Equal("invalid_request", query["error"].ToString());
        Assert.Equal("x", query["state"].ToString());
    }

    [Fact]
    public async Task Full_flow_issues_tokens_that_work_for_MCP()
    {
        var tokens = await _app.ConnectAsync();
        Assert.NotNull(tokens.RefreshToken);
        Assert.InRange(tokens.ExpiresIn, 3500, 3600);

        await using var client = await _app.McpClientAsync(tokens.AccessToken);
        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        Assert.Equal(
            ["complete_task", "create_task", "list_task_lists", "list_tasks", "update_task"],
            tools.Select(t => t.Name).Order().ToArray());
    }

    [Fact]
    public async Task Wrong_code_verifier_is_rejected()
    {
        using var http = _app.Browser();
        var clientId = await TestApp.RegisterAsync(http, TestApp.ClaudeCallback);
        var code = await TestApp.AuthorizeAsync(http, clientId, TestApp.ClaudeCallback, Pkce.CreateVerifier());

        var response = await TestApp.RedeemAsync(http, clientId, code, TestApp.ClaudeCallback, Pkce.CreateVerifier());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_grant", (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Authorization_code_works_only_once()
    {
        using var http = _app.Browser();
        var clientId = await TestApp.RegisterAsync(http, TestApp.ClaudeCallback);
        var verifier = Pkce.CreateVerifier();
        var code = await TestApp.AuthorizeAsync(http, clientId, TestApp.ClaudeCallback, verifier);

        Assert.Equal(HttpStatusCode.OK, (await TestApp.RedeemAsync(http, clientId, code, TestApp.ClaudeCallback, verifier)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await TestApp.RedeemAsync(http, clientId, code, TestApp.ClaudeCallback, verifier)).StatusCode);
    }

    [Fact]
    public async Task Code_from_another_client_is_rejected()
    {
        using var http = _app.Browser();
        var clientA = await TestApp.RegisterAsync(http, TestApp.ClaudeCallback);
        var clientB = await TestApp.RegisterAsync(http, TestApp.ClaudeCallback);
        var verifier = Pkce.CreateVerifier();
        var code = await TestApp.AuthorizeAsync(http, clientA, TestApp.ClaudeCallback, verifier);

        var response = await TestApp.RedeemAsync(http, clientB, code, TestApp.ClaudeCallback, verifier);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Callback_without_browser_cookie_is_rejected()
    {
        string location;
        using (var http = _app.Browser())
        {
            var clientId = await TestApp.RegisterAsync(http, TestApp.ClaudeCallback);
            location = (await TestApp.StartLoginAsync(http, clientId, TestApp.ClaudeCallback, Pkce.CreateVerifier())).Query;
        }

        using var otherBrowser = _app.Browser();
        var state = QueryHelpers.ParseQuery(location)["state"].ToString();
        var response = await otherBrowser.GetAsync($"/oauth/callback?code=x&state={Uri.EscapeDataString(state)}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_rotates_token_and_rejects_previous_one()
    {
        var tokens = await _app.ConnectAsync();
        using var http = _app.Browser();

        var first = await TestApp.RefreshAsync(http, tokens.ClientId, tokens.RefreshToken!);
        first.EnsureSuccessStatusCode();
        var json = await first.Content.ReadFromJsonAsync<JsonObject>(Ct);
        Assert.NotEqual(tokens.RefreshToken, json!["refresh_token"]!.GetValue<string>());
        Assert.Equal(["entra-refresh-1"], _app.Entra.RefreshTokensUsed);

        var reuse = await TestApp.RefreshAsync(http, tokens.ClientId, tokens.RefreshToken!);
        Assert.Equal(HttpStatusCode.BadRequest, reuse.StatusCode);
        Assert.Equal("invalid_grant", (await reuse.Content.ReadFromJsonAsync<JsonObject>(Ct))!["error"]!.GetValue<string>());

        // The new access token carries the new Graph token.
        await using var client = await _app.McpClientAsync(json["access_token"]!.GetValue<string>());
        await client.CallToolAsync("list_task_lists", cancellationToken: Ct);
        Assert.Equal("Bearer graph-access-2", _app.Graph.Calls.Last().Authorization);
    }

    [Fact]
    public async Task Refresh_expired_in_Entra_returns_invalid_grant()
    {
        var tokens = await _app.ConnectAsync();
        _app.Entra.RefreshFailsWithInvalidGrant = true;
        using var http = _app.Browser();

        var response = await TestApp.RefreshAsync(http, tokens.ClientId, tokens.RefreshToken!);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_grant", (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Expired_or_tampered_access_token_returns_401()
    {
        var tokens = await _app.ConnectAsync();
        using var http = _app.Browser();

        var tampered = tokens.AccessToken[..^4] + (tokens.AccessToken.EndsWith("AAAA") ? "BBBB" : "AAAA");
        http.DefaultRequestHeaders.Authorization = new("Bearer", tampered);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "ping" }, Ct)).StatusCode);

        _app.Time.Now = _app.Time.Now.AddHours(2);
        http.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "ping" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Refresh_token_does_not_work_as_access_token()
    {
        var tokens = await _app.ConnectAsync();
        using var http = _app.Browser();
        http.DefaultRequestHeaders.Authorization = new("Bearer", tokens.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "ping" }, Ct)).StatusCode);
    }
}

public sealed class AllowedUsersTests : IDisposable
{
    private readonly TestApp _app = new() { AllowedUsers = ["pancho@pfdigital.cl"] };

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task User_not_in_list_gets_access_denied()
    {
        _app.Entra.Username = "other@pfdigital.cl";
        using var http = _app.Browser();
        var clientId = await TestApp.RegisterAsync(http, TestApp.ClaudeCallback);
        var location = await TestApp.StartLoginAsync(http, clientId, TestApp.ClaudeCallback, Pkce.CreateVerifier());
        var state = QueryHelpers.ParseQuery(location.Query)["state"].ToString();

        var callback = await http.GetAsync($"/oauth/callback?code=x&state={Uri.EscapeDataString(state)}", TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(callback.Headers.Location!.Query);
        Assert.Equal("access_denied", query["error"].ToString());
        Assert.False(query.ContainsKey("code"));
    }

    [Fact]
    public async Task User_in_list_signs_in()
    {
        var tokens = await _app.ConnectAsync();
        Assert.False(string.IsNullOrEmpty(tokens.AccessToken));
    }
}
