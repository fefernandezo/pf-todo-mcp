namespace PfTodoMcp.Auth;

// Todo lo que el servidor emite (client_id, códigos, tokens) son estos registros
// serializados y cifrados con ASP.NET Data Protection. Así el servidor no necesita base de datos.

/// <summary>Cliente registrado por Dynamic Client Registration (RFC 7591).</summary>
internal sealed record ClientRegistration(string[] RedirectUris, string? ClientName, DateTimeOffset IssuedAt);

/// <summary>Estado que viaja a Entra y vuelve en el callback.</summary>
internal sealed record AuthorizeState(
    string ClientId,
    string RedirectUri,
    string? ClientState,
    string CodeChallenge,
    string? Scope,
    string EntraCodeVerifier,
    string BrowserNonce,
    DateTimeOffset ExpiresAt);

/// <summary>Código de autorización que el servidor entrega al cliente MCP.</summary>
internal sealed record AuthCodePayload(
    string Id,
    string ClientId,
    string RedirectUri,
    string CodeChallenge,
    string? Scope,
    EntraTokens Entra,
    UserInfo User,
    DateTimeOffset ExpiresAt);

/// <summary>Access token del servidor. Lleva dentro el token de Graph del usuario.</summary>
internal sealed record AccessTokenPayload(
    string ClientId,
    UserInfo User,
    string GraphAccessToken,
    DateTimeOffset ExpiresAt);

/// <summary>Refresh token del servidor. Lleva dentro el refresh token de Entra.</summary>
internal sealed record RefreshTokenPayload(
    string Id,
    string ClientId,
    string? Scope,
    UserInfo User,
    string EntraRefreshToken,
    DateTimeOffset ExpiresAt);

internal sealed record EntraTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt, string? IdToken);

internal sealed record UserInfo(string ObjectId, string? TenantId, string? Username, string? Name);
