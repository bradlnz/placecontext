namespace PlaceContext.Host.Api;

/// <summary>A project-scoped, allowlisted view, not a complete or importable backup.</summary>
public sealed record ProjectDefinitionInventory(
	string ApiVersion, string Kind, ProjectInventoryIdentity Project, IReadOnlyList<ProjectInventoryJob> Jobs,
	IReadOnlyList<ProjectInventoryWorkflow> Workflows);

public sealed record ProjectInventoryIdentity(Guid Id, string Path, string Name);
public sealed record ProjectInventoryJob(Guid Id, string Name, string MapSourceKind, string? ReduceSourceKind,
	int ConcurrencyLimit, bool AllowNetworkEgress, bool AllowApiInvocation, int RetryCount, int RetryDelaySeconds);
public sealed record ProjectInventoryWorkflow(Guid Id, string Name, IReadOnlyList<ProjectInventoryStage> Stages);
public sealed record ProjectInventoryStage(
	IReadOnlyList<Guid> JobIds, string? Key, string? NextStep, string? ElseStep,
	string? GateKind, double? DelaySeconds, string? ActionKind,
	IReadOnlyList<Guid>? ReferencedWorkflows, IReadOnlyList<ProjectInventoryStage>? ElseStages);
