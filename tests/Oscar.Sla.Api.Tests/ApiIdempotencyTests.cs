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

public sealed class ApiIdempotencyTests(PostgreSqlFixture fixture) : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{

    [Fact]
    public async Task Idempotency_Replays_Original_Response_After_Restart_And_Rejects_New_Body()
    {
        using var first = await Create();
        var original = await _contract.Check(first, "/jobs", "post");
        await Operate(original["id"]!.GetValue<string>(), "assign", new { assignee_id = "u-1" });
        _client.Dispose();
        await _app.DisposeAsync();
        await Start();
        using var replay = await Create();
        var repeated = await _contract.Check(replay, "/jobs", "post");
        using var reordered = await Create(body: """{"priority":"high","category":"network","description":"Cannot connect","title":"Network"}""");
        var reorderedBody = await _contract.Check(reordered, "/jobs", "post");
        using var conflict = await Create(body: Body.Replace("Network", "Other"));
        using var context = _database.Store.CreateContext();

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(original, repeated));
        Assert.Equal(HttpStatusCode.OK, reordered.StatusCode);
        Assert.True(JsonNode.DeepEquals(original, reorderedBody));
        await Error(conflict, 409, "idempotency_conflict", "/jobs", "post");
        Assert.Single(context.Jobs);
    }


    [Fact]
    public async Task Parallel_Api_Requests_With_One_Key_Create_One_Job()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Create()));
        var ids = new List<string>();
        foreach (var response in responses)
        {
            var body = await _contract.Check(response, "/jobs", "post");
            ids.Add(body["id"]!.GetValue<string>());
        }

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Single(ids.Distinct());
    }


    [Fact]
    public async Task Different_Keys_With_One_Source_Event_Return_Existing_Job()
    {
        var body = Body[..^1] + ""","source_event_id":"event-1"}""";
        var first = await _contract.Check(await Create("key-1", body), "/jobs", "post");
        var second = await Create("key-2", body);
        var repeated = await _contract.Check(second, "/jobs", "post");

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(first["id"]!.GetValue<string>(), repeated["id"]!.GetValue<string>());
    }


    [Fact]
    public async Task Concurrent_Assignments_Do_Not_Overwrite_The_Winner()
    {
        var id = await CreateId();
        var responses = await Task.WhenAll(new[] { "u-1", "u-2" }.Select(assignee =>
            _client.PostAsJsonAsync($"/jobs/{id}/operations",
                new { operation = "assign", @params = new { assignee_id = assignee } })));
        string? winner = null;
        foreach (var response in responses)
        {
            var body = await _contract.Check(response, "/jobs/{id}/operations", "post");
            if (response.IsSuccessStatusCode)
                winner = body["assignee_id"]!.GetValue<string>();
        }
        var current = await _contract.Check(await _client.GetAsync($"/jobs/{id}"), "/jobs/{id}", "get");
        using var session = _database.Store.Open();
        var history = session.Find(Guid.Parse(id))!.History;

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(winner, current["assignee_id"]!.GetValue<string>());
        Assert.Single(history);
    }

}
