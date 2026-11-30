using System.Text.Json;

namespace PlaceContext.Host.Api;

public sealed record SdkWorkerRequest(string? Package = null, Guid Id = default, Guid Lease = default,
    JsonElement Output = default, string? Error = null);
