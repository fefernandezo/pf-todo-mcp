using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace PfTodoMcp.Auth;

internal static class Pkce
{
    public static string CreateVerifier() => TokenProtector.RandomId(32);

    public static string ChallengeS256(string verifier) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>RFC 7636: verifier of 43 to 128 "unreserved" characters.</summary>
    public static bool IsValidVerifier(string? verifier) =>
        verifier is { Length: >= 43 and <= 128 } &&
        verifier.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~');

    public static bool Verify(string? verifier, string challenge)
    {
        if (!IsValidVerifier(verifier))
            return false;
        var computed = Encoding.ASCII.GetBytes(ChallengeS256(verifier!));
        return CryptographicOperations.FixedTimeEquals(computed, Encoding.ASCII.GetBytes(challenge));
    }
}
