namespace Oscar.Sla.Infrastructure.Entities;

public sealed class JobEventEntity
{
    public Guid JobId { get; set; }
    public int Sequence { get; set; }
    public string Kind { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string? Previous { get; set; }
    public string? Current { get; set; }
}
