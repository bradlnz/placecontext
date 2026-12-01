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
}
