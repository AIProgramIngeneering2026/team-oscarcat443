using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using Xunit;

namespace Oscar.Sla.Infrastructure.Tests;

/// <summary>
/// Practice 6.1-6.4: the escalate operation reaches the external notification
/// service only through the INotificationAdapter seam, the provider address is
/// substituted for the test, and the adapter enforces the provider contract
/// (docs/notification-contract.md) on the HTTP response: status, the required
/// Content-Type header, and the body content.
///
/// Practice 6.3 highlights the content check as a regression: a response with
/// valid status and headers may still carry erroneous content. The adapter must
/// reject such a body with <see cref="HttpNotificationAdapter.ContractContentErrorCode"/>,
/// and the project must surface a delivery error instead of reporting a silent
/// success (docs/notification-content-regression.md).
///
/// Practice 6.4: waiting is bounded both per attempt by <see cref="HttpClient.Timeout"/>
/// and for the whole operation by <see cref="HttpNotificationAdapter.OperationLimit"/>.
/// </summary>
public sealed class HttpNotificationAdapterTests
{
    [Fact]
    public void Escalation_Through_Http_Adapter_Succeeds_When_Provider_Meets_Contract()
    {
        var service = new StubNotificationProvider();
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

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
        Assert.Equal(1, service.Calls);

        var request = Assert.IsType<HttpRequestMessage>(service.LastRequest);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(HttpNotificationAdapter.EndpointPath, request.RequestUri!.AbsolutePath);
        using var document = JsonDocument.Parse(service.LastBody!);
        Assert.Equal(job.Id, document.RootElement.GetProperty("job_id").GetGuid());
        Assert.Equal("escalation", document.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public void Send_Returns_Success_For_Contract_Compliant_Response()
    {
        var service = new StubNotificationProvider();
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.True(result.Success);
        Assert.Null(result.Error);
    }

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
    public void Readable_Body_With_Wrong_Status_Is_Contract_Status_Code_Error()
    {
        var service = new StubNotificationProvider
        {
            StatusCode = HttpStatusCode.OK,
            Body = """{"accepted":true}""",
        };
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractStatusErrorCode, result.Error);
        Assert.Contains("200", result.Error);
        Assert.Contains("accepted", result.Error);
    }

    [Fact]
    public void Missing_Content_Type_Header_Is_Contract_Header_Error()
    {
        var service = new StubNotificationProvider { ContentType = null };
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractHeaderErrorCode, result.Error);
        Assert.Contains("<missing>", result.Error);
    }

    [Fact]
    public void Wrong_Content_Type_Header_Is_Contract_Header_Error()
    {
        var service = new StubNotificationProvider { ContentType = "text/plain" };
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractHeaderErrorCode, result.Error);
        Assert.Contains("text/plain", result.Error);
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

        public string? ContentType { get; set; } = "application/json";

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
            message.Content.Headers.ContentType = ContentType is null
                ? null
                : MediaTypeHeaderValue.Parse(ContentType);
            return message;
        }
    }
}
