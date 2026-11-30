namespace PlaceContext.Application.CodeSync;
public sealed record CodeWorkflowStep(string Type, string? Job = null, string? Instructions = null, string? ResponseField = null, string ResponseType = "text", string AgentProvider = "automatic", Guid? ConnectionId = null, string? Model = null, Guid? AgentId = null, string? When = null);
