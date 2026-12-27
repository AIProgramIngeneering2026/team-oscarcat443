using Oscar.Sla.Application;
using Oscar.Sla.Core;

namespace Oscar.Sla.Api;

public static class ApiErrors
{
    public static async Task Handle(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
            if (context.Response.StatusCode >= 400 && !context.Response.HasStarted)
            {
                var code = context.Response.StatusCode switch
                {
                    405 => "method_not_allowed",
                    413 => "payload_too_large",
                    415 => "unsupported_media_type",
                    _ => "not_found",
                };
                await Write(context, context.Response.StatusCode, code, "Endpoint or method is not available");
            }
        }
        catch (Exception error) when (!context.Response.HasStarted)
        {
            var (status, code, message, field) = error switch
            {
                ApiInputException input => (input.Status, input.Code, input.Message, input.Field),
                OperationException operation when operation.Code == "invalid_params" =>
                    (operation.Field == "Idempotency-Key" ? 400 : 422, operation.Code, operation.Message, operation.Field),
                OperationException operation => (Status(operation.Code), operation.Code,
                    Status(operation.Code) >= 500 ? "An internal error occurred" : operation.Message, operation.Field),
                JobValidationException validation => (422, "invalid_params", validation.Message, validation.Field),
                InvalidTransitionException => (409, "invalid_transition", "Transition is not allowed", (string?)null),
                BadHttpRequestException bad when bad.StatusCode == 413 =>
                    (413, "payload_too_large", "Request body exceeds 64 KiB", (string?)null),
                BadHttpRequestException => (400, "invalid_params", "Invalid HTTP request", (string?)null),
                _ => (500, "internal_error", "An internal error occurred", (string?)null),
            };
            if (status >= 500)
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ApiErrors")
                    .LogError("Request failed: {error_code} {correlation_id}", code, context.TraceIdentifier);
            await Write(context, status, code, message, field, error as InvalidTransitionException);
        }
    }

    private static int Status(string code) => code switch
    {
        "missing_idempotency_key" or "unknown_operation" or "invalid_params" => 400,
        "job_not_found" or "proposal_not_found" => 404,
        "job_unfinished" or "decision_conflict" => 409,
        "invalid_advice" => 502,
        "agent_timeout" => 504,
        "idempotency_conflict" or "invalid_transition" or "assignment_conflict" => 409,
        _ => 500,
    };

    private static Task Write(HttpContext context, int status, string code, string message,
        string? field = null, InvalidTransitionException? transition = null)
    {
        context.Response.StatusCode = status;
        var details = new ErrorDetails(
            field,
            transition is null ? null : StateNames.Format(transition.From),
            transition is null ? null : StateNames.Format(transition.To));
        return context.Response.WriteAsJsonAsync(new ErrorResponse(new ErrorBody(code, message, details)));
    }
}
