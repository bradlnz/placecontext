namespace PlaceContext.Sdk;

[AttributeUsage(AttributeTargets.Method)]
public sealed class AgentTaskAttribute(string key, string instructions, string responseField, string connectionId, string model) : Attribute
{
    public string Key { get; } = key;
    public string Instructions { get; } = instructions;
    public string ResponseField { get; } = responseField;
    public string ConnectionId { get; } = connectionId;
    public string Model { get; } = model;
    public string? AgentId { get; set; }
	public string? AgentKey { get; set; }

	/// <summary>Optional project MCP connection; distinct from the task's model connection.</summary>
	public string? McpConnectionId { get; set; }

	/// <summary>Exact MCP tool names the task may request on the assigned connection.</summary>
	public string[]? McpTools { get; set; }
}
