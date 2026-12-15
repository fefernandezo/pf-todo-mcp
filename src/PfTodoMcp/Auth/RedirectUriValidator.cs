using Microsoft.Extensions.Options;
using PfTodoMcp.Options;

namespace PfTodoMcp.Auth;

/// <summary>
/// Solo se aceptan redirect URIs de la lista permitida. Las de loopback
/// (localhost y 127.0.0.1) se comparan ignorando el puerto, como pide RFC 8252.
/// </summary>
internal sealed class RedirectUriValidator(IOptions<TodoMcpOptions> options)
{
    public bool IsAllowed(string? redirectUri)
    {
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var candidate) || !string.IsNullOrEmpty(candidate.Fragment))
            return false;

        foreach (var allowed in options.Value.AllowedRedirectUris)
        {
            if (!Uri.TryCreate(allowed, UriKind.Absolute, out var a))
                continue;

            if (IsLoopback(a) && IsLoopback(candidate))
            {
                if (a.Scheme == candidate.Scheme &&
                    string.Equals(a.Host, candidate.Host, StringComparison.OrdinalIgnoreCase) &&
                    a.AbsolutePath == candidate.AbsolutePath &&
                    string.IsNullOrEmpty(candidate.Query))
                    return true;
            }
            else if (string.Equals(a.AbsoluteUri, candidate.AbsoluteUri, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsLoopback(Uri u) =>
        u.Scheme == Uri.UriSchemeHttp && (u.Host == "localhost" || u.Host == "127.0.0.1");
}
