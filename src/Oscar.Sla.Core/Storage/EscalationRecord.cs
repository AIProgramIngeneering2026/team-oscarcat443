namespace Oscar.Sla.Core.Storage;

/// <summary>A recorded escalation, unique for a job and a reason.</summary>
public sealed record EscalationRecord(Guid JobId, string Reason, string EscalationId);
