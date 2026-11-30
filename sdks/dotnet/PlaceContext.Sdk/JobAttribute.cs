namespace PlaceContext.Sdk;

[AttributeUsage(AttributeTargets.Method)]
public sealed class JobAttribute(string key) : Attribute
{
    public string Key { get; } = key;
    public string? Name { get; set; }
    public string? Description { get; set; }
}
