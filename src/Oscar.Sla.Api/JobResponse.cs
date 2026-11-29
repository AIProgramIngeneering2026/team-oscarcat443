using Oscar.Sla.Application;

namespace Oscar.Sla.Api;

public sealed record JobResponse(Guid Id, string Title, string Description, string Category,
    string Priority, string? Service, string? SourceEventId, string? AssigneeId, string State,
    string? Resolution, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    DateTimeOffset ReactionDueAt, DateTimeOffset ResolutionDueAt)
{
    public static JobResponse From(Incident incident)
    {
        var job = incident.Job;
        return new JobResponse(job.Id, job.Details.Title, job.Details.Description, job.Details.Category,
            job.Details.Priority, job.Details.Service, job.Details.SourceEventId, incident.AssigneeId,
            StateNames.Format(job.State), job.Resolution, job.CreatedAt, job.UpdatedAt,
            job.ReactionDueAt, job.ResolutionDueAt);
    }
}
