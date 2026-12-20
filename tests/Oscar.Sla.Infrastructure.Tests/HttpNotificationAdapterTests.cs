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
/// Practice 6.1 and 6.2: the escalate operation reaches the external notification
/// service only through the INotificationAdapter seam, the provider address is
/// substituted for the test, and the adapter enforces the provider contract
/// (docs/notification-contract.md) on the HTTP response.
/// Practice 6.3: a response with a valid status and headers may still carry
/// erroneous content — the adapter rejects a body that does not confirm
/// acceptance, and the project sees a delivery error instead of a success.
/// Practice 6.4: the operation runs under a per-attempt timeout and an overall
/// wait limit, so a hung provider completes the project operation with an error
/// instead of blocking it.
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
        Assert.StartsWith(HttpNotificationAdapter.ContractStatusCodeError, result.Error);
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
        Assert.StartsWith(HttpNotificationAdapter.ContractHeaderError, result.Error);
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
        Assert.StartsWith(HttpNotificationAdapter.ContractHeaderError, result.Error);
        Assert.Contains("text/plain", result.Error);
    }

    [Fact]
    public void Readable_Body_With_Valid_Contract_But_Declining_Content_Is_Contract_Content_Error()
    {
        var service = new StubNotificationProvider
        {
            Body = """{"accepted":false,"reason":"unsupported kind"}""",
        };
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractContentError, result.Error);
        Assert.Contains("accepted", result.Error);
    }

    [Fact]
    public void Readable_Body_With_Valid_Contract_But_Wrong_Shape_Is_Contract_Content_Error()
    {
        var service = new StubNotificationProvider
        {
            Body = """{"delivered":true}""",
        };
        using var client = new HttpClient(service) { BaseAddress = new Uri("http://notification.test") };
        var adapter = new HttpNotificationAdapter(client);

        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.ContractContentError, result.Error);
    }

    [Fact]
    public void Escalation_With_Valid_Http_But_Declining_Content_Reports_Delivery_Error()
    {
        var service = new StubNotificationProvider
        {
            Body = """{"accepted":false,"reason":"unsupported kind"}""",
        };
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
        var deliveryError = Assert.IsType<string>(result.Data!["delivery_error"]);
        Assert.StartsWith(HttpNotificationAdapter.ContractContentError, deliveryError);
    }

    [Fact]
    public void Escalation_With_Contract_Violation_Reports_Delivery_Error_And_Keeps_State()
    {
        var service = new StubNotificationProvider
        {
            StatusCode = HttpStatusCode.InternalServerError,
            Body = """{"accepted":false,"reason":"boom"}""",
        };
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
        var deliveryError = Assert.IsType<string>(result.Data!["delivery_error"]);
        Assert.StartsWith(HttpNotificationAdapter.ContractStatusCodeError, deliveryError);
    }

    [Fact]
    public void Escalation_With_Hung_Provider_Fails_By_Attempt_Timeout_And_Keeps_State()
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
        var tool = new EscalationTool(jobs, new InMemoryEscalationStore(), adapter);
        var dispatcher = new Dispatcher(new ToolRegistry(new ITool[] { tool }));

        var result = dispatcher.Dispatch(job, "escalate", new Dictionary<string, object?>
        {
            ["reason"] = "reaction_sla_breached",
        });

        Assert.True(result.Success);
        Assert.Equal(JobState.Escalated, job.State);
        var deliveryError = Assert.IsType<string>(result.Data!["delivery_error"]);
        Assert.StartsWith(HttpNotificationAdapter.TransportErrorCode, deliveryError);
        Assert.Contains("attempt timed out", deliveryError);
        Assert.Equal(HttpNotificationAdapter.DefaultMaxAttempts, service.Calls);
        Assert.Equal(service.Calls, service.CancelledCalls);
    }

    [Fact]
    public void Send_With_Silent_Provider_Fails_By_Overall_Wait_Limit()
    {
        var service = new StubNotificationProvider { Delay = TimeSpan.FromSeconds(30) };
        using var client = new HttpClient(service)
        {
            BaseAddress = new Uri("http://notification.test"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var adapter = new HttpNotificationAdapter(client, operationLimit: TimeSpan.FromMilliseconds(300));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = adapter.Send(Guid.NewGuid(), "escalation", "esc-1");
        var elapsed = stopwatch.Elapsed;

        Assert.False(result.Success);
        Assert.StartsWith(HttpNotificationAdapter.TransportErrorCode, result.Error);
        Assert.Contains("overall wait limit", result.Error);
        Assert.True(elapsed >= TimeSpan.FromMilliseconds(250), $"overall limit should keep the attempt running until it expires, took {elapsed}");
        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"operation must not outlive the overall limit, took {elapsed}");
    }

    private sealed class StubNotificationProvider : HttpMessageHandler
    {
        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.Created;

        public string? ContentType { get; set; } = "application/json";

        public string Body { get; set; } = """{"accepted":true}""";

        public TimeSpan? Delay { get; set; }

        public int Calls { get; private set; }

        public int CancelledCalls { get; private set; }

        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            if (request.Content is not null)
                LastBody = await request.Content.ReadAsStringAsync(cancellationToken);

            if (Delay is TimeSpan delay)
            {
                try
                {
                    await Task.Delay(delay, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    CancelledCalls++;
                    throw;
                }
            }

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
