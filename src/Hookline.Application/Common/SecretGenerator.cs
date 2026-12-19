using System.Security.Cryptography;

namespace Hookline.Application.Common;

/// <summary>
/// Signing secrets look like "whsec_" plus 32 random bytes in base64url. The prefix makes a
/// leaked secret easy to spot in a log or a repository scan.
/// </summary>
public static class SecretGenerator
{
    public const string Prefix = "whsec_";

    public static string NewSecret()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Prefix + Base64Url(bytes);
    }

    private static string Base64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
