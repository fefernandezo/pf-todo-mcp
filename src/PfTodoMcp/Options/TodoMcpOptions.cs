using System.ComponentModel.DataAnnotations;

namespace PfTodoMcp.Options;

/// <summary>Configuración del servidor (sección "TodoMcp").</summary>
public sealed class TodoMcpOptions
{
    public const string SectionName = "TodoMcp";

    /// <summary>URL pública del servidor, sin barra final. Ej: https://pf-todo-mcp.azurewebsites.net</summary>
    [Required, Url]
    public string PublicBaseUrl { get; set; } = "";

    /// <summary>Ruta del endpoint MCP. La URL que se pega en Claude es PublicBaseUrl + McpPath.</summary>
    public string McpPath { get; set; } = "/mcp";

    [Required]
    public EntraOptions Entra { get; set; } = new();

    /// <summary>
    /// Redirect URIs de clientes MCP aceptadas en /register y /authorize.
    /// Las URIs de loopback (http://localhost y http://127.0.0.1) se comparan sin puerto.
    /// </summary>
    public List<string> AllowedRedirectUris { get; set; } =
    [
        "https://claude.ai/api/mcp/auth_callback",
        "http://localhost/callback",
        "http://127.0.0.1/callback",
    ];

    /// <summary>
    /// Usuarios (UPN o correo) que pueden conectarse. Vacío = cualquier usuario del tenant configurado.
    /// </summary>
    public List<string> AllowedUsers { get; set; } = [];

    /// <summary>Zona horaria (IANA o Windows) con la que se guardan fechas de vencimiento y recordatorios.</summary>
    public string TimeZone { get; set; } = "America/Santiago";

    /// <summary>Vida del refresh token propio del servidor.</summary>
    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(90);

    public string McpResourceUri => PublicBaseUrl.TrimEnd('/') + McpPath;
}

public sealed class EntraOptions
{
    /// <summary>Instancia de login. Normalmente https://login.microsoftonline.com</summary>
    public string Instance { get; set; } = "https://login.microsoftonline.com";

    /// <summary>Id del tenant (GUID o dominio), o "common"/"consumers" para cuentas personales.</summary>
    [Required]
    public string TenantId { get; set; } = "";

    [Required]
    public string ClientId { get; set; } = "";

    [Required]
    public string ClientSecret { get; set; } = "";

    /// <summary>Scopes delegados que se piden a Entra.</summary>
    public string Scopes { get; set; } = "openid profile offline_access User.Read Tasks.ReadWrite";

    public string AuthorityBase => $"{Instance.TrimEnd('/')}/{TenantId}/oauth2/v2.0";
}
