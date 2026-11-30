namespace PlaceContext.Sdk;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class StepAttribute(int order) : Attribute
{
    public int Order { get; } = order;
    public string? When { get; set; }
}
