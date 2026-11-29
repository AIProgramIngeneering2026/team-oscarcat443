namespace Oscar.Sla.Core.Tools;

/// <summary>
/// Uniform outcome of a tool. The Job state changes only when
/// <see cref = "Success"/> is <c>true</c>.
/// </summary>
public sealed class ToolResult
{
    public required bool Success { get; init; }
    public bool IsReplay { get; init; }
    public string? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }
    public string? Field { get; init; }
    public IReadOnlyDictionary<string, object?>? Data { get; init; }
}
