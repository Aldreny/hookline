using System.Security.Cryptography;
using System.Text;

namespace Hookline.Domain.Security;

/// <summary>
/// The signing scheme, in one place so the docs, the sender and the verifier cannot drift.
///
///   signed content = "{eventId}.{unixTimestamp}.{rawBody}"
///   v1             = hex(HMAC-SHA256(secret, signed content))
///   header         = "t={unixTimestamp},v1={v1}[,v1={v1 from the previous secret}]"
///
/// Binding the event id into the signature means a signature cannot be lifted from one
/// event and replayed against another; binding the timestamp means an old signature stops
/// working once the receiver's tolerance window has passed.
/// </summary>
public static class WebhookSigner
{
    public const string SignatureHeader = "X-Hookline-Signature";
    public const string TimestampHeader = "X-Hookline-Timestamp";
    public const string EventIdHeader = "X-Hookline-Event-Id";
    public const string DeliveryIdHeader = "X-Hookline-Delivery-Id";
    public const string AttemptHeader = "X-Hookline-Attempt";
    public const string EventTypeHeader = "X-Hookline-Event-Type";

    public const string SchemeVersion = "v1";

    public static string SignedContent(Guid eventId, long unixTimestamp, string body) =>
        $"{eventId}.{unixTimestamp}.{body}";

    public static string Compute(Guid eventId, long unixTimestamp, string body, string secret)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var payload = Encoding.UTF8.GetBytes(SignedContent(eventId, unixTimestamp, body));
        using var hmac = new HMACSHA256(key);
        return Convert.ToHexString(hmac.ComputeHash(payload)).ToLowerInvariant();
    }

    /// <summary>
    /// Builds the header value. During a rotation window the current and the previous
    /// secret both sign, so a subscriber still checking the old secret keeps working.
    /// </summary>
    public static string BuildHeader(Guid eventId, long unixTimestamp, string body, string currentSecret, string? previousSecret = null)
    {
        var builder = new StringBuilder();
        builder.Append("t=").Append(unixTimestamp);
        builder.Append(',').Append(SchemeVersion).Append('=').Append(Compute(eventId, unixTimestamp, body, currentSecret));

        if (!string.IsNullOrEmpty(previousSecret))
        {
            builder.Append(',').Append(SchemeVersion).Append('=').Append(Compute(eventId, unixTimestamp, body, previousSecret));
        }

        return builder.ToString();
    }
}
