using Oscar.Sla.Core;

namespace Oscar.Sla.Core.Storage;

public sealed record StoredRequest(string Key, string Fingerprint, JobSnapshot Response, string? AssigneeId = null);
