using System.ComponentModel.DataAnnotations;

namespace Oscar.Sla.Api;

public sealed record CreateJobRequest(
    [property: Required, StringLength(200, MinimumLength = 1)] string Title,
    [property: Required, StringLength(10000, MinimumLength = 1)] string Description,
    [property: Required, StringLength(100, MinimumLength = 1)] string Category,
    [property: Required] string Priority,
    [property: StringLength(200)] string? Service,
    [property: StringLength(200, MinimumLength = 1)] string? SourceEventId);
