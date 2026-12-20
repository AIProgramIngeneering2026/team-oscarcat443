using Microsoft.Extensions.Logging;
using Oscar.Sla.Core;

namespace Oscar.Sla.Application;

public sealed class JobJournal(ILogger<JobJournal> logger)
{
    public TResult Run<TResult>(Guid jobId, string operation, string? correlationId,
        string? creationCorrelationId, Func<TResult> execute)
    {
        Write(jobId, operation, correlationId, creationCorrelationId, "started");
        try
        {
            var result = execute();
            Write(jobId, operation, correlationId, creationCorrelationId, "succeeded");
            return result;
        }
        catch (Exception error)
        {
            var code = error switch
            {
                OperationException operationError => operationError.Code,
                InvalidTransitionException => "invalid_transition",
                JobValidationException => "invalid_params",
                _ => "internal_error",
            };
            Write(jobId, operation, correlationId, creationCorrelationId, "failed", code);
            throw;
        }
    }

    public void Write(Guid jobId, string operation, string? correlationId, string? creationCorrelationId,
        string outcome, string? errorCode = null) =>
        logger.Log(errorCode is null ? LogLevel.Information :
            errorCode == "internal_error" ? LogLevel.Error : LogLevel.Warning,
            "Job {outcome}: {operation} {job_id} {correlation_id} {creation_correlation_id} {error_code}",
            outcome, operation, jobId, correlationId, creationCorrelationId, errorCode);
}
