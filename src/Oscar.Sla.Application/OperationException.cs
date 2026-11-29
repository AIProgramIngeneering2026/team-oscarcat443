namespace Oscar.Sla.Application;

public sealed class OperationException(string code, string message, string? field = null) : Exception(message)
{
    public string Code { get; } = code;
    public string? Field { get; } = field;
}
