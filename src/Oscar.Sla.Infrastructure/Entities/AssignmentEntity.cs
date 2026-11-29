namespace Oscar.Sla.Infrastructure.Entities;

public sealed class AssignmentEntity
{
    public Guid JobId { get; set; }
    public string AssigneeId { get; set; } = "";
}
