using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace PfTodoMcp.Auth;

/// <summary>
/// Encrypts and signs the server's OAuth artifacts. Each type uses a different "purpose",
/// so a refresh token never works as an access token or the other way around.
/// </summary>
internal sealed class TokenProtector(IDataProtectionProvider provider, TimeProvider time)
{
    private const string Root = "PfTodoMcp.OAuth.v1";

    public static class Purposes
    {
        public const string Client = "client";
        public const string State = "state";
        public const string Code = "code";
        public const string AccessToken = "access_token";
        public const string RefreshToken = "refresh_token";
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public DateTimeOffset Now => time.GetUtcNow();

    public string Protect<T>(string purpose, T payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        var protectedBytes = provider.CreateProtector(Root, purpose).Protect(bytes);
        return WebEncoders.Base64UrlEncode(protectedBytes);
    }

    /// <summary>Returns null if the value is invalid, was tampered with or is of another type.</summary>
    public T? Unprotect<T>(string purpose, string? value) where T : class
    {
        if (string.IsNullOrEmpty(value) || value.Length > 16_384)
            return null;
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(value);
            var plain = provider.CreateProtector(Root, purpose).Unprotect(bytes);
            return JsonSerializer.Deserialize<T>(plain, Json);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    public static string RandomId(int bytes = 32) =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(bytes));
}
