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

public sealed class ApiFailureTests(PostgreSqlFixture fixture) : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{

    [Fact]
    public async Task Database_Exception_Is_Sanitized_And_Transaction_Rolls_Back()
    {
        var id = await CreateId();
        _database.Execute("""
            CREATE FUNCTION reject_history() RETURNS TRIGGER LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'SECRET SQL /private/database'; END $$;
            CREATE TRIGGER reject_history BEFORE INSERT ON job_transitions
            FOR EACH ROW EXECUTE FUNCTION reject_history();
            """);
        var response = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "assign", @params = new { assignee_id = "u-1" } });
        var text = await response.Content.ReadAsStringAsync();
        using var session = _database.Store.Open();
        var current = session.Find(Guid.Parse(id))!;
        var assignment = session.Get(Guid.Parse(id));

        await Error(response, 500, "internal_error", "/jobs/{id}/operations", "post");
        Assert.DoesNotContain("SECRET", text);
        Assert.DoesNotContain("/private", text);
        Assert.Equal(Core.JobState.Open, current.State);
        Assert.Null(assignment);
    }


    [Fact]
    public async Task Resolution_And_State_Roll_Back_When_History_Write_Fails()
    {
        var id = await CreateId();
        await Operate(id, "assign", new { assignee_id = "u-1" });
        _database.Execute("""
            CREATE FUNCTION reject_resolution() RETURNS TRIGGER LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'injected resolution failure'; END $$;
            CREATE TRIGGER reject_resolution BEFORE INSERT ON job_transitions
            FOR EACH ROW EXECUTE FUNCTION reject_resolution();
            """);
        var response = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "transition", @params = new { to = "RESOLVED", resolution = "Must roll back" } });
        var current = await _contract.Check(await _client.GetAsync($"/jobs/{id}"), "/jobs/{id}", "get");
        using var session = _database.Store.Open();
        var history = session.Find(Guid.Parse(id))!.History;

        await Error(response, 500, "internal_error", "/jobs/{id}/operations", "post");
        Assert.Equal("IN_PROGRESS", current["state"]!.GetValue<string>());
        Assert.Null(current["resolution"]);
        Assert.Single(history);
    }

}
