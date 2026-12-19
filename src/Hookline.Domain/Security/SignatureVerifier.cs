using System.Security.Cryptography;
using System.Text;

namespace Hookline.Domain.Security;

/// <summary>
/// The receiving side of the scheme. The demo app's own sink uses this exact class, which is
/// the strongest proof that the documented algorithm is the one being sent.
/// </summary>
public static class SignatureVerifier
{
    public static bool Verify(
        string secret,
        string header,
        Guid eventId,
        string body,
        DateTimeOffset now,
        TimeSpan tolerance,
        out string reason)
    {
        reason = string.Empty;

        if (string.IsNullOrWhiteSpace(header))
        {
            reason = "missing signature header";
            return false;
        }

        long? timestamp = null;
        var candidates = new List<string>();

        foreach (var part in header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var name = part[..separator];
            var value = part[(separator + 1)..];

            if (name == "t" && long.TryParse(value, out var parsed))
            {
                timestamp = parsed;
            }
            else if (name == WebhookSigner.SchemeVersion && value.Length > 0)
            {
                candidates.Add(value);
            }
        }

        if (timestamp is null)
        {
            reason = "missing timestamp";
            return false;
        }

        if (candidates.Count == 0)
        {
            reason = "no v1 signature present";
            return false;
        }

        var age = now - DateTimeOffset.FromUnixTimeSeconds(timestamp.Value);
        if (age.Duration() > tolerance)
        {
            reason = $"timestamp outside tolerance ({age.TotalSeconds:F0}s)";
            return false;
        }

        var expected = WebhookSigner.Compute(eventId, timestamp.Value, body, secret);
        var expectedBytes = Encoding.ASCII.GetBytes(expected);

        foreach (var candidate in candidates)
        {
            var candidateBytes = Encoding.ASCII.GetBytes(candidate.ToLowerInvariant());
            if (candidateBytes.Length == expectedBytes.Length &&
                CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes))
            {
                reason = "ok";
                return true;
            }
        }

        reason = "no v1 signature matched";
        return false;
    }
}
