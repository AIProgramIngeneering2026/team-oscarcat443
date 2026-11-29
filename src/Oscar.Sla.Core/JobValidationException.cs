namespace Oscar.Sla.Core;

public sealed class JobValidationException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}
