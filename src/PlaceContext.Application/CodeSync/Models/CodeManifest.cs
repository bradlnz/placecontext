using System.Text.Json.Serialization;

namespace PlaceContext.Application.CodeSync;
public sealed record CodeManifest(int Version, string Package, IReadOnlyList<CodeJobDefinition> Jobs, IReadOnlyList<CodeWorkflowDefinition> Workflows,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CodeQueueDefinition>? Queues = null,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CodeAgentDefinition>? Agents = null);
