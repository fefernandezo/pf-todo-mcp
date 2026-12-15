using System.ComponentModel.DataAnnotations;

namespace PfTodoMcp.Options;

/// <summary>Server configuration ("TodoMcp" section).</summary>
public sealed class TodoMcpOptions
{
    public const string SectionName = "TodoMcp";

    /// <summary>Public URL of the server, without a trailing slash. E.g. https://pf-todo-mcp.azurewebsites.net</summary>
    [Required, Url]
    public string PublicBaseUrl { get; set; } = "";

    /// <summary>Path of the MCP endpoint. The URL you paste into Claude is PublicBaseUrl + McpPath.</summary>
    public string McpPath { get; set; } = "/mcp";

    [Required]
    public EntraOptions Entra { get; set; } = new();

    /// <summary>
    /// MCP client redirect URIs accepted at /register and /authorize.
    /// Loopback URIs (http://localhost and http://127.0.0.1) are compared without the port.
    /// </summary>
    public List<string> AllowedRedirectUris { get; set; } =
    [
        "https://claude.ai/api/mcp/auth_callback",
        "http://localhost/callback",
        "http://127.0.0.1/callback",
    ];

    /// <summary>
    /// Users (UPN or email) allowed to connect. Empty = any user of the configured tenant.
    /// </summary>
    public List<string> AllowedUsers { get; set; } = [];

    /// <summary>Time zone (IANA or Windows) used to store due dates and reminders.</summary>
    public string TimeZone { get; set; } = "America/Santiago";

    /// <summary>Lifetime of the server's own refresh token.</summary>
    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(90);

    public string McpResourceUri => PublicBaseUrl.TrimEnd('/') + McpPath;
}

public sealed class EntraOptions
{
    /// <summary>Login instance. Usually https://login.microsoftonline.com</summary>
    public string Instance { get; set; } = "https://login.microsoftonline.com";

    /// <summary>Tenant id (GUID or domain), or "common"/"consumers" for personal accounts.</summary>
    [Required]
    public string TenantId { get; set; } = "";

    [Required]
    public string ClientId { get; set; } = "";

    [Required]
    public string ClientSecret { get; set; } = "";

    /// <summary>Delegated scopes requested from Entra.</summary>
    public string Scopes { get; set; } = "openid profile offline_access User.Read Tasks.ReadWrite";

    public string AuthorityBase => $"{Instance.TrimEnd('/')}/{TenantId}/oauth2/v2.0";
}
