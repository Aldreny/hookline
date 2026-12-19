using System.Security.Cryptography;
using System.Text;

namespace Hookline.Api.Infrastructure;

/// <summary>
/// Management API key. Empty configuration means the API is open, which is only useful locally;
/// the deployed instance sets a key so the demo cannot be used as a free webhook relay.
/// </summary>
public sealed class ApiKeyFilter : IEndpointFilter
{
    public const string HeaderName = "X-Api-Key";

    private readonly byte[]? _expected;

    public ApiKeyFilter(IConfiguration configuration)
    {
        var key = configuration["Api:Key"];
        _expected = string.IsNullOrWhiteSpace(key) ? null : Encoding.UTF8.GetBytes(key);
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (_expected is null)
        {
            return await next(context);
        }

        var provided = context.HttpContext.Request.Headers[HeaderName].ToString();
        var providedBytes = Encoding.UTF8.GetBytes(provided);

        if (providedBytes.Length != _expected.Length || !CryptographicOperations.FixedTimeEquals(providedBytes, _expected))
        {
            return Results.Json(
                new { error = "A valid X-Api-Key header is required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        return await next(context);
    }
}
