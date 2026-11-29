using System.Text;

namespace Oscar.Sla.Core;

public sealed record JobDetails(string Title, string Description, string Category, string Priority, string? Service = null, string? SourceEventId = null)
{
    public void Validate()
    {
        ValidateText(Title, "title", 200);
        ValidateText(Description, "description", 10000);
        ValidateText(Category, "category", 100);
        ValidatePriority(Priority);
        if (Service?.EnumerateRunes().Count() > 200)
            throw new JobValidationException("service", "Service exceeds 200 characters");
        if (SourceEventId is not null)
            ValidateText(SourceEventId, "source_event_id", 200);
    }

    public static void ValidatePriority(string priority)
    {
        if (priority is not ("low" or "medium" or "high" or "critical"))
            throw new JobValidationException("priority", "Unknown priority");
    }

    private static void ValidateText(string? value, string field, int limit)
    {
        if (string.IsNullOrWhiteSpace(value) || value.EnumerateRunes().Count() > limit)
            throw new JobValidationException(field, $"Field must contain 1 to {limit} characters");
    }
}
