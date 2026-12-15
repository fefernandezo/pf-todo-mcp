using Azure.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore.Authentication;
using PfTodoMcp.Auth;
using PfTodoMcp.Graph;
using PfTodoMcp.Options;
using PfTodoMcp.Tools;

var builder = WebApplication.CreateBuilder(args);

// ---------- Configuration ----------
builder.Services.AddOptions<TodoMcpOptions>()
    .Bind(builder.Configuration.GetSection(TodoMcpOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<TodoMcpOptions>, TodoMcpOptionsValidator>();

var mcpOptions = builder.Configuration.GetSection(TodoMcpOptions.SectionName).Get<TodoMcpOptions>() ?? new();

// ---------- Data Protection: encrypts client_ids, codes and tokens ----------
// Keys must survive restarts; if they are lost, Claude asks to reconnect.
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("PfTodoMcp");
var keysBlobUri = builder.Configuration["DataProtection:BlobUri"];
var keysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(keysBlobUri))
    dataProtection.PersistKeysToAzureBlobStorage(new Uri(keysBlobUri), new DefaultAzureCredential());
else if (!string.IsNullOrWhiteSpace(keysPath))
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddMemoryCache();
builder.Services.AddHttpContextAccessor();

// ---------- Own OAuth server in front of Entra ----------
builder.Services.AddSingleton<TokenProtector>();
builder.Services.AddSingleton<RedirectUriValidator>();
builder.Services.AddSingleton<OneTimeUseCache>();
builder.Services.AddHttpClient<IEntraClient, EntraClient>(c => c.Timeout = TimeSpan.FromSeconds(8));

builder.Services
    .AddAuthentication(o =>
    {
        o.DefaultAuthenticateScheme = TodoBearerHandler.SchemeName;
        o.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme;
    })
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, TodoBearerHandler>(TodoBearerHandler.SchemeName, null)
    .AddMcp(o =>
    {
        // RFC 9728: Claude reads this document to find the authorization server.
        // Pin the public URL so the 401 points to it even behind a proxy.
        o.ResourceMetadataUri = new Uri(OAuthEndpoints.Issuer(mcpOptions) + OAuthEndpoints.ProtectedResourceMetadataPath + mcpOptions.McpPath);
        o.ResourceMetadata = new()
        {
            Resource = mcpOptions.McpResourceUri,
            AuthorizationServers = [OAuthEndpoints.Issuer(mcpOptions)],
            ScopesSupported = [OAuthEndpoints.DefaultScope],
            ResourceName = "Microsoft To Do (PF Digital)",
        };
    });
builder.Services.AddAuthorization();

// ---------- Microsoft Graph ----------
builder.Services.AddScoped<IGraphTokenSource, HttpContextGraphTokenSource>();
builder.Services.AddHttpClient<GraphTodoClient>(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton(sp => new TodoDates(sp.GetRequiredService<IOptions<TodoMcpOptions>>().Value.TimeZone));

// ---------- MCP ----------
builder.Services
    .AddMcpServer(o => o.ServerInfo = new() { Name = "pf-todo-mcp", Version = "1.0.0" })
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<TodoTools>();

// Azure App Service and Container Apps terminate TLS before the app.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => Results.Text("pf-todo-mcp is running. MCP endpoint: " + mcpOptions.McpPath));
app.MapGet("/healthz", () => Results.Ok("ok"));
app.MapOAuthEndpoints();
app.MapMcp(mcpOptions.McpPath).RequireAuthorization();

app.Run();

public partial class Program;
