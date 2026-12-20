using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Infrastructure;

namespace Oscar.Sla.Api;

internal sealed class ServiceHealth
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/health/live", () => Results.Json(new { status = "alive" }))
            .WithName("Liveness").WithMetadata(new ServiceHealth()).ExcludeFromDescription();
        app.MapGet("/health/ready", Ready)
            .WithName("Readiness").WithMetadata(new ServiceHealth()).ExcludeFromDescription();
    }

    private static async Task<IResult> Ready(HttpContext context, ILogger<ServiceHealth> logger)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await context.RequestServices.GetRequiredService<DatabaseInitializer>().InitializeAsync(deadline.Token);
            var database = context.RequestServices.GetRequiredService<PostgresJobDatabase>();
            await using var probe = database.CreateContext();
            await probe.Database.ExecuteSqlRawAsync("SELECT 1", deadline.Token);
            return Results.Json(new { status = "ready" });
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning("Readiness check failed: {error_code} {correlation_id}",
                "database_not_ready", context.TraceIdentifier);
            return Results.Json(new { status = "not_ready" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
