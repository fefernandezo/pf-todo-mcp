using Microsoft.Extensions.Options;

namespace PfTodoMcp.Options;

internal sealed class TodoMcpOptionsValidator : IValidateOptions<TodoMcpOptions>
{
    public ValidateOptionsResult Validate(string? name, TodoMcpOptions o)
    {
        var errors = new List<string>();

        if (!Uri.TryCreate(o.PublicBaseUrl, UriKind.Absolute, out var baseUri))
            errors.Add("TodoMcp:PublicBaseUrl debe ser una URL absoluta.");
        else if (baseUri.Scheme != Uri.UriSchemeHttps && !baseUri.IsLoopback)
            errors.Add("TodoMcp:PublicBaseUrl debe usar https (salvo localhost).");
        else if (baseUri.AbsolutePath != "/" || !string.IsNullOrEmpty(baseUri.Query))
            errors.Add("TodoMcp:PublicBaseUrl debe ser solo esquema y host, sin ruta (ej: https://mi-app.azurewebsites.net).");

        if (!o.McpPath.StartsWith('/'))
            errors.Add("TodoMcp:McpPath debe empezar con '/'.");
        if (string.IsNullOrWhiteSpace(o.Entra.TenantId))
            errors.Add("TodoMcp:Entra:TenantId es obligatorio.");
        if (string.IsNullOrWhiteSpace(o.Entra.ClientId))
            errors.Add("TodoMcp:Entra:ClientId es obligatorio.");
        if (string.IsNullOrWhiteSpace(o.Entra.ClientSecret))
            errors.Add("TodoMcp:Entra:ClientSecret es obligatorio.");
        if (o.AllowedRedirectUris.Count == 0)
            errors.Add("TodoMcp:AllowedRedirectUris no puede estar vacío.");
        if (TimeZoneHelper.TryFind(o.TimeZone) is null)
            errors.Add($"TodoMcp:TimeZone '{o.TimeZone}' no es una zona horaria conocida.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

internal static class TimeZoneHelper
{
    public static TimeZoneInfo? TryFind(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
    }

    /// <summary>Graph acepta nombres de zona de Windows; convierte IANA si hace falta.</summary>
    public static string ToWindowsId(string id) =>
        TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windowsId) ? windowsId : id;
}
