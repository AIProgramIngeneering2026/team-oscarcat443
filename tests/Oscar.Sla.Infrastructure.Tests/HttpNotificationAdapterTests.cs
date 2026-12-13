using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;

namespace Oscar.Sla.Infrastructure.Tests;

/// <summary>
/// Practice 6.3: a response that satisfies the HTTP contract (status and the
/// Content-Type header) may still carry erroneous content. The adapter must reject
/// such a body with <see cref="HttpNotificationAdapter.ContractContentErrorCode"/>,
/// and the project must surface a delivery error instead of reporting a silent
/// success (docs/notification-content-regression.md).
///
/// The regression is demonstrated on the version of the adapter without the content
/// check: the tests below are red, then turn green once the check is added.
/// </summary>
public sealed class HttpNotificationAdapterTests
{
    [Fact]
    public void Send_WithValidStatusAndHeaders_ButDecliningContent_ReturnsContentContractError()
    {
        var service = new StubNotificationProvider { Body = """{"accepted":false,"reason":"provider refused the kind"}""" };
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractContentErrorCode, result.Error);
        Assert.Contains("accepted", result.Error);
    }

    [Fact]
    public void Send_WithValidStatusAndHeaders_ButMissingAcceptField_ReturnsContentContractError()
    {
        var service = new StubNotificationProvider { Body = """{"delivered":true}""" };
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractContentErrorCode, result.Error);
    }

    [Fact]
    public void Escalation_WithValidStatusAndHeaders_ButDecliningContent_ReportsDeliveryError_AndKeepsEscalation()
    {
        var service = new StubNotificationProvider { Body = """{"accepted":false,"reason":"unsupported kind"}""" };
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var jobs = new InMemoryJobRepository();
        var job = new Job(Guid.NewGuid(), JobState.Open);
        jobs.Save(job);
        var escalations = new InMemoryEscalationStore();
        var dispatcher = new Dispatcher(new ToolRegistry(new ITool[]
        {
            new EscalationTool(jobs, escalations, adapter),
        }));

        var result = dispatcher.Dispatch(job, "escalate", new Dictionary<string, object?>
        {
            ["reason"] = "reaction_sla_breached",
        });

        Assert.True(result.Success);
        Assert.Equal(JobState.Escalated, job.State);
        Assert.Equal(1, escalations.Count);
        var deliveryError = Assert.IsType<string>(result.Data!["delivery_error"]);
        Assert.StartsWith(HttpNotificationAdapter.ContractContentErrorCode, deliveryError);
    }

    [Fact]
    public void Escalation_WithSilentProvider_CompletesByAttemptTimeout_AndKeepsEscalation()
    {
        var service = new StubNotificationProvider { Delay = TimeSpan.FromSeconds(30) };
        using var client = new HttpClient(service)
        {
            BaseAddress = new Uri("http://notification.test"),
            Timeout = TimeSpan.FromMilliseconds(150),
        };
        var adapter = new HttpNotificationAdapter(client, operationLimit: TimeSpan.FromSeconds(5));

        var jobs = new InMemoryJobRepository();
        var job = new Job(Guid.NewGuid(), JobState.Open);
        jobs.Save(job);
        var escalations = new InMemoryEscalationStore();
        var dispatcher = new Dispatcher(new ToolRegistry(new ITool[]
        {
            new EscalationTool(jobs, escalations, adapter),
        }));

        var stopwatch = Stopwatch.StartNew();
        var result = dispatcher.Dispatch(job, "escalate", new Dictionary<string, object?>
        {
            ["reason"] = "reaction_sla_breached",
        });
        var elapsed = stopwatch.Elapsed;

        Assert.True(result.Success);
        Assert.Equal(JobState.Escalated, job.State);
        Assert.Equal(1, escalations.Count);
        var deliveryError = Assert.IsType<string>(result.Data!["delivery_error"]);
        Assert.StartsWith(HttpNotificationAdapter.TransportErrorCode, deliveryError);
        Assert.Contains("attempt timed out", deliveryError);
        Assert.True(elapsed < adapter.OperationLimit,
            $"the per-attempt timeout must fire before the {adapter.OperationLimit.TotalSeconds:0}s overall limit, took {elapsed.TotalMilliseconds:0}ms");
        Assert.True(elapsed < TimeSpan.FromSeconds(10),
            $"a silent provider must not block for its full delay, took {elapsed.TotalMilliseconds:0}ms");
    }

    [Fact]
    public void Send_WithSilentProvider_CompletesByOverallWaitLimit()
    {
        var service = new StubNotificationProvider { Delay = TimeSpan.FromSeconds(30) };
        using var client = new HttpClient(service)
        {
            BaseAddress = new Uri("http://notification.test"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var adapter = new HttpNotificationAdapter(client, operationLimit: TimeSpan.FromMilliseconds(500));

        var stopwatch = Stopwatch.StartNew();
        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");
        var elapsed = stopwatch.Elapsed;

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.TransportErrorCode, result.Error);
        Assert.Contains("overall wait limit", result.Error);
        Assert.True(elapsed >= TimeSpan.FromMilliseconds(250),
            $"the overall limit must let the slow attempt run until it expires, took {elapsed.TotalMilliseconds:0}ms");
        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"a silent provider must not outlive the overall wait limit, took {elapsed.TotalMilliseconds:0}ms");
    }

    private sealed class StubNotificationProvider : HttpMessageHandler
    {
        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.Created;

        public string Body { get; set; } = """{"accepted":true}""";

        public TimeSpan? Delay { get; set; }

        public int Calls { get; private set; }

        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            if (request.Content is not null)
                LastBody = await request.Content.ReadAsStringAsync(cancellationToken);

            if (Delay is TimeSpan delay)
                await Task.Delay(delay, cancellationToken);

            var message = new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(Body, Encoding.UTF8),
            };
            message.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(HttpNotificationAdapter.ExpectedContentType);
            return message;
        }
    }
}
