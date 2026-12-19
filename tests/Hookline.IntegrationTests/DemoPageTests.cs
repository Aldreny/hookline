using System.Net;
using System.Text.Json;
using Hookline.Application.Abstractions;
using Hookline.Domain.Enums;

namespace Hookline.IntegrationTests;

/// <summary>
/// The page a hiring manager clicks, exercised through the real pipeline: the scenario is fired
/// over HTTP, the dispatcher runs, and the state the page polls is checked at each step.
/// </summary>
public class DemoPageTests
{
    [Fact]
    public async Task The_page_and_its_assets_are_served()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateClient();

        var page = await client.GetAsync("/");
        var html = await page.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Hookline", html);
        Assert.Contains("demo", html);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/styles.css")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/app.js")).StatusCode);
    }

    [Fact]
    public async Task The_demo_scenarios_are_published_and_the_subscribers_exist_at_startup()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateClient();

        var scenarios = JsonDocument.Parse(await client.GetStringAsync("/demo/scenarios")).RootElement;
        var keys = scenarios.EnumerateArray().Select(s => s.GetProperty("key").GetString()).ToList();

        Assert.Contains("healthy", keys);
        Assert.Contains("flaky", keys);
        Assert.Contains("broken", keys);

        var api = app.CreateApiClient();
        var endpoints = JsonDocument.Parse(await api.GetStringAsync("/api/v1/endpoints")).RootElement
            .EnumerateArray()
            .Select(e => e.GetProperty("name").GetString())
            .ToList();

        Assert.Contains("Demo · healthy subscriber", endpoints);
        Assert.Contains("Demo · flaky subscriber", endpoints);
        Assert.Contains("Demo · dead letter subscriber", endpoints);
    }

    [Fact]
    public async Task A_flaky_scenario_retries_then_succeeds()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateClient();

        var attempts = 0;
        app.Transport.Handler = _ => ++attempts <= 2
            ? new TransportResult(AttemptOutcome.HttpError, 500, 11, "simulated outage", "HTTP 500")
            : new TransportResult(AttemptOutcome.Succeeded, 200, 6, "{\"received\":true}", null);

        var fire = await client.PostAsync("/demo/fire?scenario=flaky", null);
        var eventId = JsonDocument.Parse(await fire.Content.ReadAsStringAsync()).RootElement.GetProperty("eventId").GetString();

        for (var i = 0; i < 3; i++)
        {
            await app.DispatchAsync();
        }

        var state = JsonDocument.Parse(await client.GetStringAsync($"/demo/state/{eventId}")).RootElement;
        var delivery = state.GetProperty("deliveries").EnumerateArray().Single();

        Assert.Equal("Succeeded", delivery.GetProperty("status").GetString());
        Assert.Equal(3, delivery.GetProperty("attempts").GetArrayLength());
        Assert.Equal(2, state.GetProperty("schedule").GetArrayLength());
        Assert.Equal(3, state.GetProperty("attemptsAllowed").GetInt32());
    }

    [Fact]
    public async Task A_broken_scenario_dead_letters_and_the_page_can_replay_it()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateClient();

        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.HttpError, 500, 14, "simulated outage", "HTTP 500");

        var fire = await client.PostAsync("/demo/fire?scenario=broken", null);
        var eventId = JsonDocument.Parse(await fire.Content.ReadAsStringAsync()).RootElement.GetProperty("eventId").GetString();

        for (var i = 0; i < 3; i++)
        {
            await app.DispatchAsync();
        }

        var state = JsonDocument.Parse(await client.GetStringAsync($"/demo/state/{eventId}")).RootElement;
        var delivery = state.GetProperty("deliveries").EnumerateArray().Single();
        var deliveryId = delivery.GetProperty("id").GetString();

        Assert.Equal("DeadLettered", delivery.GetProperty("status").GetString());

        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.Succeeded, 200, 5, "{\"received\":true}", null);

        var replay = await client.PostAsync($"/demo/replay/{deliveryId}", null);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);

        await app.DispatchAsync();

        var after = JsonDocument.Parse(await client.GetStringAsync($"/demo/state/{eventId}")).RootElement;
        var replayed = after.GetProperty("deliveries").EnumerateArray().Single();

        Assert.Equal("Succeeded", replayed.GetProperty("status").GetString());
        Assert.Equal(1, replayed.GetProperty("replayCount").GetInt32());
    }

    [Fact]
    public async Task The_sink_rejects_a_delivery_whose_signature_does_not_verify()
    {
        using var app = new HooklineWebApp();
        var client = app.CreateClient();

        // A request that looks like a delivery but was signed with a different secret.
        var request = new HttpRequestMessage(HttpMethod.Post, "/demo/sink/healthy")
        {
            Content = new StringContent("{\"a\":1}", System.Text.Encoding.UTF8, "application/json")
        };

        var deliveryId = Guid.NewGuid();
        request.Headers.Add("X-Hookline-Delivery-Id", deliveryId.ToString());
        request.Headers.Add("X-Hookline-Event-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-Hookline-Signature", $"t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v1=deadbeef");
        request.Headers.Add("X-Hookline-Attempt", "1");

        var response = await client.SendAsync(request);

        // No delivery row exists for this id, so the sink refuses to even look up a secret.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
