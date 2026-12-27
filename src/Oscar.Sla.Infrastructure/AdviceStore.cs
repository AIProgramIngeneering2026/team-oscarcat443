using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Core;
using Oscar.Sla.Infrastructure.Entities;

namespace Oscar.Sla.Infrastructure;

public sealed class AdviceStore(PostgresJobDatabase database)
{
    public async Task<(JobState State, string Notification)?> Context(Guid id, CancellationToken ct)
    {
        await using var db = database.CreateContext();
        var job = await db.Jobs.Where(j => j.Id == id).Select(j => new
        {
            j.State,
            Failed = db.Events.Any(e => e.JobId == id && e.Kind == "notification_failed"),
            Sent = db.Events.Any(e => e.JobId == id && e.Kind == "notification_sent"),
        }).SingleOrDefaultAsync(ct);
        return job == null ? null : (job.State, job.Failed ? "failed" : job.Sent ? "sent" : "unknown");
    }

    public async Task<AdviceEntity?> Find(Guid id, CancellationToken ct)
    {
        await using var db = database.CreateContext();
        return await db.Proposals.AsNoTracking().SingleOrDefaultAsync(p => p.JobId == id, ct);
    }

    public async Task<AdviceEntity> Propose(Guid id, string json, CancellationToken ct)
    {
        await using var db = database.CreateContext();
        // Another request may have won while the Tool was running.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO job_advice (job_id, proposal_id, advice)
            VALUES ({id}, {Guid.NewGuid()}, CAST({json} AS jsonb))
            ON CONFLICT (job_id) DO NOTHING
            """, ct);
        return await db.Proposals.SingleAsync(p => p.JobId == id, ct);
    }

    public async Task<AdviceEntity?> Decide(Guid id, Guid proposalId, string choice, string comment, CancellationToken ct)
    {
        await using var db = database.CreateContext();
        var proposal = db.Proposals.Where(p => p.JobId == id && p.ProposalId == proposalId);
        await proposal.Where(p => p.Choice == null).ExecuteUpdateAsync(setters => setters
            .SetProperty(p => p.Choice, choice)
            .SetProperty(p => p.Comment, comment)
            .SetProperty(p => p.DecidedAt, p => DateTimeOffset.UtcNow), ct);
        return await proposal.SingleOrDefaultAsync(ct);
    }
}
