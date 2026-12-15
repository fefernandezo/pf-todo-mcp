using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using PfTodoMcp.Options;

namespace PfTodoMcp.Auth;

/// <summary>Talks to Microsoft Entra ID (v2.0 endpoint) as a confidential client.</summary>
internal interface IEntraClient
{
    string BuildAuthorizeUrl(string redirectUri, string state, string codeChallenge);
    Task<EntraTokens> RedeemCodeAsync(string code, string redirectUri, string codeVerifier, CancellationToken ct);
    Task<EntraTokens> RefreshAsync(string refreshToken, CancellationToken ct);
}

internal sealed class EntraTokenException(string error, string? description)
    : Exception($"{error}: {description}")
{
    public string Error { get; } = error;

    /// <summary>The refresh token is no longer valid (expired, revoked, password changed, etc.).</summary>
    public bool IsInvalidGrant => Error is "invalid_grant" or "interaction_required";
}

internal sealed class EntraClient(HttpClient http, IOptions<TodoMcpOptions> options, TimeProvider time) : IEntraClient
{
    private EntraOptions Entra => options.Value.Entra;

    public string BuildAuthorizeUrl(string redirectUri, string state, string codeChallenge) =>
        QueryHelpers.AddQueryString($"{Entra.AuthorityBase}/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = Entra.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = Entra.Scopes,
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
        });

    public Task<EntraTokens> RedeemCodeAsync(string code, string redirectUri, string codeVerifier, CancellationToken ct) =>
        PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier,
            ["scope"] = Entra.Scopes,
        }, ct);

    public Task<EntraTokens> RefreshAsync(string refreshToken, CancellationToken ct) =>
        PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = Entra.Scopes,
        }, ct);

    private async Task<EntraTokens> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        form["client_id"] = Entra.ClientId;
        form["client_secret"] = Entra.ClientSecret;

        using var response = await http.PostAsync($"{Entra.AuthorityBase}/token", new FormUrlEncodedContent(form), ct);
        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(ct)
                   ?? throw new EntraTokenException("invalid_response", "Empty response from Entra");

        if (!response.IsSuccessStatusCode || body.AccessToken is null)
            throw new EntraTokenException(body.Error ?? "invalid_response", body.ErrorDescription);

        return new EntraTokens(
            body.AccessToken,
            body.RefreshToken,
            time.GetUtcNow().AddSeconds(Math.Max(60, body.ExpiresIn ?? 3600)),
            body.IdToken);
    }

    /// <summary>
    /// Reads the id_token claims. The signature is not validated because the token came straight
    /// from Entra's token endpoint over TLS (OpenID Connect Core 3.1.3.7).
    /// </summary>
    public static UserInfo ReadUser(string? idToken)
    {
        var parts = idToken?.Split('.');
        if (parts is not { Length: 3 })
            throw new EntraTokenException("invalid_id_token", "Entra did not return an id_token");

        using var doc = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1]));
        var root = doc.RootElement;
        string? Get(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        var oid = Get("oid") ?? Get("sub") ?? throw new EntraTokenException("invalid_id_token", "id_token without oid");
        return new UserInfo(oid, Get("tid"), Get("preferred_username") ?? Get("email") ?? Get("upn"), Get("name"));
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
        [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
        [JsonPropertyName("id_token")] public string? IdToken { get; set; }
        [JsonPropertyName("expires_in")] public int? ExpiresIn { get; set; }
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("error_description")] public string? ErrorDescription { get; set; }
    }
}
