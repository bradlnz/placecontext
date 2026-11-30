using System.Text.Json;

namespace PlaceContext.Host.Api;

public sealed record InvokeCodePathRequest(string Package, string Path, JsonElement Input);
