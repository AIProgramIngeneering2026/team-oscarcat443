using System.Text.Json;
using Oscar.Sla.Application;
using Oscar.Sla.Infrastructure;
using Oscar.Sla.Infrastructure.Entities;

namespace Oscar.Sla.Api;

public sealed record DecisionRequest(string Choice, string Comment);
public sealed record Decision(string Choice, string Comment, DateTimeOffset DecidedAt);
public sealed record Proposal(Guid JobId, Guid ProposalId, string Status, Advice Advice, Decision? Decision);

public static class AdviceEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/jobs/{id}/advice").WithTags("advice").WithMetadata(new OperatorOnly());
        Describe(group.MapGet("", Read).WithName("ReadAdvice"));
        Describe(group.MapPost("", Analyze).WithName("AnalyzeJob"))
            .Produces<ErrorResponse>(409).Produces<ErrorResponse>(502).Produces<ErrorResponse>(504);
        Describe(group.MapPost("/{proposalId}/decision", Decide).WithName("DecideAdvice"))
            .Accepts<DecisionRequest>("application/json")
            .Produces<ErrorResponse>(409).Produces<ErrorResponse>(413).Produces<ErrorResponse>(415);
    }

    private static RouteHandlerBuilder Describe(RouteHandlerBuilder route) => route
        .Produces<Proposal>().Produces<ErrorResponse>(400).Produces<ErrorResponse>(401)
        .Produces<ErrorResponse>(403).Produces<ErrorResponse>(404).Produces<ErrorResponse>(500);

    private static Guid JobId(string id, HttpContext http)
    {
        var jobId = ApiInput.Id(id);
        RequestJournal.SetJobId(http, jobId);
        return jobId;
    }

    private static async Task<Proposal> Read(string id, HttpContext http, AdviceStore store, CancellationToken ct)
    {
        var jobId = JobId(id, http);
        var row = await store.Find(jobId, ct);
        if (row is null && await store.Context(jobId, ct) is null)
            throw new OperationException("job_not_found", "Job was not found");
        return Response(row ?? throw Missing());
    }

    private static async Task<Proposal> Analyze(string id, HttpContext http, AdviceStore store,
        AdviceAgent agent, ILogger<Proposal> logger, CancellationToken ct)
    {
        var jobId = JobId(id, http);
        var row = await store.Find(jobId, ct);
        if (row is null)
        {
            var context = await store.Context(jobId, ct)
                ?? throw new OperationException("job_not_found", "Job was not found");
            var advice = await agent.Analyze(jobId, context.State, context.Notification, http.TraceIdentifier, ct);
            row = await store.Propose(jobId, JsonSerializer.Serialize(advice), ct);
        }
        logger.LogInformation("Advice analyzed: {job_id} {proposal_id} {correlation_id}",
            jobId, row.ProposalId, http.TraceIdentifier);
        return Response(row);
    }

    private static async Task<Proposal> Decide(string id, string proposalId, HttpContext http,
        AdviceStore store, ILogger<Proposal> logger, CancellationToken ct)
    {
        var jobId = JobId(id, http);
        var proposal = ApiInput.Id(proposalId);
        using var body = await ApiInput.Read(http.Request);
        var input = ApiInput.Decision(body.RootElement);
        var row = await store.Decide(jobId, proposal, input.Choice, input.Comment, ct) ?? throw Missing();
        if (row.Choice != input.Choice || row.Comment != input.Comment)
            throw new OperationException("decision_conflict", "A different decision has already been recorded");
        logger.LogInformation("Advice decided: {job_id} {proposal_id} {correlation_id} {choice}",
            jobId, proposal, http.TraceIdentifier, row.Choice);
        return Response(row);
    }

    private static OperationException Missing() => new("proposal_not_found", "No such proposal for this incident");

    private static Proposal Response(AdviceEntity row) => new(row.JobId, row.ProposalId,
        row.Choice is null ? "pending" : "decided", JsonSerializer.Deserialize<Advice>(row.Advice)!,
        row.Choice is null ? null : new Decision(row.Choice, row.Comment!, row.DecidedAt!.Value));
}
