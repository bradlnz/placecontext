using PlaceContext.Application.CodeSync;

namespace PlaceContext.Host.Api;

public sealed record SyncCodeRequest(int Version, string Package,
	IReadOnlyList<CodeJobDefinition> Jobs, IReadOnlyList<CodeWorkflowDefinition> Workflows,
	IReadOnlyList<CodeQueueDefinition>? Queues = null, IReadOnlyList<CodeAgentDefinition>? Agents = null);
