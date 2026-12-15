using Microsoft.Extensions.Options;

namespace PfTodoMcp.Options;

internal sealed class TodoMcpOptionsValidator : IValidateOptions<TodoMcpOptions>
{
    public ValidateOptionsResult Validate(string? name, TodoMcpOptions o)
    {
        var errors = new List<string>();

        if (!Uri.TryCreate(o.PublicBaseUrl, UriKind.Absolute, out var baseUri))
            errors.Add("TodoMcp:PublicBaseUrl must be an absolute URL.");
        else if (baseUri.Scheme != Uri.UriSchemeHttps && !baseUri.IsLoopback)
            errors.Add("TodoMcp:PublicBaseUrl must use https (except localhost).");
        else if (baseUri.AbsolutePath != "/" || !string.IsNullOrEmpty(baseUri.Query))
            errors.Add("TodoMcp:PublicBaseUrl must be scheme and host only, without a path (e.g. https://my-app.azurewebsites.net).");

        if (!o.McpPath.StartsWith('/'))
            errors.Add("TodoMcp:McpPath must start with '/'.");
        if (string.IsNullOrWhiteSpace(o.Entra.TenantId))
            errors.Add("TodoMcp:Entra:TenantId is required.");
        if (string.IsNullOrWhiteSpace(o.Entra.ClientId))
            errors.Add("TodoMcp:Entra:ClientId is required.");
        if (string.IsNullOrWhiteSpace(o.Entra.ClientSecret))
            errors.Add("TodoMcp:Entra:ClientSecret is required.");
        if (o.AllowedRedirectUris.Count == 0)
            errors.Add("TodoMcp:AllowedRedirectUris cannot be empty.");
        if (TimeZoneHelper.TryFind(o.TimeZone) is null)
            errors.Add($"TodoMcp:TimeZone '{o.TimeZone}' is not a known time zone.");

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

    /// <summary>Graph accepts Windows time zone names; converts IANA ids when needed.</summary>
    public static string ToWindowsId(string id) =>
        TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windowsId) ? windowsId : id;
}
