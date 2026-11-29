namespace Oscar.Sla.Core;

public sealed record JobEvent(string Kind, DateTimeOffset At, string? Previous, string? Current);
