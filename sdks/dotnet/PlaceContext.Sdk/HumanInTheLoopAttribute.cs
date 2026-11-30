namespace PlaceContext.Sdk;

[AttributeUsage(AttributeTargets.Method)]
public sealed class HumanInTheLoopAttribute(string key, string instructions, string responseField) : Attribute
{
    public string Key { get; } = key;
    public string Instructions { get; } = instructions;
    public string ResponseField { get; } = responseField;
    public string ResponseType { get; set; } = "text";
}
