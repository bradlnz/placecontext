namespace PlaceContext.Sdk;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class StepAttribute : Attribute
{
    public StepAttribute(int order) { Order = order; }
    public StepAttribute(string key) { Key = key ?? throw new ArgumentNullException(nameof(key)); }

    public int Order { get; }
    public string? Key { get; }
    public string? When { get; set; }
    public string? NextStep { get; set; }
    public string? ElseStep { get; set; }
	public int DelaySeconds { get; set; }
	public int ResponseTimeoutSeconds { get; set; }
	public string? OnTimeoutStep { get; set; }
}
