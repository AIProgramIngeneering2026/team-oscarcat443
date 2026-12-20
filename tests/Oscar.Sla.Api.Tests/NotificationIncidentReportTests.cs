using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Oscar.Sla.Testing;
using Xunit.Abstractions;

namespace Oscar.Sla.Api.Tests;

public sealed class NotificationIncidentReportTests(PostgreSqlFixture fixture, ITestOutputHelper output)
    : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    private readonly JournalCapture _journal = new();
    private FakeNotificationApi? _fake;

    protected override void Configure(WebApplicationBuilder builder)
    {
        _fake = FakeNotificationApi.Start();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:Endpoint"] = _fake.BaseUri.ToString(),
        });
        builder.Logging.AddProvider(_journal);
    }

    [Fact]
    public async Task Provider_Timeout_Is_Logged_Without_Rolling_Back_The_Escalation()
    {
        await _fake!.ConfigureAsync(new NotificationBehavior(DelayMs: 12000));
        var id = await CreateId();
        using var response = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "escalate", @params = new { reason = "reaction_sla_breached" } });
        var correlation = Assert.Single(response.Headers.GetValues(RequestJournal.HeaderName));
        using var read = await _client.GetAsync($"/jobs/{id}");
        var job = await _contract.Check(read, "/jobs/{id}", "get");
        var providerCalls = await _fake.CallsAsync();
        using var session = _database.Store.Open();
        var history = session.Find(Guid.Parse(id))!.Events;
        var events = _journal.Entries.Where(entry => entry.Get("correlation_id") == correlation &&
            entry.Get("job_id") == id && entry.Get("operation") is not null).ToArray();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ESCALATED", job["state"]!.GetValue<string>());
        Assert.InRange(providerCalls, 1, Infrastructure.HttpNotificationAdapter.DefaultMaxAttempts);
        Assert.Contains(history, entry => entry.Kind == "notification_failed");
        Assert.DoesNotContain(history, entry => entry.Kind == "notification_sent");
        Assert.Collection(events,
            entry => Check(entry, "escalate", "started"),
            entry => Check(entry, "deliver_notification", "started"),
            entry => Check(entry, "deliver_notification", "failed", "notification_delivery_failed"),
            entry => Check(entry, "escalate", "succeeded"));

        foreach (var entry in events)
            output.WriteLine(JsonSerializer.Serialize(new
            {
                timestamp = entry.Timestamp,
                level = entry.Level.ToString(),
                correlation_id = correlation,
                job_id = id,
                operation = entry.Get("operation"),
                outcome = entry.Get("outcome"),
                error_code = entry.Get("error_code"),
            }));
        output.WriteLine($"HTTP {(int)response.StatusCode}; state={job["state"]}; fake_calls={providerCalls}");
    }

    private static void Check(JournalCapture.Entry entry, string operation, string outcome, string? errorCode = null)
    {
        Assert.Equal(operation, entry.Get("operation"));
        Assert.Equal(outcome, entry.Get("outcome"));
        Assert.Equal(errorCode, entry.Get("error_code"));
    }

    public override async Task DisposeAsync()
    {
        try
        {
            await base.DisposeAsync();
        }
        finally
        {
            if (_fake is not null)
                await _fake.DisposeAsync();
        }
    }
}
