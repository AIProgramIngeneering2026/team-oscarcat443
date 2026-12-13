using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using Xunit;

namespace Oscar.Sla.Infrastructure.Tests;

/// <summary>
/// Practice 6.5: the operation has a bounded retry policy
/// (docs/notification-retries.md). Only temporary failures are retried — a
/// transport error or a per-attempt timeout — up to
/// <see cref="HttpNotificationAdapter.MaxAttempts"/> and always under the overall
/// <see cref="HttpNotificationAdapter.OperationLimit"/>. A definitive refusal (a
/// non-201 status, a missing header, or an erroneous body) never retries. Because
/// the delivery is a side-effect operation, every attempt carries a stable
/// <see cref="HttpNotificationAdapter.IdempotencyHeaderName"/> key, so the provider
/// can deduplicate a request that was processed but whose response never came back.
/// </summary>
public sealed class NotificationRetryTests
{
    [Fact]
    public void Send_Retries_After_Transient_Transport_Failure_And_Succeeds()
    {
        var jobId = Guid.NewGuid();
        var stub = new ControllableStub();
        stub.Script(ControllableStub.Step.Transport("connection reset by peer"));
        using var client = new HttpClient(stub) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client, maxAttempts: 3, retryDelay: TimeSpan.Zero);

        var result = adapter.Send(jobId, "escalation", "esc-1");

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal(2, stub.Calls);
        var expectedKey = $"{jobId:N}:escalation";
        Assert.Equal(new[] { expectedKey, expectedKey }, stub.IdempotencyKeys);
    }

    [Fact]
    public void Send_Retries_After_Per_Attempt_Timeout_And_Succeeds()
    {
        var jobId = Guid.NewGuid();
        var stub = new ControllableStub();
        stub.Script(new ControllableStub.Step(Delay: TimeSpan.FromSeconds(30)));
        using var client = new HttpClient(stub)
        {
            BaseAddress = new Uri("http://notification.test"),
            Timeout = TimeSpan.FromMilliseconds(100),
        };
        var adapter = new HttpNotificationAdapter(client, maxAttempts: 3, retryDelay: TimeSpan.Zero);

        var result = adapter.Send(jobId, "escalation", "esc-1");

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal(2, stub.Calls);
        Assert.Equal(2, stub.IdempotencyKeys.Count);
        Assert.Equal(stub.IdempotencyKeys[0], stub.IdempotencyKeys[1]);
    }

    [Fact]
    public void Send_Does_Not_Retry_On_Definitive_Content_Refusal()
    {
        var stub = new ControllableStub();
        stub.Script(new ControllableStub.Step(Status: HttpStatusCode.Created, Body: """{"accepted":false,"reason":"unsupported kind"}"""));
        using var client = new HttpClient(stub) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client, maxAttempts: 3, retryDelay: TimeSpan.Zero);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractContentError, result.Error);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public void Send_Does_Not_Retry_On_Status_Refusal()
    {
        var stub = new ControllableStub();
        stub.Script(new ControllableStub.Step(Status: HttpStatusCode.BadRequest, Body: """{"accepted":false,"reason":"bad request"}"""));
        using var client = new HttpClient(stub) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client, maxAttempts: 3, retryDelay: TimeSpan.Zero);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractStatusCodeError, result.Error);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public void Send_Missing_Content_Type_Is_Definitive_And_Not_Retried()
    {
        var stub = new ControllableStub();
        stub.Script(new ControllableStub.Step(ContentType: null));
        using var client = new HttpClient(stub) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client, maxAttempts: 3, retryDelay: TimeSpan.Zero);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractHeaderError, result.Error);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public void Send_Stops_After_MaxAttempts_On_Persistent_Transport_Failure()
    {
        var stub = new ControllableStub();
        stub.Script(
            ControllableStub.Step.Transport("connection reset by peer"),
            ControllableStub.Step.Transport("connection reset by peer"),
            ControllableStub.Step.Transport("connection reset by peer"));
        using var client = new HttpClient(stub) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client, maxAttempts: 3, retryDelay: TimeSpan.Zero);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.TransportErrorCode, result.Error);
        Assert.Contains("after 3 attempts", result.Error);
        Assert.Equal(3, stub.Calls);
        Assert.Equal(3, stub.IdempotencyKeys.Count);
    }

    [Fact]
    public void Retries_Stay_Under_The_Overall_Operation_Limit()
    {
        var stub = new ControllableStub();
        stub.Script(
            new ControllableStub.Step(Delay: TimeSpan.FromSeconds(30)),
            new ControllableStub.Step(Delay: TimeSpan.FromSeconds(30)),
            new ControllableStub.Step(Delay: TimeSpan.FromSeconds(30)));
        using var client = new HttpClient(stub)
        {
            BaseAddress = new Uri("http://notification.test"),
            Timeout = TimeSpan.FromMilliseconds(150),
        };
        var adapter = new HttpNotificationAdapter(client, operationLimit: TimeSpan.FromMilliseconds(400), maxAttempts: 3, retryDelay: TimeSpan.Zero);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");
        var elapsed = stopwatch.Elapsed;

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.TransportErrorCode, result.Error);
        Assert.Contains("overall wait limit", result.Error);
        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"retries must be bounded by the overall limit, took {elapsed}");
        Assert.True(elapsed >= TimeSpan.FromMilliseconds(300), $"the limit should let retries run until it expires, took {elapsed}");
        Assert.InRange(stub.Calls, 1, 3);
    }

    [Fact]
    public void Escalation_Recovers_After_Transient_Retry_With_No_Delivery_Error()
    {
        var stub = new ControllableStub();
        stub.Script(ControllableStub.Step.Transport("temporary network failure"));
        using var client = new HttpClient(stub) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client, maxAttempts: 3, retryDelay: TimeSpan.Zero);

        var jobs = new InMemoryJobRepository();
        var job = new Job(Guid.NewGuid(), JobState.Open);
        jobs.Save(job);
        var tool = new EscalationTool(jobs, new InMemoryEscalationStore(), adapter);
        var dispatcher = new Dispatcher(new ToolRegistry(new ITool[] { tool }));

        var result = dispatcher.Dispatch(job, "escalate", new Dictionary<string, object?>
        {
            ["reason"] = "reaction_sla_breached",
        });

        Assert.True(result.Success);
        Assert.Equal(JobState.Escalated, job.State);
        Assert.Null(result.Data!["delivery_error"]);
        Assert.Equal(2, stub.Calls);
    }

    /// <summary>
    /// A controllable HTTP handler that scripts per-attempt behaviour. Each request
    /// consumes the next <see cref="Step"/>; when the script is exhausted a
    /// contract-compliant <c>201 + {"accepted":true}</c> response is returned.
    /// </summary>
    private sealed class ControllableStub : HttpMessageHandler
    {
        private readonly Queue<Step> _script = new();

        public int Calls { get; private set; }

        public List<string?> IdempotencyKeys { get; } = new();

        public void Script(params Step[] steps)
        {
            foreach (var step in steps)
                _script.Enqueue(step);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            IdempotencyKeys.Add(request.Headers.TryGetValues(HttpNotificationAdapter.IdempotencyHeaderName, out var values)
                ? values.FirstOrDefault()
                : null);

            var step = _script.Count > 0 ? _script.Dequeue() : Step.Ok();
            if (step.Delay is TimeSpan delay)
                await Task.Delay(delay, cancellationToken);
            if (step.Exception is not null)
                throw step.Exception;

            var message = new HttpResponseMessage(step.Status)
            {
                Content = new StringContent(step.Body, Encoding.UTF8),
            };
            message.Content.Headers.ContentType = step.ContentType is null
                ? null
                : MediaTypeHeaderValue.Parse(step.ContentType);
            return message;
        }

        public sealed record Step(
            Exception? Exception = null,
            HttpStatusCode Status = HttpStatusCode.Created,
            string Body = """{"accepted":true}""",
            string? ContentType = "application/json",
            TimeSpan? Delay = null)
        {
            public static Step Ok() => new();

            public static Step Transport(string message) => new(new HttpRequestException(message));
        }
    }
}
