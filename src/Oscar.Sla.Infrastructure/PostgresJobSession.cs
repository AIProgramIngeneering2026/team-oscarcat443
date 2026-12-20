using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Infrastructure.Entities;

namespace Oscar.Sla.Infrastructure;

internal sealed class PostgresJobSession : IJobSession
{
    private readonly IncidentDbContext _context;
    private readonly IDbContextTransaction _transaction;

    public PostgresJobSession(IncidentDbContext context)
    {
        _context = context;
        try
        {
            _transaction = context.Database.BeginTransaction();
        }
        catch
        {
            context.Dispose();
            throw;
        }
    }

    public Job? Find(Guid id)
    {
        Lock("job:" + id);
        var entity = _context.Jobs.AsNoTracking().SingleOrDefault(job => job.Id == id);
        if (entity is null)
            return null;
        var history = _context.Transitions.AsNoTracking().Where(entry => entry.JobId == id)
            .OrderBy(entry => entry.Sequence).Select(entry => new JobTransition(entry.FromState, entry.ToState)).ToArray();
        var events = _context.Events.AsNoTracking().Where(entry => entry.JobId == id)
            .OrderBy(entry => entry.Sequence).Select(entry =>
                new JobEvent(entry.Kind, entry.At, entry.Previous, entry.Current)).ToArray();
        return Job.Restore(new JobSnapshot(entity.Id, entity.State,
            new JobDetails(entity.Title, entity.Description, entity.Category, entity.Priority, entity.Service, entity.SourceEventId),
            entity.Resolution, entity.CreatedAt, entity.UpdatedAt, entity.ReactionDueAt, entity.ResolutionDueAt,
            history, events, entity.CreationCorrelationId));
    }

    public void Save(Job job)
    {
        Lock("job:" + job.Id);
        var entity = _context.Jobs.Find(job.Id);
        if (entity is null)
        {
            entity = new JobEntity { Id = job.Id };
            _context.Jobs.Add(entity);
        }
        entity.State = job.State;
        entity.Title = job.Details.Title;
        entity.Description = job.Details.Description;
        entity.Category = job.Details.Category;
        entity.Priority = job.Details.Priority;
        entity.Service = job.Details.Service;
        entity.SourceEventId = job.Details.SourceEventId;
        entity.Resolution = job.Resolution;
        entity.CreatedAt = job.CreatedAt.ToUniversalTime();
        entity.UpdatedAt = job.UpdatedAt.ToUniversalTime();
        entity.ReactionDueAt = job.ReactionDueAt.ToUniversalTime();
        entity.ResolutionDueAt = job.ResolutionDueAt.ToUniversalTime();
        entity.CreationCorrelationId = job.CreationCorrelationId;

        for (var index = 0; index < job.History.Count; index++)
        {
            var transition = _context.Transitions.Find(job.Id, index);
            if (transition is not null)
                continue;
            _context.Transitions.Add(new JobTransitionEntity
            {
                JobId = job.Id,
                Sequence = index,
                FromState = job.History[index].From,
                ToState = job.History[index].To,
            });
        }
        for (var index = 0; index < job.Events.Count; index++)
        {
            var entry = job.Events[index];
            if (_context.Events.Find(job.Id, index) is not null)
                continue;
            _context.Events.Add(new JobEventEntity
            {
                JobId = job.Id,
                Sequence = index,
                Kind = entry.Kind,
                At = entry.At.ToUniversalTime(),
                Previous = entry.Previous,
                Current = entry.Current,
            });
        }
        _context.SaveChanges();
    }

    public Job? FindBySourceEvent(string sourceEventId)
    {
        Lock("source:" + sourceEventId);
        var id = _context.Jobs.Where(job => job.SourceEventId == sourceEventId)
            .Select(job => (Guid?)job.Id).SingleOrDefault();
        return id is null ? null : Find(id.Value);
    }

    public StoredRequest? FindRequest(string key)
    {
        Lock("key:" + key);
        var entity = _context.Requests.AsNoTracking().SingleOrDefault(request => request.Key == key);
        return entity is null ? null : new StoredRequest(entity.Key, entity.Fingerprint,
            JsonSerializer.Deserialize<JobSnapshot>(entity.Response)!, entity.AssigneeId);
    }

    public void SaveRequest(StoredRequest request)
    {
        _context.Requests.Add(new StoredRequestEntity
        {
            Key = request.Key,
            Fingerprint = request.Fingerprint,
            JobId = request.Response.Id,
            Response = JsonSerializer.Serialize(request.Response),
            AssigneeId = request.AssigneeId,
        });
        _context.SaveChanges();
    }

    void IAssignmentStore.Save(Guid jobId, string assigneeId)
    {
        _context.Assignments.Add(new AssignmentEntity { JobId = jobId, AssigneeId = assigneeId });
        _context.SaveChanges();
    }

    public string? Get(Guid jobId) => _context.Assignments.AsNoTracking()
        .Where(assignment => assignment.JobId == jobId).Select(assignment => assignment.AssigneeId).SingleOrDefault();

    Assignee? IAssigneeDirectory.Find(string id)
    {
        var entity = _context.Assignees.AsNoTracking().SingleOrDefault(assignee => assignee.Id == id);
        return entity is null ? null : new Assignee(entity.Id, entity.IsActive);
    }

    public EscalationRecord? Find(Guid jobId, string reason)
    {
        var entity = _context.Escalations.AsNoTracking()
            .SingleOrDefault(escalation => escalation.JobId == jobId && escalation.Reason == reason);
        return entity is null ? null : new EscalationRecord(jobId, reason, entity.EscalationId.ToString());
    }

    EscalationRecord IEscalationStore.Save(Guid jobId, string reason)
    {
        var existing = Find(jobId, reason);
        if (existing is not null)
            return existing;
        var entity = new EscalationEntity { JobId = jobId, Reason = reason, EscalationId = Guid.NewGuid() };
        _context.Escalations.Add(entity);
        _context.SaveChanges();
        return new EscalationRecord(jobId, reason, entity.EscalationId.ToString());
    }

    public void Commit() => _transaction.Commit();

    public void Dispose()
    {
        _transaction.Dispose();
        _context.Dispose();
    }

    private void Lock(string key) => _context.Database.ExecuteSqlInterpolated(
        $"SELECT pg_advisory_xact_lock(hashtextextended(current_schema() || {key}, 0))");
}
