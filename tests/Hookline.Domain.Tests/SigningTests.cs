using System.Security.Cryptography;
using System.Text;
using Hookline.Domain.Security;

namespace Hookline.Domain.Tests;

public class SigningTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private const string Secret = "whsec_test_secret";
    private const string Body = "{\"orderId\":\"A-1\",\"amount\":4900}";
    private const long Timestamp = 1_767_000_000;

    [Fact]
    public void Signature_matches_an_independent_hmac_computation()
    {
        // Recomputed here from the documented scheme, not by calling the production helper.
        var content = $"{EventId}.{Timestamp}.{Body}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(Secret));
        var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

        var actual = WebhookSigner.Compute(EventId, Timestamp, Body, Secret);

        Assert.Equal(expected, actual);
        Assert.Equal(64, actual.Length);
    }

    [Fact]
    public void Header_carries_the_timestamp_and_one_signature()
    {
        var header = WebhookSigner.BuildHeader(EventId, Timestamp, Body, Secret);

        Assert.Equal($"t={Timestamp},v1={WebhookSigner.Compute(EventId, Timestamp, Body, Secret)}", header);
    }

    [Fact]
    public void Header_carries_both_signatures_during_a_rotation_window()
    {
        var header = WebhookSigner.BuildHeader(EventId, Timestamp, Body, "whsec_new", "whsec_old");

        Assert.Contains($"v1={WebhookSigner.Compute(EventId, Timestamp, Body, "whsec_new")}", header);
        Assert.Contains($"v1={WebhookSigner.Compute(EventId, Timestamp, Body, "whsec_old")}", header);
        Assert.Equal(2, header.Split("v1=").Length - 1);
    }

    [Fact]
    public void Verifier_accepts_a_fresh_valid_signature()
    {
        var header = WebhookSigner.BuildHeader(EventId, Timestamp, Body, Secret);
        var now = DateTimeOffset.FromUnixTimeSeconds(Timestamp + 30);

        Assert.True(SignatureVerifier.Verify(Secret, header, EventId, Body, now, TimeSpan.FromMinutes(5), out var reason));
        Assert.Equal("ok", reason);
    }

    [Fact]
    public void Verifier_accepts_the_previous_secret_during_rotation()
    {
        var header = WebhookSigner.BuildHeader(EventId, Timestamp, Body, "whsec_new", "whsec_old");
        var now = DateTimeOffset.FromUnixTimeSeconds(Timestamp);

        Assert.True(SignatureVerifier.Verify("whsec_old", header, EventId, Body, now, TimeSpan.FromMinutes(5), out _));
        Assert.True(SignatureVerifier.Verify("whsec_new", header, EventId, Body, now, TimeSpan.FromMinutes(5), out _));
        Assert.False(SignatureVerifier.Verify("whsec_other", header, EventId, Body, now, TimeSpan.FromMinutes(5), out _));
    }

    [Fact]
    public void Verifier_rejects_a_replayed_timestamp_outside_the_tolerance()
    {
        var header = WebhookSigner.BuildHeader(EventId, Timestamp, Body, Secret);
        var now = DateTimeOffset.FromUnixTimeSeconds(Timestamp + 301);

        Assert.False(SignatureVerifier.Verify(Secret, header, EventId, Body, now, TimeSpan.FromMinutes(5), out var reason));
        Assert.Contains("tolerance", reason);
    }

    [Fact]
    public void Verifier_rejects_a_tampered_body()
    {
        var header = WebhookSigner.BuildHeader(EventId, Timestamp, Body, Secret);
        var now = DateTimeOffset.FromUnixTimeSeconds(Timestamp);

        Assert.False(SignatureVerifier.Verify(Secret, header, EventId, "{\"amount\":1}", now, TimeSpan.FromMinutes(5), out _));
    }

    [Fact]
    public void Verifier_rejects_a_signature_lifted_from_another_event()
    {
        var header = WebhookSigner.BuildHeader(EventId, Timestamp, Body, Secret);
        var now = DateTimeOffset.FromUnixTimeSeconds(Timestamp);

        Assert.False(SignatureVerifier.Verify(Secret, header, Guid.NewGuid(), Body, now, TimeSpan.FromMinutes(5), out _));
    }

    [Fact]
    public void Verifier_reports_a_missing_header()
    {
        Assert.False(SignatureVerifier.Verify(Secret, string.Empty, EventId, Body, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5), out var reason));
        Assert.Contains("missing", reason);
    }
}
