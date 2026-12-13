using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Oscar.Sla.Infrastructure;

namespace Oscar.Sla.Testing;

/// <summary>
/// Practice 6.6: a controllable fake of the external notification provider that
/// runs as a real HTTP service (Kestrel) on a random loopback port. It implements
/// the contract endpoint <see cref="HttpNotificationAdapter.EndpointPath"/> and a
/// control plane (<c>/__control/responses</c>, <c>/__control/state</c>) that lets
/// a test reproduce a successful response and every failure mode of the provider:
/// wrong status, missing/wrong <c>Content-Type</c>, a body that does not confirm
/// acceptance, a slow/hung response, and a sequence of retryable faults.
///
/// Because the fake starts in-process on a random port and needs no credentials,
/// the contract tests that use it run from a clean clone (see
/// docs/notification-fake.md) and in CI without any access to the real provider.
/// </summary>
public sealed class FakeNotificationApi : IAsyncDisposable
{
    private readonly WebApplication _app;

    private readonly SemaphoreSlim _gate = new(1, 1);

    private NotificationBehavior _default = new();

    private readonly Queue<NotificationBehavior> _faults = new();

    private readonly List<FakeNotificationMessage> _received = new();

    private Uri _baseUri = null!;

    private FakeNotificationApi(WebApplication app) => _app = app;

    /// <summary>Base address of the running fake, e.g. <c>http://127.0.0.1:xxxxx</c>.</summary>
    public Uri BaseUri => _baseUri;

    /// <summary>
    /// Starts the fake on a random loopback port. In tests this is the substituted
    /// dependency address: <c>new HttpClient { BaseAddress = fake.BaseUri }</c>.
    /// </summary>
    public static FakeNotificationApi Start()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var app = builder.Build();
        var api = new FakeNotificationApi(app);

        app.MapPost(HttpNotificationAdapter.EndpointPath, api.HandleNotification);
        app.MapGet("/__control/state", api.HandleState);
        app.MapPost("/__control/responses", api.HandleControl);

        app.StartAsync().GetAwaiter().GetResult();

        api._baseUri = new Uri(app.Urls.First());
        return api;
    }

    /// <summary>
    /// Configures behaviour of the contract endpoint. <paramref name="queue"/>
    /// behaviours are consumed one per request (used to reproduce a transient
    /// failure followed by a successful retry); once the queue is empty the
    /// <paramref name="defaultBehavior"/> applies to every request.
    /// </summary>
    public async Task ConfigureAsync(NotificationBehavior? defaultBehavior = null, params NotificationBehavior[] queue)
    {
        await _gate.WaitAsync();
        try
        {
            if (defaultBehavior is not null)
                _default = defaultBehavior;
            foreach (var behavior in queue)
                _faults.Enqueue(behavior);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Resets the fake to its default behaviour and clears recorded calls.</summary>
    public async Task ResetAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _default = new NotificationBehavior();
            _faults.Clear();
            _received.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Number of requests the contract endpoint has received.</summary>
    public async Task<int> CallsAsync()
    {
        var state = await GetStateAsync();
        return state.Calls;
    }

    /// <summary>Requests recorded by the contract endpoint (used by tests to assert the wire contract).</summary>
    public async Task<IReadOnlyList<FakeNotificationMessage>> GetReceivedAsync()
    {
        var state = await GetStateAsync();
        return state.Received;
    }

    private async Task HandleNotification(HttpContext context)
    {
        NotificationBehavior behavior;
        await _gate.WaitAsync(context.RequestAborted);
        try
        {
            var body = await new StreamReader(context.Request.Body).ReadToEndAsync(context.RequestAborted);
            _received.Add(new FakeNotificationMessage(
                body,
                context.Request.Headers[HttpNotificationAdapter.IdempotencyHeaderName].FirstOrDefault(),
                context.Request.Headers.ContentType.ToString()));
            behavior = _faults.Count > 0 ? _faults.Dequeue() : _default;
        }
        finally
        {
            _gate.Release();
        }

        if (behavior.DelayMs > 0)
            await Task.Delay(behavior.DelayMs, context.RequestAborted);

        context.Response.StatusCode = behavior.Status;
        if (behavior.ContentType is not null)
            context.Response.ContentType = behavior.ContentType;
        await context.Response.WriteAsync(behavior.Body, context.RequestAborted);
    }

    private async Task HandleControl(HttpContext context)
    {
        using var document = await JsonDocument.ParseAsync(context.Request.Body);

        NotificationBehavior? defaultBehavior = null;
        var queue = new List<NotificationBehavior>();
        var root = document.RootElement;

        if (root.TryGetProperty("default", out var d) && d.ValueKind == JsonValueKind.Object)
            defaultBehavior = d.Deserialize<NotificationBehavior>(JsonOptions);
        if (root.TryGetProperty("queue", out var q) && q.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in q.EnumerateArray())
            {
                var parsed = element.Deserialize<NotificationBehavior>(JsonOptions);
                if (parsed is not null)
                    queue.Add(parsed);
            }
        }

        await ConfigureAsync(defaultBehavior, queue.ToArray());
        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private async Task HandleState(HttpContext context)
    {
        await _gate.WaitAsync(context.RequestAborted);
        try
        {
            var state = new FakeNotificationState(_received.Count, _received.ToArray());
            await context.Response.WriteAsJsonAsync(state);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<FakeNotificationState> GetStateAsync()
    {
        await _gate.WaitAsync();
        try
        {
            return new FakeNotificationState(_received.Count, _received.ToArray());
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
}

/// <summary>Behaviour the fake applies to a single <c>/notifications</c> request.</summary>
public sealed record NotificationBehavior(
    int Status = 201,
    string? ContentType = "application/json",
    string Body = """{"accepted":true}""",
    int DelayMs = 0);

/// <summary>One request the contract endpoint received.</summary>
public sealed record FakeNotificationMessage(string Body, string? IdempotencyKey, string? ContentTypeHeader);

/// <summary>Snapshot of the fake's history used by tests to assert what was sent.</summary>
public sealed record FakeNotificationState(int Calls, IReadOnlyList<FakeNotificationMessage> Received);
