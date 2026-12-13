using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Oscar.Sla.Core.Storage;

namespace Oscar.Sla.Infrastructure;

/// <summary>
/// Sends notifications to the external provider over HTTP and checks the response
/// against docs/notification-contract.md: status <see cref="ExpectedStatusCode"/>,
/// the required <see cref="ExpectedContentType"/> header, and the body content
/// (<c>accepted: true</c>). The provider address is taken from
/// <see cref="HttpClient.BaseAddress"/> and can be substituted in tests.
///
/// Waiting is bounded by two limits: each HTTP attempt is cut off by
/// <see cref="HttpClient.Timeout"/>, and the whole operation by
/// <see cref="OperationLimit"/> added on top of it. A transport failure or a
/// contract violation never throws; it becomes a failed
/// <see cref="NotificationResult"/> with a defined error (a code is the first
/// word of <see cref="NotificationResult.Error"/>).
/// </summary>
public sealed class HttpNotificationAdapter : INotificationAdapter
{
    public const string EndpointPath = "/notifications";

    public const string ExpectedContentType = "application/json";

    public static readonly HttpStatusCode ExpectedStatusCode = HttpStatusCode.Created;

    public const string TransportErrorCode = "notification_transport_failed";

    public const string ContractStatusCodeError = "notification_contract_status_code";

    public const string ContractHeaderError = "notification_contract_header";

    public const string ContractContentError = "notification_contract_content";

    private static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan DefaultOperationLimit = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;

    private readonly TimeSpan _operationLimit;

    public HttpNotificationAdapter(HttpClient http, TimeSpan? operationLimit = null)
    {
        _http = http;
        if (http.BaseAddress is null)
            throw new ArgumentException("BaseAddress must be set so the dependency address can be substituted", nameof(http));
        _operationLimit = operationLimit ?? DefaultOperationLimit;
    }

    public HttpNotificationAdapter(Uri baseAddress, TimeSpan? attemptTimeout = null, TimeSpan? operationLimit = null)
        : this(new HttpClient
        {
            BaseAddress = baseAddress,
            Timeout = attemptTimeout ?? DefaultAttemptTimeout,
        }, operationLimit)
    {
    }

    public TimeSpan OperationLimit => _operationLimit;

    public NotificationResult Send(Guid jobId, string kind, string payload)
    {
        try
        {
            return SendCore(jobId, kind, payload)
                .WaitAsync(_operationLimit)
                .GetAwaiter()
                .GetResult();
        }
        catch (TimeoutException)
        {
            return new NotificationResult(false,
                $"{TransportErrorCode}: notification operation exceeded the overall wait limit of {_operationLimit.TotalSeconds:0.#}s");
        }
        catch (OperationCanceledException)
        {
            return new NotificationResult(false, $"{TransportErrorCode}: notification attempt timed out");
        }
        catch (HttpRequestException)
        {
            return new NotificationResult(false, $"{TransportErrorCode}: notification service is unreachable");
        }
    }

    private async Task<NotificationResult> SendCore(Guid jobId, string kind, string payload)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, EndpointPath)
        {
            Content = JsonContent.Create(new Dictionary<string, object?>
            {
                ["job_id"] = jobId,
                ["kind"] = kind,
                ["payload"] = payload,
            }),
        };

        using var response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
            .ConfigureAwait(false);

        if (response.StatusCode != ExpectedStatusCode)
        {
            var snippet = await ReadBodySnippet(response).ConfigureAwait(false);
            return new NotificationResult(false,
                $"{ContractStatusCodeError}: expected {ExpectedStatusCode}, " +
                $"got {(int)response.StatusCode} {response.StatusCode}{snippet}");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !string.Equals(mediaType, ExpectedContentType, StringComparison.OrdinalIgnoreCase))
        {
            return new NotificationResult(false,
                $"{ContractHeaderError}: expected Content-Type: {ExpectedContentType}, " +
                $"got '{mediaType ?? "<missing>"}'");
        }

        if (!await IsAccepted(response).ConfigureAwait(false))
        {
            var snippet = await ReadBodySnippet(response).ConfigureAwait(false);
            return new NotificationResult(false,
                $"{ContractContentError}: expected body {{\"accepted\":true}}, got{snippet}");
        }

        return new NotificationResult(true, null);
    }

    private static async Task<bool> IsAccepted(HttpResponseMessage response)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("accepted", out var accepted) &&
                accepted.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<string> ReadBodySnippet(HttpResponseMessage response)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var text = string.IsNullOrWhiteSpace(body) ? "<empty>" : body;
            return text.Length > 100 ? $" body(clipped): {text[..100]}..." : $" body: {text}";
        }
        catch (Exception)
        {
            return " body: <unreadable>";
        }
    }
}
