using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Oscar.Sla.Core.Storage;

namespace Oscar.Sla.Infrastructure;

/// <summary>
/// Sends escalation notifications to the external provider over HTTP and checks
/// the response against docs/notification-contract.md: status
/// <see cref="ExpectedStatusCode"/>, the required <see cref="ExpectedContentType"/>
/// header, and the body content (<c>accepted: true</c>). The provider address is
/// taken from <see cref="HttpClient.BaseAddress"/> and can be substituted for tests.
///
/// Waiting is bounded by two limits: a single HTTP attempt is cut off by
/// <see cref="HttpClient.Timeout"/>, and the whole operation by
/// <see cref="OperationLimit"/> in addition. A transport failure or a contract
/// violation never throws; it becomes a failed <see cref="NotificationResult"/>
/// with a defined error whose leading code is the first word.
/// </summary>
public sealed class HttpNotificationAdapter : INotificationAdapter
{
    public const string EndpointPath = "/notifications";

    public const string ExpectedContentType = "application/json";

    public static readonly HttpStatusCode ExpectedStatusCode = HttpStatusCode.Created;

    public const string TransportErrorCode = "notification_transport_failed";

    public const string ContractStatusErrorCode = "notification_contract_status";

    public const string ContractHeaderErrorCode = "notification_contract_header";

    public const string ContractContentErrorCode = "notification_contract_content";

    private static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan DefaultOperationLimit = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;

    private readonly TimeSpan _operationLimit;

    public HttpNotificationAdapter(HttpClient http, TimeSpan? operationLimit = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        if (http.BaseAddress is null)
        {
            throw new ArgumentException(
                "BaseAddress must be set so the provider address can be substituted for tests.", nameof(http));
        }

        _operationLimit = operationLimit ?? DefaultOperationLimit;
    }

    public HttpNotificationAdapter(Uri baseAddress)
        : this(new HttpClient { BaseAddress = baseAddress, Timeout = DefaultAttemptTimeout })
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
            return Error(TransportErrorCode,
                $"notification operation exceeded the overall wait limit of {_operationLimit.TotalSeconds:0.#}s");
        }
        catch (OperationCanceledException)
        {
            return Error(TransportErrorCode, "notification attempt timed out");
        }
        catch (HttpRequestException)
        {
            return Error(TransportErrorCode, "notification service is unreachable");
        }
    }

    private static NotificationResult Error(string code, string message) => new(false, $"{code}: {message}");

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

        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        if (response.StatusCode != ExpectedStatusCode)
        {
            return Error(ContractStatusErrorCode,
                $"expected {ExpectedStatusCode}, got {(int)response.StatusCode} {response.StatusCode}{BodySnippet(body)}");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.Equals(mediaType, ExpectedContentType, StringComparison.OrdinalIgnoreCase))
        {
            return Error(ContractHeaderErrorCode,
                $"expected Content-Type: {ExpectedContentType}, got '{mediaType ?? "<missing>"}'");
        }

        if (!IsAccepted(body))
        {
            return Error(ContractContentErrorCode,
                $"body must confirm acceptance (\"accepted\": true), got {BodySnippet(body)}");
        }

        return new NotificationResult(true, null);
    }

    private static bool IsAccepted(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("accepted", out var accepted)
                && accepted.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string BodySnippet(string body)
    {
        var text = string.IsNullOrWhiteSpace(body) ? "<empty>" : body;
        return text.Length > 100 ? $" body (clipped): {text[..100]}..." : $" body: {text}";
    }
}
