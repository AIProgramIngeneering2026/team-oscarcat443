namespace Oscar.Sla.Api;

public sealed class RequestJournal(RequestDelegate next, ILogger<RequestJournal> logger)
{
    public const string HeaderName = "X-Correlation-ID";

    public static void SetJobId(HttpContext context, Guid id) => context.Items[typeof(RequestJournal)] = id;

    public async Task InvokeAsync(HttpContext context)
    {
        context.TraceIdentifier = Guid.NewGuid().ToString("N");
        context.Response.Headers[HeaderName] = context.TraceIdentifier;
        try
        {
            await next(context);
        }
        finally
        {
            context.Items.TryGetValue(typeof(RequestJournal), out var jobId);
            logger.LogInformation("HTTP request completed: {endpoint} {status_code} {correlation_id} {job_id}",
                context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
                context.Response.StatusCode, context.TraceIdentifier, jobId);
        }
    }
}
