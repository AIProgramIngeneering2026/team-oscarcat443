namespace Oscar.Sla.Core.Tools;

/// <summary>Input for <see cref = "ITool.Execute"/>.</summary>
public sealed class ToolRequest
{
    public required Guid JobId { get; init; }
    public required string Operation { get; init; }
    public required IReadOnlyDictionary<string, object?> Params { get; init; }
}
