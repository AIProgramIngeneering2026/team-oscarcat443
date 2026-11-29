namespace Oscar.Sla.Api;

public sealed record ErrorBody(string Code, string Message, ErrorDetails Details);
