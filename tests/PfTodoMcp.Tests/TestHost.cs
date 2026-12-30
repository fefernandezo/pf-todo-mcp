using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using PfTodoMcp.Auth;
using PfTodoMcp.Graph;

namespace PfTodoMcp.Tests;

internal sealed class TestTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FakeEntraClient : IEntraClient
{
    private int _counter;
    public TestTime Time { get; init; } = new();
    public string Username { get; set; } = "pancho@pfdigital.cl";
    public bool RefreshFailsWithInvalidGrant { get; set; }
    public List<string> RefreshTokensUsed { get; } = [];

    public string BuildAuthorizeUrl(string redirectUri, string state, string codeChallenge) =>
        QueryHelpers.AddQueryString("https://login.test/authorize", new Dictionary<string, string?>
        {
            ["redirect_uri"] = redirectUri, ["state"] = state, ["code_challenge"] = codeChallenge,
        });

    public Task<EntraTokens> RedeemCodeAsync(string code, string redirectUri, string codeVerifier, CancellationToken ct) =>
        Task.FromResult(NewTokens());

    public Task<EntraTokens> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        RefreshTokensUsed.Add(refreshToken);
        if (RefreshFailsWithInvalidGrant)
            throw new EntraTokenException("invalid_grant", "AADSTS70008: expired");
        return Task.FromResult(NewTokens());
    }

    private EntraTokens NewTokens()
    {
        var n = Interlocked.Increment(ref _counter);
        return new EntraTokens($"graph-access-{n}", $"entra-refresh-{n}", Time.GetUtcNow().AddHours(1), IdToken());
    }

    private string IdToken()
    {
        static string B64(string s) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(s));
        var payload = JsonSerializer.Serialize(new { oid = "user-oid", tid = "tenant-id", preferred_username = Username, name = "Pancho" });
        return $"{B64("{\"alg\":\"none\"}")}.{B64(payload)}.sig";
    }
}

internal sealed record GraphCall(HttpMethod Method, string PathAndQuery, string? Authorization, JsonNode? Body);

/// <summary>Simulates Microsoft Graph /me/todo.</summary>
internal sealed class FakeGraphHandler : HttpMessageHandler
{
    public ConcurrentQueue<GraphCall> Calls { get; } = new();

    public JsonArray Lists { get; } = JsonNode.Parse("""
        [
          { "id": "L1", "displayName": "Tasks", "isOwner": true, "isShared": false, "wellknownListName": "defaultList" },
          { "id": "L2", "displayName": "Shopping", "isOwner": true, "isShared": false, "wellknownListName": "none" }
        ]
        """)!.AsArray();

    public JsonArray Tasks { get; } = JsonNode.Parse("""
        [
          { "id": "T1", "title": "Send quote", "status": "notStarted", "importance": "high", "isReminderOn": false,
            "body": { "content": "Temuco client", "contentType": "text" },
            "dueDateTime": { "dateTime": "2026-12-20T03:00:00.0000000", "timeZone": "UTC" },
            "createdDateTime": "2026-12-10T15:00:00Z" }
        ]
        """)!.AsArray();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
        Calls.Enqueue(new GraphCall(request.Method, request.RequestUri.PathAndQuery, request.Headers.Authorization?.ToString(), body));

        if (request.Method == HttpMethod.Get && path == "/v1.0/me/todo/lists")
            return Json(new JsonObject { ["value"] = Lists.DeepClone() });

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries); // v1.0 me todo lists {id} tasks [{taskId}]
        if (parts.Length >= 6 && parts[3] == "lists" && parts[5] == "tasks")
        {
            if (parts.Length == 6 && request.Method == HttpMethod.Get)
                return Json(new JsonObject { ["value"] = Tasks.DeepClone() });

            if (parts.Length == 6 && request.Method == HttpMethod.Post)
            {
                var created = body!.DeepClone().AsObject();
                ApplyToDoDateRules(created);
                created["id"] = "NEW";
                created["status"] = "notStarted";
                created["importance"] ??= "normal";
                created["isReminderOn"] ??= false;
                return Json(created, HttpStatusCode.Created);
            }

            if (parts.Length == 7 && request.Method == HttpMethod.Patch)
            {
                if (parts[6] != "T1")
                    return Json(JsonNode.Parse("""{"error":{"code":"ErrorItemNotFound","message":"The specified object was not found in the store."}}""")!, HttpStatusCode.NotFound);
                var task = Tasks[0]!.DeepClone().AsObject();
                foreach (var (k, v) in body!.AsObject())
                    task[k] = v?.DeepClone();
                ApplyToDoDateRules(task);
                return Json(task);
            }
        }

        return Json(JsonNode.Parse("""{"error":{"code":"BadRequest","message":"route not simulated"}}""")!, HttpStatusCode.BadRequest);
    }

    /// <summary>Completion date the fake reports, the way To Do stores it: the UTC date at 00:00 UTC.</summary>
    public const string CompletedDateTime = "2026-12-21T00:00:00.0000000";

    /// <summary>
    /// Mimics how To Do stores dates written through Graph: a due date keeps only the date part of the
    /// dateTime it was sent and comes back as that date at 00:00 UTC, whatever time zone was sent.
    /// Completing a task sets completedDateTime to a date at 00:00 UTC too.
    /// </summary>
    private static void ApplyToDoDateRules(JsonObject task)
    {
        if (task["dueDateTime"]?["dateTime"]?.GetValue<string>() is { Length: >= 10 } due)
            task["dueDateTime"] = new JsonObject { ["dateTime"] = due[..10] + "T00:00:00.0000000", ["timeZone"] = "UTC" };

        if (task["status"]?.GetValue<string>() == "completed")
            task["completedDateTime"] ??= new JsonObject { ["dateTime"] = CompletedDateTime, ["timeZone"] = "UTC" };
        else
            task.Remove("completedDateTime");
    }

    private static HttpResponseMessage Json(JsonNode node, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json") };
}

