using Microsoft.Extensions.Options;
using PfTodoMcp.Options;

namespace PfTodoMcp.Auth;

/// <summary>
/// Only redirect URIs from the allow list are accepted. Loopback ones
/// (localhost and 127.0.0.1) are compared ignoring the port, as RFC 8252 requires.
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
