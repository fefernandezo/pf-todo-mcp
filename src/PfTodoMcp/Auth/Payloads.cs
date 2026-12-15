namespace PfTodoMcp.Auth;

// Everything the server issues (client_ids, codes, tokens) is one of these records,
// serialized and encrypted with ASP.NET Data Protection. That way the server needs no database.

/// <summary>Client registered through Dynamic Client Registration (RFC 7591).</summary>
internal sealed record ClientRegistration(string[] RedirectUris, string? ClientName, DateTimeOffset IssuedAt);

/// <summary>State that travels to Entra and comes back in the callback.</summary>
internal sealed record AuthorizeState(
    string ClientId,
    string RedirectUri,
    string? ClientState,
    string CodeChallenge,
    string? Scope,
    string EntraCodeVerifier,
    string BrowserNonce,
    DateTimeOffset ExpiresAt);

/// <summary>Authorization code the server hands to the MCP client.</summary>
internal sealed record AuthCodePayload(
    string Id,
    string ClientId,
    string RedirectUri,
    string CodeChallenge,
    string? Scope,
    EntraTokens Entra,
    UserInfo User,
    DateTimeOffset ExpiresAt);

/// <summary>The server's access token. Carries the user's Graph token inside.</summary>
internal sealed record AccessTokenPayload(
    string ClientId,
    UserInfo User,
    string GraphAccessToken,
    DateTimeOffset ExpiresAt);

/// <summary>The server's refresh token. Carries the Entra refresh token inside.</summary>
internal sealed record RefreshTokenPayload(
    string Id,
    string ClientId,
    string? Scope,
    UserInfo User,
    string EntraRefreshToken,
    DateTimeOffset ExpiresAt);

internal sealed record EntraTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt, string? IdToken);

internal sealed record UserInfo(string ObjectId, string? TenantId, string? Username, string? Name);
