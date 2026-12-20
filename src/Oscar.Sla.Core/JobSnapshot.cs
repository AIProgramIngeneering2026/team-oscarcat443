namespace Oscar.Sla.Core;

public sealed record JobSnapshot(Guid Id, JobState State, JobDetails Details, string? Resolution, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset ReactionDueAt, DateTimeOffset ResolutionDueAt, JobTransition[] History, JobEvent[] Events, string? CreationCorrelationId = null);
