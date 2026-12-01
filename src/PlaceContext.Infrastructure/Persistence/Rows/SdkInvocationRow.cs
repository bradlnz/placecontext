namespace PlaceContext.Infrastructure.Persistence;

public sealed class SdkInvocationRow : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ProjectId { get; set; }
    public string Package { get; set; } = "";
    public string Function { get; set; } = "";
    public string CorrelationId { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public string Input { get; set; } = "";
    public string? Output { get; set; }
    public string? Error { get; set; }
	public Guid? DataReaderUserId { get; set; }
    public Guid? Lease { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset Deadline { get; set; }
}
