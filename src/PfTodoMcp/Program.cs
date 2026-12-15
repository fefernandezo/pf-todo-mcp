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

// ---------- Configuración ----------
builder.Services.AddOptions<TodoMcpOptions>()
    .Bind(builder.Configuration.GetSection(TodoMcpOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<TodoMcpOptions>, TodoMcpOptionsValidator>();

var mcpOptions = builder.Configuration.GetSection(TodoMcpOptions.SectionName).Get<TodoMcpOptions>() ?? new();

// ---------- Data Protection: cifra los client_id, códigos y tokens ----------
// Las llaves deben sobrevivir reinicios; si se pierden, Claude pide volver a conectar.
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

// ---------- OAuth propio delante de Entra ----------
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
        // RFC 9728: Claude lee este documento para encontrar el servidor de autorización.
        // Se fija la URL pública para que el 401 apunte a ella aunque haya un proxy delante.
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

// Azure App Service y Container Apps terminan TLS antes de la app.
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

app.MapGet("/", () => Results.Text("pf-todo-mcp funcionando. Endpoint MCP: " + mcpOptions.McpPath));
app.MapGet("/healthz", () => Results.Ok("ok"));
app.MapOAuthEndpoints();
app.MapMcp(mcpOptions.McpPath).RequireAuthorization();

app.Run();

public partial class Program;
