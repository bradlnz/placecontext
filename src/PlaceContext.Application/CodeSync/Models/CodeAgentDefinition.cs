using PlaceContext.Application.Build;

namespace PlaceContext.Application.CodeSync;

public sealed record CodeAgentDefinition(string Key, string Name, string Instructions = "", string? ParentKey = null,
	Guid? ModelConnectionId = null, string? Model = null, string WorkflowAccess = "none", string TableAccess = "none",
	string SourceAccess = "none", string ArtifactAccess = "none", IReadOnlyList<string>? WorkflowKeys = null,
	IReadOnlyList<Guid>? McpConnectionIds = null, IReadOnlyList<string>? SourceCapabilities = null)
{
	public const int ManifestVersion = 7;

	public DashboardAgentProfile ToProfile(Guid id, Guid? parentId, IEnumerable<Guid> workflows) => new()
	{
		Id = id,
		ParentAgentId = parentId,
		Name = Name?.Trim()!,
		Instructions = Instructions,
		ConnectionId = ModelConnectionId ?? Guid.Empty,
		Model = Model ?? "",
		WorkflowAccess = WorkflowAccess,
		DataAccess = "none",
		TableAccess = TableAccess,
		SourceAccess = SourceAccess,
		ArtifactAccess = ArtifactAccess,
		WorkflowIds = workflows.ToList(),
		McpConnectionIds = [.. McpConnectionIds ?? []],
		SourceCapabilities = [.. SourceCapabilities ?? []],
	};
}
