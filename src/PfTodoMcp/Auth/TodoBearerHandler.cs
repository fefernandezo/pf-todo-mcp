using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace PfTodoMcp.Auth;

/// <summary>Validates the access tokens issued by this same server.</summary>
internal sealed class TodoBearerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    TokenProtector protector)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "PfTodoBearer";
    public const string GraphTokenClaim = "pftodo:graph_token";
    public const string ClientIdClaim = "client_id";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (string.IsNullOrEmpty(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(AuthenticateResult.NoResult());

        var token = protector.Unprotect<AccessTokenPayload>(TokenProtector.Purposes.AccessToken, header["Bearer ".Length..].Trim());
        if (token is null)
            return Task.FromResult(AuthenticateResult.Fail("invalid_token"));
        if (token.ExpiresAt <= protector.Now)
            return Task.FromResult(AuthenticateResult.Fail("token_expired"));

        var claims = new List<Claim>
        {
            new("oid", token.User.ObjectId),
            new(ClaimTypes.NameIdentifier, token.User.ObjectId),
            new(ClientIdClaim, token.ClientId),
            new(GraphTokenClaim, token.GraphAccessToken),
        };
        if (token.User.Username is { } upn) claims.Add(new("preferred_username", upn));
        if (token.User.Name is { } name) claims.Add(new(ClaimTypes.Name, name));
        if (token.User.TenantId is { } tid) claims.Add(new("tid", tid));

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
