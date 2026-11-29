namespace Oscar.Sla.Infrastructure.Entities;

public sealed class StoredRequestEntity
{
    public string Key { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public Guid JobId { get; set; }
    public string Response { get; set; } = "";
    public string? AssigneeId { get; set; }
}
