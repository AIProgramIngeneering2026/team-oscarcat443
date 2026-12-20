using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Infrastructure.Entities;

namespace Oscar.Sla.Infrastructure;

public sealed class PostgresJobDatabase(string connectionString) : IJobDatabase
{
    public IncidentDbContext CreateContext() => new(
        new DbContextOptionsBuilder<IncidentDbContext>().UseNpgsql(connectionString).Options);

    public void Migrate()
    {
        using var context = CreateContext();
        context.Database.Migrate();
    }

    public void SeedAssignees(IEnumerable<Assignee> assignees) =>
        SeedAssigneesAsync(assignees, CancellationToken.None).GetAwaiter().GetResult();

    public async Task SeedAssigneesAsync(IEnumerable<Assignee> assignees, CancellationToken cancellationToken)
    {
        await using var context = CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended(current_schema() || ':assignees', 0))", cancellationToken)
            .ConfigureAwait(false);
        foreach (var assignee in assignees)
        {
            var entity = await context.Assignees.FindAsync([assignee.Id], cancellationToken).ConfigureAwait(false);
            if (entity is null)
                context.Assignees.Add(new AssigneeEntity { Id = assignee.Id, IsActive = assignee.IsActive });
            else
                entity.IsActive = assignee.IsActive;
        }
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public IJobSession Open() => new PostgresJobSession(CreateContext());

    public async Task<(Guid JobId, string? CreationCorrelationId)[]> FindOverdueJobs(
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = CreateContext();
        var jobs = await context.Jobs.AsNoTracking()
            .Where(job => (job.State == JobState.Open && job.ReactionDueAt <= now &&
                    !context.Escalations.Any(entry => entry.JobId == job.Id && entry.Reason == "reaction_sla_breached")) ||
                ((job.State == JobState.InProgress || job.State == JobState.Open && job.ReactionDueAt > now) &&
                    job.ResolutionDueAt <= now &&
                    !context.Escalations.Any(entry => entry.JobId == job.Id && entry.Reason == "resolution_sla_breached")))
            .OrderBy(job => job.CreatedAt).ThenBy(job => job.Id).Take(100)
            .Select(job => new { job.Id, job.CreationCorrelationId }).ToArrayAsync(cancellationToken);
        return jobs.Select(job => (job.Id, job.CreationCorrelationId)).ToArray();
    }
}
