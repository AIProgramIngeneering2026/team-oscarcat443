using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Oscar.Sla.Api;

public sealed class BearerSecurityTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Info.Title = "Oscar SLA Monitoring";
        document.Info.Version = "1.0";
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??=
            new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["bearerAuth"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "opaque role token",
            Description = "Reporter can create/read incidents; Operator can also run operations.",
        };
        document.Security =
        [
            new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("bearerAuth", document, null)] = [],
            },
        ];
        return Task.CompletedTask;
    }
}
