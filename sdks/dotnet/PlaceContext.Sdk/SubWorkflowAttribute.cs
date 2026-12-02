namespace PlaceContext.Sdk;

[AttributeUsage(AttributeTargets.Method)]
public sealed class SubWorkflowAttribute(string key, string childWorkflow) : Attribute
{
	public string Key { get; } = key;
	public string ChildWorkflow { get; } = childWorkflow;
}
