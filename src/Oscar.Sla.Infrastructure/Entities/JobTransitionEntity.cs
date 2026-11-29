using Oscar.Sla.Core;

namespace Oscar.Sla.Infrastructure.Entities;

public sealed class JobTransitionEntity
{
    public Guid JobId { get; set; }
    public int Sequence { get; set; }
    public JobState FromState { get; set; }
    public JobState ToState { get; set; }
}
