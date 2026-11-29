using Oscar.Sla.Core;

namespace Oscar.Sla.Application;

public static class StateNames
{
    public static string Format(JobState state) => state switch
    {
        JobState.Open => "OPEN",
        JobState.InProgress => "IN_PROGRESS",
        JobState.Escalated => "ESCALATED",
        JobState.Resolved => "RESOLVED",
        JobState.Closed => "CLOSED",
        JobState.Cancelled => "CANCELLED",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };
    public static JobState Parse(string? state) => state switch
    {
        "OPEN" => JobState.Open,
        "IN_PROGRESS" => JobState.InProgress,
        "ESCALATED" => JobState.Escalated,
        "RESOLVED" => JobState.Resolved,
        "CLOSED" => JobState.Closed,
        "CANCELLED" => JobState.Cancelled,
        _ => throw new OperationException("invalid_params", "Unknown target state", "to"),
    };
}
