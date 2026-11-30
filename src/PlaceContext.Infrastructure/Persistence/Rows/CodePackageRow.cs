namespace PlaceContext.Infrastructure.Persistence;

public sealed class CodePackageRow : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public string EntriesJson { get; set; } = "[]";
}
