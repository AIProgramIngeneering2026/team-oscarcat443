using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Oscar.Sla.Application;

public sealed class IncidentService(IJobDatabase database, INotificationAdapter notifications, JobJournal? journal = null)
{
    public CreateResult Create(string key, JobDetails details, string? correlationId = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new OperationException("missing_idempotency_key", "Idempotency-Key is required");
        if (key.Length > 200)
            throw new OperationException("invalid_params", "Idempotency-Key exceeds 200 characters", "Idempotency-Key");
        details.Validate();
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(details))));
        using var session = database.Open();
        var existing = session.FindRequest(key);
        if (existing is not null)
            return Run(existing.Response.Id, "create", correlationId, null, () =>
            {
                if (existing.Fingerprint != fingerprint)
                    throw new OperationException("idempotency_conflict", "This key was already used with a different body");
                return new CreateResult(new Incident(existing.Response, existing.AssigneeId), false);
            });

        var sourceJob = details.SourceEventId is null ? null : session.FindBySourceEvent(details.SourceEventId);
        var jobId = sourceJob?.Id ?? Guid.NewGuid();
        return Run(jobId, "create", correlationId, null, () =>
        {
            var job = sourceJob ?? Job.Create(jobId, details, DateTimeOffset.UtcNow, correlationId);
            if (sourceJob is null)
                session.Save(job);
            var incident = new Incident(job.Snapshot(), session.Get(job.Id));
            session.SaveRequest(new StoredRequest(key, fingerprint, incident.Job, incident.AssigneeId));
            session.Commit();
            return new CreateResult(incident, sourceJob is null);
        });
    }

    public Incident Get(Guid id, string? correlationId = null) => Run(id, "get_state", correlationId, null, () =>
    {
        using var session = database.Open();
        var job = session.Find(id) ?? throw new OperationException("job_not_found", "Job was not found");
        return new Incident(job.Snapshot(), session.Get(id));
    });

    public Incident Execute(Guid id, string operation, IReadOnlyDictionary<string, object?> parameters, string? correlationId = null)
    {
        if (operation is not ("assign" or "escalate" or "transition" or "change_priority"))
            throw new OperationException("unknown_operation", "Operation is not supported", "operation");
        return Run(id, operation, correlationId, null, () => ExecuteCore(id, operation, parameters, correlationId, null));
    }

    public void EscalateOverdue(Guid id, string? creationCorrelationId, DateTimeOffset now) =>
        Run(id, "sla_check", creationCorrelationId, creationCorrelationId,
            () => ExecuteCore(id, "escalate", new Dictionary<string, object?>(), creationCorrelationId, creationCorrelationId, now));

    private Incident ExecuteCore(Guid id, string operation, IReadOnlyDictionary<string, object?> parameters,
        string? correlationId, string? creationCorrelationId, DateTimeOffset? checkDueAt = null)
    {
        var deferred = new DeferredNotifications();
        Incident incident;
        using (var session = database.Open())
        {
            var job = session.Find(id) ?? throw new OperationException("job_not_found", "Job was not found");
            if (checkDueAt is { } now)
            {
                var reason = job.State switch
                {
                    JobState.Open when job.ReactionDueAt <= now => "reaction_sla_breached",
                    JobState.Open or JobState.InProgress when job.ResolutionDueAt <= now => "resolution_sla_breached",
                    _ => null,
                };
                if (reason is null)
                    return new Incident(job.Snapshot(), session.Get(id));
                parameters = new Dictionary<string, object?> { ["reason"] = reason };
            }
            switch (operation)
            {
                case "transition":
                    var target = StateNames.Parse(Text(parameters, "to"));
                    if (target == JobState.Resolved)
                        job.Resolve(Text(parameters, "resolution") ?? "");
                    else
                        job.TransitionTo(target);
                    break;
                case "change_priority":
                    job.ChangePriority(Text(parameters, "priority") ?? "");
                    break;
                default:
                    var dispatcher = new Dispatcher(new ToolRegistry([new RoutingTool(session, session, session), new EscalationTool(session, session, deferred),]));
                    var result = dispatcher.Dispatch(job, operation, parameters);
                    if (!result.Success)
                        throw new OperationException(result.ErrorCode ?? "tool_failed", result.ErrorMessage ?? "Operation failed", result.Field);
                    if (result.IsReplay)
                        return new Incident(job.Snapshot(), session.Get(id));
                    break;
            }

            if (operation == "assign")
                job.RecordEvent("assigned", null, session.Get(id));
            foreach (var pending in deferred.Items)
                job.RecordEvent("notification_pending", null, pending.Payload);
            session.Save(job);
            incident = new Incident(job.Snapshot(), session.Get(id));
            session.Commit();
        }

        foreach (var pending in deferred.Items)
        {
            journal?.Write(id, "deliver_notification", correlationId, creationCorrelationId, "started");
            NotificationResult result;
            try
            {
                result = notifications.Send(pending.JobId, pending.Kind, pending.Payload);
            }
            catch (Exception)
            {
                result = new NotificationResult(false, "Notification delivery failed");
            }

            journal?.Write(id, "deliver_notification", correlationId, creationCorrelationId,
                result.Success ? "succeeded" : "failed", result.Success ? null : "notification_delivery_failed");
            using var session = database.Open();
            var job = session.Find(id)!;
            job.RecordEvent(result.Success ? "notification_sent" : "notification_failed", pending.Payload, result.Success ? null : "Notification delivery failed");
            session.Save(job);
            incident = new Incident(job.Snapshot(), session.Get(id));
            session.Commit();
        }

        return incident;
    }

    private TResult Run<TResult>(Guid id, string operation, string? correlationId, string? creationCorrelationId,
        Func<TResult> execute) => journal is null ? execute() : journal.Run(id, operation, correlationId, creationCorrelationId, execute);

    private static string? Text(IReadOnlyDictionary<string, object?> parameters, string key) => parameters.TryGetValue(key, out var value) ? value as string : null;
}
