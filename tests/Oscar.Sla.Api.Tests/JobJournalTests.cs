using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Api.Tests;

public sealed class JobJournalTests(PostgreSqlFixture fixture) : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    private readonly JournalCapture _journal = new();

    protected override void Configure(WebApplicationBuilder builder)
    {
        builder.Logging.AddProvider(_journal);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Sla:PollSeconds"] = "1" });
    }

    [Fact]
    public async Task Job_Events_Link_Distinct_Requests_And_Background_Work_Without_Leaking_Secrets()
    {
        const string secret = "artificial-secret-for-the-journal-test";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/jobs?diagnostic={secret}")
        {
            Content = JsonContent.Create(new { title = "Network", description = secret, category = "network", priority = "high" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ReporterToken);
        request.Headers.Add("Idempotency-Key", secret);
        request.Headers.Add(RequestJournal.HeaderName, secret);
        using var created = await _client.SendAsync(request);
        var id = (await _contract.Check(created, "/jobs", "post"))["id"]!.GetValue<string>();
        var creationId = Correlation(created);

        using var refused = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "transition", @params = new { to = "CLOSED" } });
        var refusalId = Correlation(refused);
        await Error(refused, 409, "invalid_transition", "/jobs/{id}/operations", "post");

        _database.Execute("UPDATE jobs SET reaction_due_at = now() - interval '1 minute'");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!_journal.Entries.Any(entry => entry.Get("operation") == "sla_check" &&
            entry.Get("outcome") == "succeeded"))
            await Task.Delay(50, timeout.Token);

        using var read = await _client.GetAsync($"/jobs/{id}", timeout.Token);
        var readId = Correlation(read);
        var current = await _contract.Check(read, "/jobs/{id}", "get");

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("ESCALATED", current["state"]!.GetValue<string>());
        Assert.Equal(3, new[] { creationId, refusalId, readId }.Distinct().Count());
        Assert.All(new[] { creationId, refusalId, readId }, correlation => Assert.True(Guid.TryParseExact(correlation, "N", out _)));
        AssertEvents(id, creationId, "create", "succeeded");
        AssertEvents(id, refusalId, "transition", "failed", "invalid_transition");
        AssertEvents(id, readId, "get_state", "succeeded");
        var background = AssertEvents(id, creationId, "sla_check", "succeeded");
        Assert.All(background, entry => Assert.Equal(creationId, entry.Get("creation_correlation_id")));
        Assert.Contains(_journal.Entries, entry => entry.Get("endpoint") == "GetJob" &&
            entry.Get("correlation_id") == readId && entry.Get("job_id") == id);
        Assert.All(_journal.Entries, entry =>
        {
            Assert.DoesNotContain(secret, entry.Text);
            Assert.DoesNotContain(secret, string.Join(" ", entry.Fields.Values));
            Assert.DoesNotContain(ReporterToken, entry.Text);
            Assert.DoesNotContain(OperatorToken, entry.Text);
            Assert.Null(entry.Exception);
        });
    }

    private JournalCapture.Entry[] AssertEvents(string jobId, string correlationId, string operation,
        string outcome, string? code = null)
    {
        var events = _journal.Entries.Where(entry => entry.Get("operation") == operation &&
            entry.Get("correlation_id") == correlationId && entry.Get("job_id") == jobId).ToArray();
        Assert.Equal(new[] { "started", outcome }, events.Select(entry => entry.Get("outcome")));
        Assert.Equal(LogLevel.Information, events[0].Level);
        Assert.Equal(code is null ? LogLevel.Information : LogLevel.Warning, events[1].Level);
        Assert.Equal(code, events[1].Get("error_code"));
        Assert.True(events[0].Timestamp <= events[1].Timestamp);
        return events;
    }

    private static string Correlation(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues(RequestJournal.HeaderName));
}
