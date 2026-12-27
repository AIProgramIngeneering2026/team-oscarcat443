using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Oscar.Sla.Application;
using Oscar.Sla.Core.Tools;
using Oscar.Sla.Testing;
using Xunit.Abstractions;

namespace Oscar.Sla.Api.Tests;

public sealed class AdviceJournalTests(PostgreSqlFixture fixture, ITestOutputHelper output)
    : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    private readonly JournalCapture _journal = new();
    private const string Secret = "synthetic-private-document";
    private const string Comment = "private-operator-comment";

    protected override void Configure(WebApplicationBuilder builder)
    {
        builder.Logging.AddProvider(_journal);
        builder.Services.AddSingleton<ITool>(new BadFactOnce());
    }

    [Fact]
    public async Task Correlate_refusal_analysis_and_decision_without_logging_payloads()
    {
        using var created = await Create(body: Body.Replace("Cannot connect", Secret));
        var job = (await _contract.Check(created, "/jobs", "post"))["id"]!.ToString();
        await Operate(job, "transition", new { to = "CANCELLED" });
        var path = $"/jobs/{job}/advice";
        using var refusal = await _client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.BadGateway, refusal.StatusCode);
        using var analyzed = await _client.PostAsync(path, null);
        var body = await _contract.Check(analyzed, "/jobs/{id}/advice", "post");
        var proposal = body["proposal_id"]!.ToString();
        using var decided = await _client.PostAsJsonAsync($"{path}/{proposal}/decision",
            new { choice = "reject", comment = Comment });
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);

        var failed = Match(refusal, "Advice refused");
        var analysis = Match(analyzed, "Advice analyzed");
        var decision = Match(decided, "Advice decided");
        Assert.Equal("evidence", failed.Get("reason"));
        Assert.Equal(LogLevel.Warning, failed.Level);
        Assert.Equal(proposal, analysis.Get("proposal_id"));
        Assert.Equal(proposal, decision.Get("proposal_id"));
        Assert.Equal("reject", decision.Get("choice"));
        var correlations = new[] { failed, analysis, decision }.Select(e => e.Get("correlation_id")).ToArray();
        Assert.All(correlations, id => Assert.True(Guid.TryParseExact(id, "N", out _)));
        Assert.Equal(3, correlations.Distinct().Count());
        foreach (var entry in _journal.Entries)
        {
            var text = entry.Text + string.Join(" ", entry.Fields.Values) + entry.Exception;
            foreach (var marker in new[] { OperatorToken, ReporterToken, Secret, Comment, "untrusted-tool-text" })
                Assert.DoesNotContain(marker, text);
        }

        JournalCapture.Entry Match(HttpResponseMessage response, string prefix)
        {
            var correlation = Assert.Single(response.Headers.GetValues(RequestJournal.HeaderName));
            var entry = Assert.Single(_journal.Entries, e => e.Text.StartsWith(prefix, StringComparison.Ordinal)
                && e.Get("correlation_id") == correlation && e.Get("job_id") == job);
            output.WriteLine($"{entry.Timestamp:O} {entry.Level} {entry.Text}");
            return entry;
        }
    }

    private sealed class BadFactOnce : ITool
    {
        private int _calls;
        public string Name => "advise";

        public ToolResult Execute(ToolRequest request)
        {
            var valid = new AdviceTool().Execute(request);
            if (Interlocked.Increment(ref _calls) > 1)
                return valid;
            var data = new Dictionary<string, object?>(valid.Data!)
            {
                ["evidence"] = new[] { new Fact("notification", "untrusted-tool-text") },
            };
            return new ToolResult { Success = true, Data = data };
        }
    }
}
