namespace PlaceContext.Sdk;

[AttributeUsage(AttributeTargets.Class)]
public sealed class WorkflowAttribute(string key) : Attribute
{
    public string Key { get; } = key;
    public string? Name { get; set; }
    public string? Description { get; set; }
}
