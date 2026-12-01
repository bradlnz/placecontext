namespace PlaceContext.Sdk;

[AttributeUsage(AttributeTargets.Method)]
public sealed class AgentInTheLoopAttribute(string key, string instructions, string responseField) : Attribute
{
    public string Key { get; } = key;
    public string Instructions { get; } = instructions;
    public string ResponseField { get; } = responseField;
    public string Provider { get; set; } = "automatic";
    public string? ConnectionId { get; set; }
    public string? Model { get; set; }
    public string? AgentId { get; set; }
	public string? AgentKey { get; set; }
}
