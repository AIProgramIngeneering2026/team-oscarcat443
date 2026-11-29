using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Oscar.Sla.Application;
public sealed class IncidentService(IJobDatabase database, INotificationAdapter notifications)
{
    public CreateResult Create(string key, JobDetails details)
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
        {
            if (existing.Fingerprint != fingerprint)
                throw new OperationException("idempotency_conflict", "This key was already used with a different body");
            return new CreateResult(new Incident(existing.Response, existing.AssigneeId), false);
        }

        var sourceJob = details.SourceEventId is null ? null : session.FindBySourceEvent(details.SourceEventId);
        var job = sourceJob ?? Job.Create(Guid.NewGuid(), details, DateTimeOffset.UtcNow);
        if (sourceJob is null)
            session.Save(job);
        var incident = new Incident(job.Snapshot(), session.Get(job.Id));
        session.SaveRequest(new StoredRequest(key, fingerprint, incident.Job, incident.AssigneeId));
        session.Commit();
        return new CreateResult(incident, sourceJob is null);
    }

    public Incident Get(Guid id)
    {
        using var session = database.Open();
        var job = session.Find(id) ?? throw new OperationException("job_not_found", "Job was not found");
        return new Incident(job.Snapshot(), session.Get(id));
    }

    public Incident Execute(Guid id, string operation, IReadOnlyDictionary<string, object?> parameters)
    {
        if (operation is not ("assign" or "escalate" or "transition" or "change_priority"))
            throw new OperationException("unknown_operation", "Operation is not supported", "operation");
        var deferred = new DeferredNotifications();
        Incident incident;
        using (var session = database.Open())
        {
            var job = session.Find(id) ?? throw new OperationException("job_not_found", "Job was not found");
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
                    var dispatcher = new Dispatcher(new ToolRegistry([new RoutingTool(session, session, session), new EscalationTool(session, session, deferred), ]));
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
            NotificationResult result;
            try
            {
                result = notifications.Send(pending.JobId, pending.Kind, pending.Payload);
            }
            catch (Exception)
            {
                result = new NotificationResult(false, "Notification delivery failed");
            }

            using var session = database.Open();
            var job = session.Find(id)!;
            job.RecordEvent(result.Success ? "notification_sent" : "notification_failed", pending.Payload, result.Success ? null : "Notification delivery failed");
            session.Save(job);
            incident = new Incident(job.Snapshot(), session.Get(id));
            session.Commit();
        }

        return incident;
    }

    private static string? Text(IReadOnlyDictionary<string, object?> parameters, string key) => parameters.TryGetValue(key, out var value) ? value as string : null;
}
