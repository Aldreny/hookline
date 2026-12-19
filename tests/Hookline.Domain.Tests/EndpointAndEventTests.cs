using Hookline.Domain.Common;
using Hookline.Domain.Entities;
using Hookline.Domain.Events;

namespace Hookline.Domain.Tests;

public class EndpointAndEventTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("*", "order.paid", true)]
    [InlineData("order.paid", "order.paid", true)]
    [InlineData("order.paid", "order.refunded", false)]
    [InlineData("order.*", "order.paid", true)]
    [InlineData("order.*", "invoice.paid", false)]
    [InlineData("order.paid, invoice.paid", "invoice.paid", true)]
    [InlineData("order.paid, invoice.paid", "user.created", false)]
    public void Subscription_patterns_match_as_documented(string patterns, string eventType, bool expected)
    {
        Assert.Equal(expected, EventTypeMatcher.Matches(patterns, eventType));
    }

    [Fact]
    public void Rotation_keeps_the_previous_secret_usable_until_the_window_closes()
    {
        var endpoint = WebhookEndpoint.Create("Shop", "https://example.com/hook", "*", "cipher-1", 5, Now);

        endpoint.RotateSecret("cipher-2", Now);

        Assert.Equal("cipher-2", endpoint.SecretCipher);
        Assert.Equal("cipher-1", endpoint.PreviousSecretCipher);
        Assert.True(endpoint.IsPreviousSecretUsable(Now.AddHours(23)));
        Assert.False(endpoint.IsPreviousSecretUsable(Now.AddHours(25)));
    }

    [Fact]
    public void Expired_previous_secret_is_cleared_once()
    {
        var endpoint = WebhookEndpoint.Create("Shop", "https://example.com/hook", "*", "cipher-1", 5, Now);
        endpoint.RotateSecret("cipher-2", Now);

        Assert.False(endpoint.ClearExpiredPreviousSecret(Now.AddHours(1)));
        Assert.True(endpoint.ClearExpiredPreviousSecret(Now.AddHours(25)));
        Assert.Null(endpoint.PreviousSecretCipher);
        Assert.False(endpoint.ClearExpiredPreviousSecret(Now.AddHours(26)));
    }

    [Fact]
    public void Inactive_endpoint_does_not_subscribe()
    {
        var endpoint = WebhookEndpoint.Create("Shop", "https://example.com/hook", "*", "cipher-1", 5, Now);
        endpoint.SetActive(false, Now);

        Assert.False(endpoint.SubscribesTo("order.paid"));
    }

    [Fact]
    public void Endpoint_rejects_a_relative_url()
    {
        Assert.Throws<ValidationException>(() =>
            WebhookEndpoint.Create("Shop", "/hooks/orders", "*", "cipher", 5, Now));
    }

    [Fact]
    public void Event_requires_an_idempotency_key()
    {
        Assert.Throws<ValidationException>(() => WebhookEvent.Create("order.paid", "{}", "  ", Now));
    }

    [Fact]
    public void Event_rejects_an_invalid_type()
    {
        Assert.Throws<ValidationException>(() => WebhookEvent.Create("order paid!", "{}", "key-1", Now));
    }
}
