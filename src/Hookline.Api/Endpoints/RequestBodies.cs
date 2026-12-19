namespace Hookline.Api.Endpoints;

public sealed record CreateEndpointBody(string Name, string Url, string EventTypes, int? MaxAttempts);

public sealed record UpdateEndpointBody(string Name, string Url, string EventTypes);
