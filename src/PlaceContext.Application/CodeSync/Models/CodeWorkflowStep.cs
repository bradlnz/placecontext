using System.Text.Json.Serialization;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.CodeSync;
public sealed record CodeWorkflowStep(string Type, string? Job = null, string? Instructions = null, string? ResponseField = null, string ResponseType = "text", string AgentProvider = "automatic", Guid? ConnectionId = null, string? Model = null, Guid? AgentId = null, string? When = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NextStep = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ElseStep = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DelaySeconds = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ResponseTimeoutSeconds = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OnTimeoutStep = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentStepMcp? Mcp = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AgentKey = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildWorkflow = null);
