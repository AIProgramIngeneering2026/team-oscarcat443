using Oscar.Sla.Core;

namespace Oscar.Sla.Infrastructure.Entities;

public sealed class JobEntity
{
    public Guid Id { get; set; }
    public JobState State { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string Priority { get; set; } = "";
    public string? Service { get; set; }
    public string? SourceEventId { get; set; }
    public string? Resolution { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset ReactionDueAt { get; set; }
    public DateTimeOffset ResolutionDueAt { get; set; }
    public string? CreationCorrelationId { get; set; }
}
