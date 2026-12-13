using System.Net;
using System.Text.Json;
using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using Oscar.Sla.Testing;
using Xunit;

namespace Oscar.Sla.Infrastructure.Tests;

/// <summary>
/// Practice 6.6: the external notification provider is replaced by a controllable
/// fake HTTP service (<see cref="FakeNotificationApi"/>) that starts in-process on a
/// random port. The contract tests below dial the real HTTP endpoint of the fake,
/// so they reproduce a successful response and every failure mode of the provider
/// from a clean clone — no provider credentials are needed (docs/notification-fake.md).
/// The same tests run in CI through <c>dotnet test</c>.
/// </summary>
public sealed class NotificationContractIntegrationTests : IAsyncLifetime
{
    private FakeNotificationApi _fake = null!;

    private HttpClient _client = null!;

    private HttpNotificationAdapter _adapter = null!;

    public Task InitializeAsync()
    {
        _fake = FakeNotificationApi.Start();
        _client = new HttpClient { BaseAddress = _fake.BaseUri, Timeout = TimeSpan.FromSeconds(3) };
        _adapter = new HttpNotificationAdapter(_client, operationLimit: TimeSpan.FromSeconds(10));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _fake.DisposeAsync();
    }

    [Fact]
    public async Task Contract_Success_Over_Fake_Post_Succeeds()
    {
        var jobId = Guid.NewGuid();

        var result = _adapter.Send(jobId, "escalation", "esc-1");

        Assert.True(result.Success);
        Assert.Null(result.Error);

        var call = Assert.Single(await _fake.GetReceivedAsync());
        Assert.Equal($"{jobId:N}:escalation", call.IdempotencyKey);
        using var document = JsonDocument.Parse(call.Body);
        Assert.Equal(jobId, document.RootElement.GetProperty("job_id").GetGuid());
        Assert.Equal("escalation", document.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Escalation_Over_Fake_Ends_Escalated_With_No_Delivery_Error()
    {
        var jobs = new InMemoryJobRepository();
        var job = new Job(Guid.NewGuid(), JobState.Open);
        jobs.Save(job);
        var tool = new EscalationTool(jobs, new InMemoryEscalationStore(), _adapter);
        var dispatcher = new Dispatcher(new ToolRegistry(new ITool[] { tool }));

        var result = dispatcher.Dispatch(job, "escalate", new Dictionary<string, object?>
        {
            ["reason"] = "reaction_sla_breached",
        });

        Assert.True(result.Success);
        Assert.Equal(JobState.Escalated, job.State);
        Assert.Null(result.Data!["delivery_error"]);
        Assert.Equal(1, await _fake.CallsAsync());
    }

    [Fact]
    public async Task Contract_Test_With_Wrong_Status_Over_Fake_Is_Status_Code_Error()
    {
        await _fake.ConfigureAsync(defaultBehavior: new NotificationBehavior(Status: 200, Body: """{"accepted":true}"""));

        var result = _adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractStatusCodeError, result.Error);
        Assert.Equal(1, await _fake.CallsAsync());
    }

    [Fact]
    public async Task Contract_Test_With_Missing_Content_Type_Over_Fake_Is_Header_Error()
    {
        await _fake.ConfigureAsync(defaultBehavior: new NotificationBehavior(ContentType: null));

        var result = _adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractHeaderError, result.Error);
        Assert.Equal(1, await _fake.CallsAsync());
    }

    [Fact]
    public async Task Contract_Test_With_Declined_Content_Over_Fake_Is_Content_Error()
    {
        await _fake.ConfigureAsync(defaultBehavior: new NotificationBehavior(Body: """{"accepted":false,"reason":"unsupported kind"}"""));

        var result = _adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractContentError, result.Error);
        Assert.Equal(1, await _fake.CallsAsync());
    }

    [Fact]
    public async Task Transient_Slow_Response_Over_Fake_Is_Retried_And_Succeeds()
    {
        await _fake.ConfigureAsync(queue: new NotificationBehavior(DelayMs: 60_000));

        using var slowClient = new HttpClient
        {
            BaseAddress = _fake.BaseUri,
            Timeout = TimeSpan.FromMilliseconds(300),
        };
        var adapter = new HttpNotificationAdapter(slowClient, operationLimit: TimeSpan.FromSeconds(10), retryDelay: TimeSpan.Zero);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.True(result.Success);
        Assert.Equal(2, await _fake.CallsAsync());
        var received = await _fake.GetReceivedAsync();
        Assert.Equal(received[0].IdempotencyKey, received[1].IdempotencyKey);
    }

    [Fact]
    public async Task Contract_Refusal_Over_Fake_Is_Not_Retried()
    {
        await _fake.ConfigureAsync(defaultBehavior: new NotificationBehavior(Status: (int)HttpStatusCode.BadRequest, Body: """{"accepted":false,"reason":"bad kind"}"""));

        var result = _adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractStatusCodeError, result.Error);
        Assert.Equal(1, await _fake.CallsAsync());
    }
}
