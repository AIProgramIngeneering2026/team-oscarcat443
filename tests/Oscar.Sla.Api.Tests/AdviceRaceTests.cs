using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Oscar.Sla.Application;
using Oscar.Sla.Core.Tools;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Api.Tests;

public sealed class AdviceRaceTests(PostgreSqlFixture fixture) : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    private readonly Probe _probe = new();
    private TimeSpan? _raceTimeout;

    protected override void Configure(WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<ITool>(_probe);
        builder.Services.AddScoped(services =>
        {
            var logger = services.GetRequiredService<ILogger<AdviceAgent>>();
            return _raceTimeout is { } timeout
                ? new AdviceAgent(_probe, logger) { ToolTimeout = timeout }
                : new AdviceAgent(_probe, logger);
        });
    }

    private async Task<string> Finish()
    {
        var id = await CreateId();
        await Operate(id, "transition", new { to = "CANCELLED" });
        return $"/jobs/{id}/advice";
    }

    private async Task<string> DecisionPath(string path)
    {
        using var response = await _client.PostAsync(path, null);
        var body = await _contract.Check(response, "/jobs/{id}/advice", "post");
        return $"{path}/{body["proposal_id"]}/decision";
    }

    [Fact]
    public async Task Unknown_and_active_jobs_never_reach_the_tool()
    {
        var id = await CreateId();
        await Operate(id, "transition", new { to = "IN_PROGRESS" });
        await _client.GetStringAsync($"/jobs/{id}");
        await Error(await _client.PostAsync($"/jobs/{id}/advice", null),
            409, "job_unfinished", "/jobs/{id}/advice", "post");
        await Error(await _client.PostAsync($"/jobs/{Guid.NewGuid()}/advice", null),
            404, "job_not_found", "/jobs/{id}/advice", "post");
        Assert.Equal(0, _probe.Calls);
    }

    [Fact]
    public async Task Both_analyses_enter_the_tool_before_either_can_insert()
    {
        var path = await Finish();
        // Only this test deliberately blocks inside the Tool. Let the barrier expire first.
        var barrierTimeout = TimeSpan.FromSeconds(10);
        _raceTimeout = barrierTimeout + TimeSpan.FromSeconds(5);
        using var barrier = new Barrier(2);
        _probe.Change = data =>
        {
            data["reason"] = Guid.NewGuid().ToString();
            if (!barrier.SignalAndWait(barrierTimeout))
                throw new TimeoutException();
        };
        var clients = await Task.WhenAll(_client.PostAsync(path, null), _client.PostAsync(path, null));
        Assert.All(clients, client => Assert.Equal(HttpStatusCode.OK, client.StatusCode));
        Assert.Equal(2, _probe.Calls);
        var winner = await _client.GetStringAsync(path);
        foreach (var client in clients)
            Assert.Equal(winner, await client.Content.ReadAsStringAsync());
        using var db = _database.Store.CreateContext();
        Assert.Single(db.Proposals);
    }

    [Fact]
    public async Task Lost_response_replays_original_time_and_comment_but_changed_comment_conflicts()
    {
        var path = await Finish();
        var url = await DecisionPath(path);
        var body = new { choice = "accept", comment = "Check on next shift" };
        (await _client.PostAsJsonAsync(url, body)).Dispose();
        var saved = await _client.GetStringAsync(path);
        var decision = JsonNode.Parse(saved)!["decision"]!;
        Assert.Equal(body.comment, decision["comment"]!.ToString());
        Assert.Equal(body.choice, decision["choice"]!.ToString());
        Assert.NotEqual(default, decision["decided_at"]!.GetValue<DateTimeOffset>());
        Assert.Equal(saved, await (await _client.PostAsJsonAsync(url, body)).Content.ReadAsStringAsync());
        var changed = await _client.PostAsJsonAsync(url, new { body.choice, comment = "different" });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal(saved, await _client.GetStringAsync(path));
    }

    [Fact]
    public async Task Opposite_decisions_have_one_winner()
    {
        var path = await Finish();
        var url = await DecisionPath(path);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResponseMessage> Decide(string choice)
        {
            await gate.Task;
            return await _client.PostAsJsonAsync(url, new { choice, comment = "I choose " + choice });
        }
        var both = Task.WhenAll(Decide("accept"), Decide("reject"));
        gate.SetResult();
        var results = await both;
        var winner = Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        await Error(loser, 409, "decision_conflict", "/jobs/{id}/advice/{proposalId}/decision", "post");
        var saved = await _client.GetStringAsync(path);
        Assert.Equal(saved, await winner.Content.ReadAsStringAsync());
        var expected = winner == results[0] ? "accept" : "reject";
        var decision = JsonNode.Parse(saved)!["decision"]!;
        Assert.Equal(expected, decision["choice"]!.ToString());
        Assert.Equal("I choose " + expected, decision["comment"]!.ToString());
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("action")]
    [InlineData("evidence")]
    [InlineData("confidence")]
    [InlineData("decision")]
    [InlineData("state")]
    [InlineData("reason")]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("type")]
    public async Task Invalid_output_leaves_nothing_to_confirm_and_can_be_retried(string fault)
    {
        var path = await Finish();
        var before = await _client.GetStringAsync(path[..^7]);
        _probe.Change = data =>
        {
            switch (fault)
            {
                case "timeout": Thread.Sleep(2500); break;
                case "action": data["action"] = "send_again"; break;
                case "evidence": data["evidence"] = new[] { new Fact("state", "CANCELLED"), new Fact("notification", "sent") }; break;
                case "confidence": data["confidence"] = 1.01; break;
                case "decision": data["decision"] = "accept"; break;
                case "state": data["state"] = "CLOSED"; break;
                case "reason": data["reason"] = " "; break;
                case "missing": data.Remove("confidence"); break;
                case "empty": data["evidence"] = Array.Empty<Fact>(); break;
                case "type": data["confidence"] = "1"; break;
            }
        };
        var timeout = fault == "timeout";
        await Error(await _client.PostAsync(path, null), timeout ? 504 : 502,
            timeout ? "agent_timeout" : "invalid_advice", "/jobs/{id}/advice", "post");
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(path)).StatusCode);
        var confirm = await _client.PostAsJsonAsync($"{path}/{Guid.NewGuid()}/decision",
            new { choice = "accept", comment = "invalid" });
        Assert.Equal(HttpStatusCode.NotFound, confirm.StatusCode);
        Assert.Equal(before, await _client.GetStringAsync(path[..^7]));
        _probe.Change = null;
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync(path, null)).StatusCode);
        Assert.Equal(2, _probe.Calls);
    }

    private sealed class Probe : ITool
    {
        public string Name => "advise";
        public int Calls;
        public Action<Dictionary<string, object?>>? Change;

        public ToolResult Execute(ToolRequest request)
        {
            Interlocked.Increment(ref Calls);
            var data = new Dictionary<string, object?>(new AdviceTool().Execute(request).Data!);
            Change?.Invoke(data);
            return new ToolResult { Success = true, Data = data };
        }
    }
}
