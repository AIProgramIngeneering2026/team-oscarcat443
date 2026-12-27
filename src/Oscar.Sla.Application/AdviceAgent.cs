using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Oscar.Sla.Core;
using Oscar.Sla.Core.Tools;

namespace Oscar.Sla.Application;

public sealed record Fact(string Field, string Value);
public sealed record Advice(string Action, string Reason, Fact[] Evidence, double Confidence);

public sealed class AdviceAgent(ITool tool, ILogger<AdviceAgent> logger)
{
    public TimeSpan ToolTimeout { get; init; } = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions Schema = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };

    public async Task<Advice> Analyze(Guid id, JobState state, string notification,
        string correlationId, CancellationToken cancellation)
    {
        if (state is not (JobState.Closed or JobState.Cancelled))
            throw new OperationException("job_unfinished", "A terminal incident is required");

        var fields = new Dictionary<string, object?>
        {
            ["state"] = StateNames.Format(state),
            ["notification"] = notification,
        };
        var request = new ToolRequest { JobId = id, Operation = "advise", Params = fields.AsReadOnly() };
        ToolResult result;
        try
        {
            // The project's synchronous Tool contract has no cancellation parameter.
            result = await Task.Run(() => tool.Execute(request), cancellation)
                .WaitAsync(ToolTimeout, cancellation);
        }
        catch (TimeoutException)
        {
            throw Failure("timeout");
        }
        catch (Exception) when (!cancellation.IsCancellationRequested)
        {
            throw Failure("tool_error");
        }

        if (!result.Success)
            throw Failure(result.ErrorCode == "timeout" ? "timeout" : "tool_error");

        Advice advice;
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(result.Data, Schema);
            advice = JsonSerializer.Deserialize<Advice>(json, Schema) ?? throw Failure("schema");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            throw Failure("schema");
        }

        if (advice.Action is not ("check_delivery" or "review_resolution" or "review_cancellation"))
            throw Failure("action");
        if (string.IsNullOrWhiteSpace(advice.Reason) || advice.Reason.Contains('\0') || advice.Reason.Length > 1000)
            throw Failure("reason");
        if (!double.IsFinite(advice.Confidence) || advice.Confidence is < 0 or > 1)
            throw Failure("confidence");
        if (advice.Evidence.Length == 0 || advice.Evidence.Any(f =>
            f is null || f.Field is null || !fields.TryGetValue(f.Field, out var value) || !Equals(f.Value, value)))
            throw Failure("evidence");
        return advice;

        OperationException Failure(string reason)
        {
            logger.LogWarning("Advice refused: {job_id} {correlation_id} {reason}", id, correlationId, reason);
            return new OperationException(reason == "timeout" ? "agent_timeout" : "invalid_advice",
                "No valid advice available");
        }
    }
}
