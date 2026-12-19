using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hookline.Application.Abstractions;
using Hookline.Domain.Enums;
using Hookline.Domain.Security;

namespace Hookline.IntegrationTests;

public class ApiTests
{
    private static HttpRequestMessage EventRequest(string type, string idempotencyKey, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/events")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        request.Headers.Add("X-Event-Type", type);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return request;
    }

    [Fact]
    public async Task The_management_api_requires_its_key()
    {
        using var app = new HooklineWebApp();
        var anonymous = app.CreateClient();

        var response = await anonymous.GetAsync("/api/v1/events");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_returns_201_then_200_for_a_producer_retry()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateApiClient();

        var first = await client.SendAsync(EventRequest("order.paid", "key-1", "{\"orderId\":\"A-1\"}"));
        var second = await client.SendAsync(EventRequest("order.paid", "key-1", "{\"orderId\":\"A-1\"}"));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var firstBody = JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement;
        var secondBody = JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement;

        Assert.False(firstBody.GetProperty("duplicate").GetBoolean());
        Assert.True(secondBody.GetProperty("duplicate").GetBoolean());
        Assert.Equal(
            firstBody.GetProperty("event").GetProperty("id").GetString(),
            secondBody.GetProperty("event").GetProperty("id").GetString());
    }

    [Fact]
    public async Task Ingest_without_an_idempotency_key_is_a_400()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateApiClient();

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/events")
        {
            Content = new StringContent("{\"a\":1}", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Event-Type", "order.paid");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_endpoint_secret_is_returned_once_and_never_listed()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateApiClient();

        var created = await client.PostAsJsonAsync("/api/v1/endpoints", new
        {
            name = "Shop",
            url = "https://shop.example/hook",
            eventTypes = "order.*"
        });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement;
        var secret = body.GetProperty("secret").GetString();
        Assert.StartsWith("whsec_", secret);

        var list = await client.GetStringAsync("/api/v1/endpoints");
        Assert.DoesNotContain(secret!, list);
        Assert.Contains("whsec_", list);
    }

    [Fact]
    public async Task A_delivery_is_signed_verified_and_logged_through_the_real_pipeline()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateApiClient();

        var created = await client.PostAsJsonAsync("/api/v1/endpoints", new
        {
            name = "Shop",
            url = "https://shop.example/hook",
            eventTypes = "*"
        });
        var secret = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("secret").GetString()!;

        var ingest = await client.SendAsync(EventRequest("order.paid", "pipeline-1", "{\"orderId\":\"A-1\",\"amount\":4900}"));
        Assert.Equal(HttpStatusCode.Created, ingest.StatusCode);

        Assert.Equal(1, await app.DispatchAsync());

        var sent = Assert.Single(app.Transport.Requests);
        Assert.True(
            SignatureVerifier.Verify(secret, sent.SignatureHeader, sent.EventId, sent.Body, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5), out var reason),
            reason);

        var deliveries = JsonDocument.Parse(await client.GetStringAsync("/api/v1/deliveries")).RootElement;
        var delivery = deliveries.EnumerateArray().First();

        Assert.Equal("Succeeded", delivery.GetProperty("status").GetString());
        Assert.Equal(1, delivery.GetProperty("attemptCount").GetInt32());

        var attempts = delivery.GetProperty("attempts").EnumerateArray().ToList();
        Assert.Single(attempts);
        Assert.Equal(200, attempts[0].GetProperty("statusCode").GetInt32());
        Assert.True(attempts[0].GetProperty("latencyMs").GetInt64() >= 0);
    }

    [Fact]
    public async Task A_delivery_that_keeps_failing_dead_letters_and_replays_over_http()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateApiClient();
        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.HttpError, 500, 12, "boom", "HTTP 500");

        await client.PostAsJsonAsync("/api/v1/endpoints", new
        {
            name = "Shop",
            url = "https://shop.example/hook",
            eventTypes = "*",
            maxAttempts = 2
        });

        await client.SendAsync(EventRequest("order.paid", "dead-letter-1", "{\"orderId\":\"A-1\"}"));

        await app.DispatchAsync();
        await app.DispatchAsync();

        var list = JsonDocument.Parse(await client.GetStringAsync("/api/v1/deliveries?status=DeadLettered")).RootElement;
        var delivery = list.EnumerateArray().Single();
        var deliveryId = delivery.GetProperty("id").GetString();

        Assert.Equal(2, delivery.GetProperty("attempts").GetArrayLength());

        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.Succeeded, 200, 5, "ok", null);

        var replay = await client.PostAsync($"/api/v1/deliveries/{deliveryId}/replay", null);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);

        await app.DispatchAsync();

        var after = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/deliveries/{deliveryId}")).RootElement;
        Assert.Equal("Succeeded", after.GetProperty("status").GetString());
        Assert.Equal(1, after.GetProperty("replayCount").GetInt32());
        Assert.Equal(3, after.GetProperty("attempts").GetArrayLength());
    }

    [Fact]
    public async Task Replaying_an_event_replays_its_dead_letters()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateApiClient();
        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.HttpError, 503, 8, "down", "HTTP 503");

        await client.PostAsJsonAsync("/api/v1/endpoints", new { name = "A", url = "https://a.example/hook", eventTypes = "*", maxAttempts = 1 });
        await client.PostAsJsonAsync("/api/v1/endpoints", new { name = "B", url = "https://b.example/hook", eventTypes = "*", maxAttempts = 1 });

        var ingest = await client.SendAsync(EventRequest("order.paid", "replay-event-1", "{\"orderId\":\"A-1\"}"));
        var eventId = JsonDocument.Parse(await ingest.Content.ReadAsStringAsync()).RootElement.GetProperty("event").GetProperty("id").GetString();

        await app.DispatchAsync();

        var replay = await client.PostAsync($"/api/v1/events/{eventId}/replay", null);
        var body = JsonDocument.Parse(await replay.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(2, body.GetProperty("replayed").GetInt32());
    }

    [Fact]
    public async Task Health_reports_the_database_and_the_queue()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateClient();

        var response = await client.GetAsync("/health");
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("healthy", body.GetProperty("status").GetString());
        Assert.Equal("ok", body.GetProperty("database").GetString());
        Assert.True(body.GetProperty("queue").TryGetProperty("pending", out _));
    }
}
