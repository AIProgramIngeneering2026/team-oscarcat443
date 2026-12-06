namespace Oscar.Sla.Core.Storage;

/// <summary>Outcome of a notification delivery attempt.</summary>
public sealed record NotificationResult(bool Success, string? Error);
