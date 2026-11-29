namespace Oscar.Sla.Core.Storage;

/// <summary>An assignee that a routing tool can be asked to assign.</summary>
public sealed record Assignee(string Id, bool IsActive);
