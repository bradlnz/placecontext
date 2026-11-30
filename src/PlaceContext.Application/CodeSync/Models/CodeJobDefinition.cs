using System.Text.Json;
using PlaceContext.Application.Dtos;

namespace PlaceContext.Application.CodeSync;
public sealed record CodeJobDefinition(string Key, string Name, string? Description, IReadOnlyList<JobParameterDto> Parameters, JsonElement Defaults, int RetryCount = 0, int RetryDelaySeconds = 0);
