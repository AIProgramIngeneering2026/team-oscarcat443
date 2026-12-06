using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Api.Tests;

public sealed class IncidentApiTests(PostgreSqlFixture fixture) : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{

    [Fact]
    public async Task Happy_Path_Creates_Job_And_Reads_State_And_Result_After_Restart()
    {
        var id = await CreateId();
        var read = await _client.GetAsync($"/jobs/{id}");
        var initial = await _contract.Check(read, "/jobs/{id}", "get");
        await Operate(id, "assign", new { assignee_id = "u-1" });
        await Operate(id, "transition", new { to = "RESOLVED", resolution = "Cable replaced" });
        await Operate(id, "transition", new { to = "CLOSED" });
        _client.Dispose();
        await _app.DisposeAsync();
        await Start();
        var response = await _client.GetAsync($"/jobs/{id}");
        var result = await _contract.Check(response, "/jobs/{id}", "get");

        Assert.Equal("OPEN", initial["state"]!.GetValue<string>());
        Assert.Equal("CLOSED", result["state"]!.GetValue<string>());
        Assert.Equal("Cable replaced", result["resolution"]!.GetValue<string>());
        Assert.Equal("u-1", result["assignee_id"]!.GetValue<string>());
    }


    [Fact]
    public async Task Missing_Resolution_And_Inactive_Assignee_Are_Domain_Errors()
    {
        var id = await CreateId();
        var inactive = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "assign", @params = new { assignee_id = "ghost" } });
        await Operate(id, "assign", new { assignee_id = "u-1" });
        var missingResolution = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "transition", @params = new { to = "RESOLVED" } });
        var current = await _contract.Check(await _client.GetAsync($"/jobs/{id}"), "/jobs/{id}", "get");

        await Error(inactive, 422, "invalid_params", "/jobs/{id}/operations", "post");
        await Error(missingResolution, 422, "invalid_params", "/jobs/{id}/operations", "post");
        Assert.Equal("IN_PROGRESS", current["state"]!.GetValue<string>());
    }


    [Fact]
    public async Task Priority_And_Escalation_Match_Contract_And_Replay_Adds_No_Events()
    {
        var id = await CreateId();
        var changed = await Operate(id, "change_priority", new { priority = "critical" });
        var first = await Operate(id, "escalate", new { reason = "reaction_sla_breached" });
        var replay = await Operate(id, "escalate", new { reason = "reaction_sla_breached" });
        using var session = _database.Store.Open();
        var job = session.Find(Guid.Parse(id))!;

        Assert.Equal("critical", changed["priority"]!.GetValue<string>());
        Assert.Equal("ESCALATED", replay["state"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(first, replay));
        Assert.Single(job.Events, entry => entry.Kind == "notification_pending");
        Assert.Single(job.Events, entry => entry.Kind == "notification_failed");
    }

}
