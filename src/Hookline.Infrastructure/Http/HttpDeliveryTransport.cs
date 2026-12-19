using System.Diagnostics;
using System.Net;
using System.Text;
using Hookline.Application.Abstractions;
using Hookline.Domain.Enums;
using Hookline.Domain.Security;

namespace Hookline.Infrastructure.Http;

/// <summary>
/// The real outbound call. Redirects are not followed: a 3xx from a subscriber is a
/// configuration problem, and following it would send the signature to a host the operator
/// never registered.
/// </summary>
public sealed class HttpDeliveryTransport : IDeliveryTransport
{
    private const int SnippetChars = 1024;

    private readonly HttpClient _http;

    public HttpDeliveryTransport(HttpClient http) => _http = http;

    public async Task<TransportResult> SendAsync(TransportRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, request.Url)
        {
            Content = new StringContent(request.Body, Encoding.UTF8, "application/json")
        };

        message.Headers.TryAddWithoutValidation(WebhookSigner.SignatureHeader, request.SignatureHeader);
        message.Headers.TryAddWithoutValidation(WebhookSigner.TimestampHeader, request.Timestamp.ToString());
        message.Headers.TryAddWithoutValidation(WebhookSigner.EventIdHeader, request.EventId.ToString());
        message.Headers.TryAddWithoutValidation(WebhookSigner.DeliveryIdHeader, request.DeliveryId.ToString());
        message.Headers.TryAddWithoutValidation(WebhookSigner.AttemptHeader, request.AttemptNumber.ToString());
        message.Headers.TryAddWithoutValidation(WebhookSigner.EventTypeHeader, request.EventType);

        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var snippet = await ReadSnippetAsync(response, cancellationToken);
            stopwatch.Stop();

            var success = response.IsSuccessStatusCode;
            return new TransportResult(
                success ? AttemptOutcome.Succeeded : AttemptOutcome.HttpError,
                (int)response.StatusCode,
                stopwatch.ElapsedMilliseconds,
                snippet,
                success ? null : $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd());
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new TransportResult(AttemptOutcome.Timeout, null, stopwatch.ElapsedMilliseconds, null, "the subscriber did not answer before the request timeout");
        }
        catch (HttpRequestException exception)
        {
            stopwatch.Stop();
            var reason = exception.HttpRequestError == HttpRequestError.ConnectionError
                ? "connection failed"
                : exception.Message;
            return new TransportResult(AttemptOutcome.NetworkError, null, stopwatch.ElapsedMilliseconds, null, reason);
        }
    }

    private static async Task<string?> ReadSnippetAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content is null)
        {
            return null;
        }

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[SnippetChars];
            var read = await stream.ReadAsync(buffer, cancellationToken);
            return read == 0 ? string.Empty : Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
