using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Dtos;

public sealed record ChainActionManifest(
    string Type,
    string? Recipient = null,
    string? RecipientName = null,
    string? Subject = null,
    string? Body = null,
    string? AttachmentPath = null,
    string? Instructions = null,
    string? ResponseField = null,
    string? ResponseType = null,
    string? ImageProfile = null,
    string? Command = null,
    string? OutputField = null,
    int MemoryMb = 1024,
    int Cpus = 1,
    int TimeoutSeconds = 300,
    bool AllowNetwork = false,
    string? AgentProvider = null, bool PauseForLogin = false, string? UntilCondition = null, int MaxAttempts = 3, Guid? ConnectionId = null, string? Model = null, string? InputField = null, IReadOnlyList<ScoreCriterion>? Criteria = null, double PassScore = 90, double MinimumConfidence = 0.8, bool StopOnFailure = true, string? Sql = null, Guid? AgentId = null, string? Dockerfile = null, string? ContextField = null, string? Image = null, string? ImageField = null, IReadOnlyList<string>? ContainerCommand = null, int? Port = null, Guid? WorkflowId = null, string? WorkflowName = null, IReadOnlyList<ConditionalWorkflowBranch>? Branches = null,
	int? ResponseTimeoutSeconds = null, string? OnTimeoutStep = null, AgentStepMcp? Mcp = null)
{
	internal const string TimedHumanInput = "timedHumanInput";
	internal const string TimedAgentInput = "timedAgentInput";
}
