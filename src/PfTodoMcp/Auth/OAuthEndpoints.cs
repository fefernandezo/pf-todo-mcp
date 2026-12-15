using System.Net;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using PfTodoMcp.Options;

namespace PfTodoMcp.Auth;

/// <summary>
/// Servidor de autorización OAuth 2.1 propio, delante de Microsoft Entra ID.
/// Claude se registra solo (DCR), el usuario inicia sesión en Entra y el servidor
/// le entrega a Claude tokens propios que llevan cifrados los tokens de Microsoft Graph.
/// Así no hace falta un dominio verificado en Entra ni que Entra soporte DCR.
/// </summary>
internal static class OAuthEndpoints
{
    public const string AuthorizationServerMetadataPath = "/.well-known/oauth-authorization-server";
    public const string ProtectedResourceMetadataPath = "/.well-known/oauth-protected-resource";
    public const string AuthorizePath = "/authorize";
    public const string CallbackPath = "/oauth/callback";
    public const string TokenPath = "/token";
    public const string RegisterPath = "/register";
    public const string DefaultScope = "todo";
    internal const string NonceCookie = "pftodo_oauth_nonce";

    private static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    public static IEndpointRouteBuilder MapOAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(AuthorizationServerMetadataPath, Metadata);

        // RFC 9728. El handler de MCP ya lo sirve cuando el Host coincide con PublicBaseUrl;
        // estas rutas lo entregan igual detrás de cualquier proxy o dominio alternativo.
        var mcpPath = app.ServiceProvider.GetRequiredService<IOptions<TodoMcpOptions>>().Value.McpPath;
        app.MapGet(ProtectedResourceMetadataPath + mcpPath, ProtectedResource);
        app.MapGet(ProtectedResourceMetadataPath, ProtectedResource);
        app.MapPost(RegisterPath, Register);
        app.MapGet(AuthorizePath, Authorize);
        app.MapGet(CallbackPath, Callback);
        app.MapPost(TokenPath, Token).DisableAntiforgery();
        return app;
    }

    // ---------- RFC 8414 ----------

    private static IResult Metadata(IOptions<TodoMcpOptions> options)
    {
        var issuer = Issuer(options.Value);
        return Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = issuer,
            ["authorization_endpoint"] = issuer + AuthorizePath,
            ["token_endpoint"] = issuer + TokenPath,
            ["registration_endpoint"] = issuer + RegisterPath,
            ["response_types_supported"] = new[] { "code" },
            ["response_modes_supported"] = new[] { "query" },
            ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
            ["code_challenge_methods_supported"] = new[] { "S256" },
            ["token_endpoint_auth_methods_supported"] = new[] { "none" },
            ["scopes_supported"] = new[] { DefaultScope, "offline_access" },
            ["authorization_response_iss_parameter_supported"] = true,
        });
    }

    private static IResult ProtectedResource(IOptions<TodoMcpOptions> options) =>
        Results.Json(new Dictionary<string, object>
        {
            ["resource"] = options.Value.McpResourceUri,
            ["authorization_servers"] = new[] { Issuer(options.Value) },
            ["bearer_methods_supported"] = new[] { "header" },
            ["scopes_supported"] = new[] { DefaultScope },
            ["resource_name"] = "Microsoft To Do (PF Digital)",
        });

    // ---------- RFC 7591 ----------

    internal sealed class RegistrationRequest
    {
        [JsonPropertyName("redirect_uris")] public string[]? RedirectUris { get; set; }
        [JsonPropertyName("client_name")] public string? ClientName { get; set; }
        [JsonPropertyName("token_endpoint_auth_method")] public string? TokenEndpointAuthMethod { get; set; }
        [JsonPropertyName("grant_types")] public string[]? GrantTypes { get; set; }
        [JsonPropertyName("response_types")] public string[]? ResponseTypes { get; set; }
    }

    private static IResult Register(RegistrationRequest? request, RedirectUriValidator redirects, TokenProtector protector)
    {
        if (request?.RedirectUris is not { Length: > 0 } uris)
            return RegistrationError("invalid_redirect_uri", "redirect_uris es obligatorio.");

        var rejected = uris.FirstOrDefault(u => !redirects.IsAllowed(u));
        if (rejected is not null)
            return RegistrationError("invalid_redirect_uri", $"Redirect URI no permitida: {rejected}");

        if (request.TokenEndpointAuthMethod is not (null or "none"))
            return RegistrationError("invalid_client_metadata", "Solo se admite token_endpoint_auth_method=none (cliente público con PKCE).");

        if (request.GrantTypes?.Except(["authorization_code", "refresh_token"]).Any() == true)
            return RegistrationError("invalid_client_metadata", "Solo se admiten authorization_code y refresh_token.");

        var clientName = request.ClientName is { Length: > 200 } n ? n[..200] : request.ClientName;
        var registration = new ClientRegistration(uris, clientName, protector.Now);
        var clientId = protector.Protect(TokenProtector.Purposes.Client, registration);

        return Results.Json(new Dictionary<string, object?>
        {
            ["client_id"] = clientId,
            ["client_id_issued_at"] = registration.IssuedAt.ToUnixTimeSeconds(),
            ["client_name"] = clientName,
            ["redirect_uris"] = uris,
            ["token_endpoint_auth_method"] = "none",
            ["grant_types"] = new[] { "authorization_code", "refresh_token" },
            ["response_types"] = new[] { "code" },
        }, statusCode: StatusCodes.Status201Created);
    }

    // ---------- /authorize ----------

    private static IResult Authorize(
        HttpContext http,
        IOptions<TodoMcpOptions> options,
        TokenProtector protector,
        RedirectUriValidator redirects,
        IEntraClient entra)
    {
        var q = http.Request.Query;
        string? clientId = q["client_id"], redirectUri = q["redirect_uri"], clientState = q["state"];

        // Errores que no permiten redirigir de vuelta al cliente se muestran en pantalla.
        var client = protector.Unprotect<ClientRegistration>(TokenProtector.Purposes.Client, clientId);
        if (client is null)
            return ErrorPage("Cliente desconocido", "El client_id no es válido. Vuelve a agregar el conector en Claude.");
        if (redirectUri is null || !client.RedirectUris.Contains(redirectUri) || !redirects.IsAllowed(redirectUri))
            return ErrorPage("Redirect URI no permitida", "La dirección de retorno no está registrada para este cliente.");

        IResult Fail(string error, string description) =>
            Results.Redirect(WithQuery(redirectUri, new()
            {
                ["error"] = error,
                ["error_description"] = description,
                ["state"] = clientState,
                ["iss"] = Issuer(options.Value),
            }));

        if (q["response_type"] != "code")
            return Fail("unsupported_response_type", "Solo se admite response_type=code.");
        if (q["code_challenge_method"] != "S256" || string.IsNullOrEmpty(q["code_challenge"]))
            return Fail("invalid_request", "Se requiere PKCE con S256.");
        if (!string.IsNullOrEmpty(q["resource"]) && !SameResource(q["resource"]!, options.Value))
            return Fail("invalid_target", "El parámetro resource no corresponde a este servidor.");

        var nonce = TokenProtector.RandomId(16);
        var entraVerifier = Pkce.CreateVerifier();
        var state = new AuthorizeState(
            clientId!, redirectUri, clientState, q["code_challenge"]!, NullIfEmpty(q["scope"]),
            entraVerifier, nonce, protector.Now.Add(StateLifetime));

        http.Response.Cookies.Append(NonceCookie, nonce, new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = CallbackPath,
            MaxAge = StateLifetime,
        });

        var entraUrl = entra.BuildAuthorizeUrl(
            Issuer(options.Value) + CallbackPath,
            protector.Protect(TokenProtector.Purposes.State, state),
            Pkce.ChallengeS256(entraVerifier));

        return Results.Redirect(entraUrl);
    }

    // ---------- Retorno desde Entra ----------

    private static async Task<IResult> Callback(
        HttpContext http,
        IOptions<TodoMcpOptions> options,
        TokenProtector protector,
        IEntraClient entra,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var log = loggers.CreateLogger(typeof(OAuthEndpoints));
        var q = http.Request.Query;
        var state = protector.Unprotect<AuthorizeState>(TokenProtector.Purposes.State, q["state"]);
        if (state is null || state.ExpiresAt < protector.Now)
            return ErrorPage("Sesión vencida", "El inicio de sesión tardó demasiado o no es válido. Inténtalo de nuevo desde Claude.");

        var cookieNonce = http.Request.Cookies[NonceCookie];
        http.Response.Cookies.Delete(NonceCookie, new CookieOptions { Path = CallbackPath });
        if (cookieNonce != state.BrowserNonce)
            return ErrorPage("Sesión no válida", "El inicio de sesión no se completó en el mismo navegador. Inténtalo de nuevo desde Claude.");

        var issuer = Issuer(options.Value);
        IResult BackToClient(Dictionary<string, string?> values)
        {
            values["state"] = state.ClientState;
            values["iss"] = issuer;
            return Results.Redirect(WithQuery(state.RedirectUri, values));
        }

        if (!string.IsNullOrEmpty(q["error"]))
        {
            log.LogWarning("Entra devolvió error en el login: {Error} {Description}", q["error"].ToString(), q["error_description"].ToString());
            return BackToClient(new() { ["error"] = "access_denied", ["error_description"] = "No se completó el inicio de sesión en Microsoft." });
        }

        EntraTokens tokens;
        UserInfo user;
        try
        {
            tokens = await entra.RedeemCodeAsync(q["code"].ToString(), issuer + CallbackPath, state.EntraCodeVerifier, ct);
            user = EntraClient.ReadUser(tokens.IdToken);
        }
        catch (EntraTokenException e)
        {
            log.LogError(e, "No se pudo canjear el código de Entra");
            return BackToClient(new() { ["error"] = "server_error", ["error_description"] = "Microsoft rechazó el inicio de sesión." });
        }

        var allowed = options.Value.AllowedUsers;
        if (allowed.Count > 0 && !allowed.Contains(user.Username ?? "", StringComparer.OrdinalIgnoreCase))
        {
            log.LogWarning("Usuario no autorizado intentó conectarse: {User}", user.Username);
            return BackToClient(new() { ["error"] = "access_denied", ["error_description"] = "Este usuario no tiene permiso para usar el servidor." });
        }

        var code = new AuthCodePayload(
            TokenProtector.RandomId(16), state.ClientId, state.RedirectUri, state.CodeChallenge, state.Scope,
            tokens, user, protector.Now.Add(CodeLifetime));

        log.LogInformation("Login correcto de {User}", user.Username);
        return BackToClient(new() { ["code"] = protector.Protect(TokenProtector.Purposes.Code, code) });
    }

    // ---------- /token ----------

    private static async Task<IResult> Token(
        HttpContext http,
        IOptions<TodoMcpOptions> options,
        TokenProtector protector,
        OneTimeUseCache oneTime,
        IEntraClient entra,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        if (!http.Request.HasFormContentType)
            return TokenError("invalid_request", "Se espera application/x-www-form-urlencoded.");

        var form = await http.Request.ReadFormAsync(ct);
        string? clientId = form["client_id"];
        if (!string.IsNullOrEmpty(form["resource"]) && !SameResource(form["resource"]!, options.Value))
            return TokenError("invalid_target", "El parámetro resource no corresponde a este servidor.");

        switch (form["grant_type"].ToString())
        {
            case "authorization_code":
            {
                var code = protector.Unprotect<AuthCodePayload>(TokenProtector.Purposes.Code, form["code"]);
                if (code is null || code.ExpiresAt < protector.Now)
                    return TokenError("invalid_grant", "Código inválido o vencido.");
                if (clientId != code.ClientId)
                    return TokenError("invalid_grant", "El código pertenece a otro cliente.");
                if (form["redirect_uri"] != code.RedirectUri)
                    return TokenError("invalid_grant", "redirect_uri no coincide.");
                if (!Pkce.Verify(form["code_verifier"], code.CodeChallenge))
                    return TokenError("invalid_grant", "code_verifier no coincide (PKCE).");
                if (!oneTime.TryUse("code", code.Id, code.ExpiresAt))
                    return TokenError("invalid_grant", "El código ya fue usado.");

                return IssueTokens(protector, code.ClientId, code.Scope, code.User, code.Entra, previousRefreshToken: null, options.Value);
            }

            case "refresh_token":
            {
                var refresh = protector.Unprotect<RefreshTokenPayload>(TokenProtector.Purposes.RefreshToken, form["refresh_token"]);
                if (refresh is null || refresh.ExpiresAt < protector.Now)
                    return TokenError("invalid_grant", "Refresh token inválido o vencido.");
                if (clientId != refresh.ClientId)
                    return TokenError("invalid_grant", "El refresh token pertenece a otro cliente.");
                if (!oneTime.TryUse("refresh", refresh.Id, refresh.ExpiresAt))
                    return TokenError("invalid_grant", "El refresh token ya fue usado.");

                try
                {
                    var tokens = await entra.RefreshAsync(refresh.EntraRefreshToken, ct);
                    return IssueTokens(protector, refresh.ClientId, refresh.Scope, refresh.User, tokens, refresh.EntraRefreshToken, options.Value);
                }
                catch (EntraTokenException e)
                {
                    loggers.CreateLogger(typeof(OAuthEndpoints)).LogWarning(e, "Entra rechazó el refresh token");
                    return e.IsInvalidGrant
                        ? TokenError("invalid_grant", "La sesión con Microsoft venció. Vuelve a conectar el conector.")
                        : TokenError("temporarily_unavailable", "Microsoft no respondió. Intenta de nuevo.", StatusCodes.Status503ServiceUnavailable);
                }
            }

            default:
                return TokenError("unsupported_grant_type", "Solo authorization_code y refresh_token.");
        }
    }

    private static IResult IssueTokens(
        TokenProtector protector, string clientId, string? scope, UserInfo user, EntraTokens entraTokens,
        string? previousRefreshToken, TodoMcpOptions options)
    {
        var now = protector.Now;
        var accessExpires = entraTokens.ExpiresAt;
        var access = new AccessTokenPayload(clientId, user, entraTokens.AccessToken, accessExpires);

        var response = new Dictionary<string, object?>
        {
            ["access_token"] = protector.Protect(TokenProtector.Purposes.AccessToken, access),
            ["token_type"] = "Bearer",
            ["expires_in"] = (int)Math.Max(0, (accessExpires - now).TotalSeconds),
            ["scope"] = scope ?? DefaultScope,
        };

        // Entra no siempre rota el refresh token; si no manda uno nuevo se reutiliza el anterior.
        var entraRefresh = entraTokens.RefreshToken ?? previousRefreshToken;
        if (entraRefresh is not null)
        {
            var refresh = new RefreshTokenPayload(
                TokenProtector.RandomId(16), clientId, scope, user, entraRefresh, now.Add(options.RefreshTokenLifetime));
            response["refresh_token"] = protector.Protect(TokenProtector.Purposes.RefreshToken, refresh);
        }

        return new NoStoreResult(Results.Json(response));
    }

    // ---------- utilidades ----------

    internal static string Issuer(TodoMcpOptions o) => o.PublicBaseUrl.TrimEnd('/');

    private static bool SameResource(string resource, TodoMcpOptions o) =>
        string.Equals(resource.TrimEnd('/'), o.McpResourceUri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(resource.TrimEnd('/'), Issuer(o), StringComparison.OrdinalIgnoreCase);

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string WithQuery(string uri, Dictionary<string, string?> values) =>
        QueryHelpers.AddQueryString(uri, values.Where(kv => kv.Value is not null)!);

    private static IResult RegistrationError(string error, string description) =>
        Results.Json(new { error, error_description = description }, statusCode: StatusCodes.Status400BadRequest);

    private static IResult TokenError(string error, string description, int status = StatusCodes.Status400BadRequest) =>
        new NoStoreResult(Results.Json(new { error, error_description = description }, statusCode: status));

    private static IResult ErrorPage(string title, string message) =>
        Results.Content($$"""
            <!doctype html>
            <html lang="es"><head><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(title)}}</title>
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <style>body{font-family:system-ui,sans-serif;max-width:32rem;margin:4rem auto;padding:0 1rem;color:#222}</style></head>
            <body><h1>{{WebUtility.HtmlEncode(title)}}</h1><p>{{WebUtility.HtmlEncode(message)}}</p></body></html>
            """, "text/html; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);

    private sealed class NoStoreResult(IResult inner) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            httpContext.Response.Headers.Pragma = "no-cache";
            return inner.ExecuteAsync(httpContext);
        }
    }
}
