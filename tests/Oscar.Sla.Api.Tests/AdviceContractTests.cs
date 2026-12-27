using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Api.Tests;

public sealed class AdviceContractTests(PostgreSqlFixture fixture) : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData(null, 401)]
    [InlineData(ReporterToken, 403)]
    public async Task All_advice_routes_require_an_operator(string? token, int status)
    {
        var path = $"/jobs/{Guid.NewGuid()}/advice";
        _client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(status, (int)(await _client.GetAsync(path)).StatusCode);
        Assert.Equal(status, (int)(await _client.PostAsync(path, null)).StatusCode);
        Assert.Equal(status, (int)(await _client.PostAsync($"{path}/{Guid.NewGuid()}/decision", null)).StatusCode);
    }

    [Fact]
    public async Task Only_a_real_proposal_and_explicit_valid_decision_survive_restart()
    {
        var id = await CreateId();
        await Operate(id, "transition", new { to = "CANCELLED" });
        var path = $"/jobs/{id}/advice";
        var body = new { choice = "reject", comment = "Reviewed already" };
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.PostAsJsonAsync($"{path}/{Guid.NewGuid()}/decision", body)).StatusCode);
        var proposal = await _contract.Check(await _client.PostAsync(path, null), "/jobs/{id}/advice", "post");
        Assert.Equal("pending", proposal["status"]!.ToString());
        Assert.Null(proposal["decision"]);
        Assert.Equal(1, proposal["advice"]!["confidence"]!.GetValue<double>());
        var url = $"{path}/{proposal["proposal_id"]}/decision";
        foreach (var invalid in new object[] { new { choice = "accept", comment = " " },
                     new { choice = "reject" }, new { choice = "retry", comment = "again" },
                     new { choice = "accept", comment = "x", decided_at = "now" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(url, invalid)).StatusCode);
        var saved = await _contract.Check(await _client.PostAsJsonAsync(url, body),
            "/jobs/{id}/advice/{proposalId}/decision", "post");
        Assert.Equal("decided", saved["status"]!.ToString());
        Assert.Equal(body.comment, saved["decision"]!["comment"]!.ToString());
        _client.Dispose();
        await _app.DisposeAsync();
        await Start();
        var read = await _contract.Check(await _client.GetAsync(path), "/jobs/{id}/advice", "get");
        Assert.Equal(saved.ToJsonString(), read.ToJsonString());
    }
}