internal sealed class TestApp : WebApplicationFactory<Program>
{
    public const string BaseUrl = "https://todo.test";
    public const string ClaudeCallback = "https://claude.ai/api/mcp/auth_callback";

    public TestTime Time { get; } = new();
    public FakeEntraClient Entra { get; }
    public FakeGraphHandler Graph { get; } = new();
    public string[] AllowedUsers { get; init; } = [];

    public TestApp() => Entra = new FakeEntraClient { Time = Time };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("TodoMcp:PublicBaseUrl", BaseUrl);
        builder.UseSetting("TodoMcp:Entra:TenantId", "tenant-id");
        builder.UseSetting("TodoMcp:Entra:ClientId", "entra-client");
        builder.UseSetting("TodoMcp:Entra:ClientSecret", "entra-secret");
        for (var i = 0; i < AllowedUsers.Length; i++)
            builder.UseSetting($"TodoMcp:AllowedUsers:{i}", AllowedUsers[i]);

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Time);
            services.AddSingleton<IEntraClient>(Entra);
            services.AddHttpClient<GraphTodoClient>().ConfigurePrimaryHttpMessageHandler(() => Graph);
        });
    }

    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = true,
        BaseAddress = new Uri(BaseUrl),
    });

    public sealed record Tokens(string AccessToken, string? RefreshToken, int ExpiresIn, string ClientId);

    /// <summary>Runs the full flow Claude performs: registration, sign-in and code redemption.</summary>
    public async Task<Tokens> ConnectAsync(string redirectUri = ClaudeCallback)
    {
        using var browser = Browser();
        var clientId = await RegisterAsync(browser, redirectUri);
        var verifier = Pkce.CreateVerifier();

        var code = await AuthorizeAsync(browser, clientId, redirectUri, verifier);

        var response = await RedeemAsync(browser, clientId, code, redirectUri, verifier);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonObject>();
        return new Tokens(json!["access_token"]!.GetValue<string>(), json["refresh_token"]?.GetValue<string>(),
            json["expires_in"]!.GetValue<int>(), clientId);
    }

    public static async Task<string> RegisterAsync(HttpClient browser, string redirectUri)
    {
        var response = await browser.PostAsJsonAsync("/register", new { redirect_uris = new[] { redirectUri }, client_name = "Claude" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["client_id"]!.GetValue<string>();
    }

    /// <summary>Returns the code the server hands back in the redirect to the client.</summary>
    public static async Task<string> AuthorizeAsync(HttpClient browser, string clientId, string redirectUri, string verifier)
    {
        var location = await StartLoginAsync(browser, clientId, redirectUri, verifier);
        var entraState = QueryHelpers.ParseQuery(location.Query)["state"].ToString();

        var callback = await browser.GetAsync($"/oauth/callback?code=entra-code&state={Uri.EscapeDataString(entraState)}");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var back = callback.Headers.Location!;
        Assert.StartsWith(redirectUri, back.ToString());
        var query = QueryHelpers.ParseQuery(back.Query);
        Assert.Equal("claude-state", query["state"].ToString());
        Assert.Equal(BaseUrl, query["iss"].ToString());
        return query.TryGetValue("code", out var code) ? code.ToString() : throw new InvalidOperationException("no code: " + back);
    }

    public static async Task<Uri> StartLoginAsync(HttpClient browser, string clientId, string redirectUri, string verifier)
    {
        var url = QueryHelpers.AddQueryString("/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["code_challenge"] = Pkce.ChallengeS256(verifier),
            ["code_challenge_method"] = "S256",
            ["state"] = "claude-state",
            ["scope"] = "todo",
            ["resource"] = BaseUrl + "/mcp",
        });
        var response = await browser.GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.Equal("login.test", location.Host);
        return location;
    }

    public static Task<HttpResponseMessage> RedeemAsync(HttpClient browser, string clientId, string code, string redirectUri, string verifier) =>
        browser.PostAsync("/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier,
            ["resource"] = BaseUrl + "/mcp",
        }));

    public static Task<HttpResponseMessage> RefreshAsync(HttpClient browser, string clientId, string refreshToken) =>
        browser.PostAsync("/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = refreshToken,
        }));

    public async Task<McpClient> McpClientAsync(string accessToken)
    {
        var http = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(BaseUrl) });
        http.DefaultRequestHeaders.Authorization = new("Bearer", accessToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(BaseUrl + "/mcp") },
            http, NullLoggerFactory.Instance, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: TestContext.Current.CancellationToken);
    }
}
