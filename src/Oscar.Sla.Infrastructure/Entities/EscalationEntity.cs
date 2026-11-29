namespace Oscar.Sla.Infrastructure.Entities;

public sealed class EscalationEntity
{
    public Guid JobId { get; set; }
    public string Reason { get; set; } = "";
    public Guid EscalationId { get; set; }
}
