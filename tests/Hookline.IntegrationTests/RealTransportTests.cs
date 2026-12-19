using System.Text;
using Hookline.Application.Abstractions;
using Hookline.Domain.Enums;
using Hookline.Domain.Security;
using Hookline.Infrastructure.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hookline.IntegrationTests;

/// <summary>
/// One test that goes over a real socket: the production HttpDeliveryTransport posts to a real
/// Kestrel listener, and the listener verifies the signature with the documented scheme. This is
/// the piece a stub cannot prove.
/// </summary>
public class RealTransportTests
{
    private sealed record Received(string Body, string Signature, string EventId, string DeliveryId, string Attempt);

    [Fact]
    public async Task The_transport_delivers_a_signature_a_real_receiver_can_verify()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var app = builder.Build();
        Received? received = null;

        app.MapPost("/receive", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            received = new Received(
                body,
                context.Request.Headers[WebhookSigner.SignatureHeader].ToString(),
                context.Request.Headers[WebhookSigner.EventIdHeader].ToString(),
                context.Request.Headers[WebhookSigner.DeliveryIdHeader].ToString(),
                context.Request.Headers[WebhookSigner.AttemptHeader].ToString());

            return Results.Ok(new { ok = true });
        });

        await app.StartAsync();

        try
        {
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.First();

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var transport = new HttpDeliveryTransport(http);

            var eventId = Guid.NewGuid();
            var deliveryId = Guid.NewGuid();
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            const string body = "{\"orderId\":\"A-1\",\"amount\":4900}";
            const string secret = "whsec_receiver_test";
            var signature = WebhookSigner.BuildHeader(eventId, timestamp, body, secret);

            var result = await transport.SendAsync(
                new TransportRequest(address + "/receive", body, eventId, "order.paid", deliveryId, 1, timestamp, signature),
                CancellationToken.None);

            Assert.True(result.IsSuccess, result.Error);
            Assert.Equal(200, result.StatusCode);
            Assert.NotNull(received);
            Assert.Equal(body, received!.Body);
            Assert.Equal(eventId.ToString(), received.EventId);
            Assert.Equal(deliveryId.ToString(), received.DeliveryId);
            Assert.Equal("1", received.Attempt);
            Assert.True(
                SignatureVerifier.Verify(secret, received.Signature, eventId, received.Body, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5), out var reason),
                reason);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_5xx_response_is_recorded_as_an_http_error_not_an_exception()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var app = builder.Build();
        app.MapPost("/receive", () => Results.StatusCode(503));
        await app.StartAsync();

        try
        {
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.First();

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var transport = new HttpDeliveryTransport(http);

            var result = await transport.SendAsync(
                new TransportRequest(address + "/receive", "{}", Guid.NewGuid(), "t", Guid.NewGuid(), 1, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "t=1,v1=x"),
                CancellationToken.None);

            Assert.False(result.IsSuccess);
            Assert.Equal(AttemptOutcome.HttpError, result.Outcome);
            Assert.Equal(503, result.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task An_unreachable_subscriber_becomes_a_network_error()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var transport = new HttpDeliveryTransport(http);

        var result = await transport.SendAsync(
            new TransportRequest("http://127.0.0.1:1/hook", "{}", Guid.NewGuid(), "t", Guid.NewGuid(), 1, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "t=1,v1=x"),
            CancellationToken.None);

        Assert.Equal(AttemptOutcome.NetworkError, result.Outcome);
        Assert.NotNull(result.Error);
    }
}
