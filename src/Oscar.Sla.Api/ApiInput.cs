using System.Text;
using System.Text.Json;
using Oscar.Sla.Core;

namespace Oscar.Sla.Api;

public static class ApiInput
{
    public const int BodyLimit = 64 * 1024;
    private static readonly string[] Priorities = ["low", "medium", "high", "critical"];
    private static readonly string[] States = ["OPEN", "IN_PROGRESS", "ESCALATED", "RESOLVED", "CLOSED", "CANCELLED"];

    public static async Task<JsonDocument> Read(HttpRequest request)
    {
        if (!string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
            throw new ApiInputException(415, "unsupported_media_type", "Content-Type must be application/json");
        if (request.ContentLength > BodyLimit)
            throw TooLarge();
        var buffer = new byte[BodyLimit + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var count = await request.Body.ReadAsync(buffer.AsMemory(length), request.HttpContext.RequestAborted);
            if (count == 0)
                break;
            length += count;
        }
        if (length > BodyLimit)
            throw TooLarge();
        try
        {
            var document = JsonDocument.Parse(buffer.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 32 });
            try
            {
                RejectDuplicates(document.RootElement);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }
        catch (JsonException)
        {
            throw new ApiInputException(400, "invalid_params", "Body must be valid JSON");
        }
    }

    public static Guid Id(string value) => Guid.TryParseExact(value, "D", out var id)
        ? id : throw Invalid("id", "Expected a UUID");

    public static DecisionRequest Decision(JsonElement body)
    {
        Object(body, ["choice", "comment"]);
        var choice = Choice(body, "choice", ["accept", "reject"]);
        var comment = Text(body, "comment", 1000)!;
        if (comment.Contains('\0'))
            throw Invalid("comment", "NUL is not permitted");
        return new DecisionRequest(choice, comment);
    }

    public static JobDetails Create(JsonElement body)
    {
        Object(body, ["title", "description", "category", "priority", "service", "source_event_id"]);
        var title = Text(body, "title", 200)!;
        var description = Text(body, "description", 10000)!;
        var category = Text(body, "category", 100)!;
        var priority = Choice(body, "priority", Priorities);
        var service = Text(body, "service", 200, optional: true, allowEmpty: true);
        var source = Text(body, "source_event_id", 200, optional: true);
        return new JobDetails(title, description, category, priority, service, source);
    }

    public static (string Operation, IReadOnlyDictionary<string, object?> Parameters) Operation(JsonElement body)
    {
        Object(body, ["operation", "params"]);
        var operation = Text(body, "operation", 100)!;
        if (operation is not ("assign" or "transition" or "change_priority" or "escalate"))
            throw new ApiInputException(400, "unknown_operation", "Operation is not supported", "operation");
        if (!body.TryGetProperty("params", out var parameters))
            throw Invalid("params", "Field is required");
        switch (operation)
        {
            case "assign":
                Object(parameters, ["assignee_id"]);
                Text(parameters, "assignee_id", 200);
                break;
            case "transition":
                Object(parameters, ["to", "resolution"]);
                Choice(parameters, "to", States);
                Text(parameters, "resolution", 10000, optional: true);
                break;
            case "change_priority":
                Object(parameters, ["priority"]);
                Choice(parameters, "priority", Priorities);
                break;
            case "escalate":
                Object(parameters, ["reason"]);
                Choice(parameters, "reason", ["reaction_sla_breached", "resolution_sla_breached"]);
                break;
        }
        return (operation, parameters.EnumerateObject().ToDictionary(property => property.Name,
            property => (object?)property.Value.GetString()));
    }

    private static void Object(JsonElement element, string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Invalid("body", "Expected an object");
        foreach (var property in element.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw Invalid(property.Name, "Unknown field");
    }

    private static string? Text(JsonElement body, string field, int maximum,
        bool optional = false, bool allowEmpty = false)
    {
        if (!body.TryGetProperty(field, out var value))
        {
            if (optional)
                return null;
            throw Invalid(field, "Field is required");
        }
        if (value.ValueKind != JsonValueKind.String)
            throw Invalid(field, "Expected a string");
        var text = value.GetString()!;
        if (!allowEmpty && string.IsNullOrWhiteSpace(text))
            throw Invalid(field, "Field must not be blank");
        if (text.EnumerateRunes().Count() > maximum)
            throw new ApiInputException(413, "payload_too_large", $"Field exceeds {maximum} characters", field);
        return text;
    }

    private static string Choice(JsonElement body, string field, string[] allowed)
    {
        var value = Text(body, field, 100)!;
        if (!allowed.Contains(value, StringComparer.Ordinal))
            throw Invalid(field, "Value is not supported");
        return value;
    }

    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw Invalid(property.Name, "Duplicate field");
                RejectDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                RejectDuplicates(item);
        }
    }

    private static ApiInputException Invalid(string field, string message) => new(400, "invalid_params", message, field);
    private static ApiInputException TooLarge() => new(413, "payload_too_large", "Request body exceeds 64 KiB");
}
