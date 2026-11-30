using System.Text.Json;

namespace PlaceContext.Application.CodeSync;
public sealed record SdkInvocation(Guid Id, Guid Lease, string Function, JsonElement Input, DateTimeOffset Deadline);
