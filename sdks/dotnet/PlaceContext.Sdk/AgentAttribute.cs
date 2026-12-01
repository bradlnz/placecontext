namespace PlaceContext.Sdk;

/// <summary>Declares a project agent profile. No capability is inherited from its parent.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AgentAttribute(string key) : Attribute
{
	public string Key { get; } = key;
	public string? Name { get; set; }
	public string Instructions { get; set; } = "";
	public string? ModelConnectionId { get; set; }
	public string? Model { get; set; }
	public string WorkflowAccess { get; set; } = "none";
	public string TableAccess { get; set; } = "none";
	public string SourceAccess { get; set; } = "none";
	public string ArtifactAccess { get; set; } = "none";
	public string[] WorkflowKeys { get; set; } = [];
	public string[] McpConnectionIds { get; set; } = [];
	public string[] SourceCapabilities { get; set; } = [];
}

/// <summary>Points a child profile at another agent key declared in its package.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ParentAgentAttribute(string key) : Attribute
{
	public string Key { get; } = key;
}

/// <summary>Declares the inverse parent relationship on a parent profile.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ChildAgentAttribute(string key) : Attribute
{
	public string Key { get; } = key;
}
