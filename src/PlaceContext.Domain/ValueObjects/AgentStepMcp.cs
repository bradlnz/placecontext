namespace PlaceContext.Domain.ValueObjects;

/// <summary>Restricts an agent task to named tools on one preconfigured MCP connection.</summary>
public sealed class AgentStepMcp
{
	// A distinct persisted action type prevents older runtimes silently dropping the restriction.
	public const string PersistedActionType = "restrictedMcpAgentTask";

	public AgentStepMcp(Guid connectionId, IReadOnlyList<string> tools)
	{
		if (connectionId == Guid.Empty)
			throw new ArgumentException("Choose a configured MCP connection.", nameof(connectionId));
		if (tools is null || tools.Count is < 1 or > 32
			|| tools.Any(tool => string.IsNullOrWhiteSpace(tool) || tool.Length > 200
				|| tool.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')))
			|| tools.Distinct(StringComparer.Ordinal).Count() != tools.Count)
			throw new ArgumentException("Provide 1–32 distinct literal MCP tool names.", nameof(tools));
		ConnectionId = connectionId;
		Tools = Array.AsReadOnly(tools.ToArray());
	}

	public Guid ConnectionId { get; }
	public IReadOnlyList<string> Tools { get; }
	public bool Allows(string tool) => Tools.Contains(tool, StringComparer.Ordinal);
}
