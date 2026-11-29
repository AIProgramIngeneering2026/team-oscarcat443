using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Oscar.Sla.Api;

public sealed record OperationRequest(
    [property: Required] string Operation,
    [property: Required] JsonElement Params);
