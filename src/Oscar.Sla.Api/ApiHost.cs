using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Oscar.Sla.Application;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using Oscar.Sla.Infrastructure;

namespace Oscar.Sla.Api;

public static class ApiHost
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = ApiInput.BodyLimit);
        builder.Logging.AddJsonConsole(options =>
        {
            options.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
            options.UseUtcTimestamp = true;
        });
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Routing", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None);
        configure?.Invoke(builder);

        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddOpenApi(options => options.AddDocumentTransformer<BearerSecurityTransformer>());
        builder.Services.AddSingleton<TokenAccess>(services =>
        {
            var configuration = services.GetRequiredService<IConfiguration>();
            return new TokenAccess(
                configuration["Access:ReporterToken"],
                configuration["Access:OperatorToken"]);
        });
        builder.Services.AddSingleton(services =>
        {
            var connectionString = services.GetRequiredService<IConfiguration>()
                .GetConnectionString("Postgres")
                ?? throw new InvalidOperationException("Set ConnectionStrings__Postgres");
            return new PostgresJobDatabase(connectionString);
        });
        builder.Services.AddSingleton<IJobDatabase>(services => services.GetRequiredService<PostgresJobDatabase>());
        var notificationsEndpoint = builder.Configuration["Notifications:Endpoint"];
        builder.Services.AddSingleton<INotificationAdapter>(_ =>
            string.IsNullOrWhiteSpace(notificationsEndpoint)
                ? new UnconfiguredNotifications()
                : new HttpNotificationAdapter(new Uri(notificationsEndpoint)));
        builder.Services.AddSingleton<DatabaseInitializer>();
        builder.Services.AddSingleton<JobJournal>();
        builder.Services.AddScoped<IncidentService>();
        builder.Services.TryAddSingleton<ITool, AdviceTool>();
        builder.Services.TryAddScoped<AdviceAgent>();
        builder.Services.AddScoped<AdviceStore>();
        builder.Services.AddHostedService<SlaWorker>();

        var app = builder.Build();
        app.UseMiddleware<RequestJournal>();
        app.Use(ApiErrors.Handle);
        app.UseRouting();
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<ServiceHealth>() is not null)
            {
                await next(context);
                return;
            }

            var access = context.RequestServices.GetRequiredService<TokenAccess>();
            var role = access.Authenticate(context.Request.Headers.Authorization.ToString());
            if (role == AccessRole.None)
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
                throw new ApiInputException(401, "unauthorized", "A valid bearer token is required");
            }

            if (context.GetEndpoint()?.Metadata.GetMetadata<OperatorOnly>() is not null &&
                role != AccessRole.Operator)
            {
                throw new ApiInputException(403, "forbidden", "This operation requires the operator role");
            }

            if (!context.Request.Path.StartsWithSegments("/openapi"))
                await context.RequestServices.GetRequiredService<DatabaseInitializer>().InitializeAsync(context.RequestAborted);

            await next(context);
        });

        app.MapPost("/jobs", async (HttpContext context, IncidentService service) =>
        {
            var keys = context.Request.Headers["Idempotency-Key"];
            if (keys.Count > 1)
                throw new ApiInputException(400, "invalid_params", "Exactly one Idempotency-Key is required", "Idempotency-Key");
            using var document = await ApiInput.Read(context.Request);
            var result = service.Create(keys.ToString(), ApiInput.Create(document.RootElement), context.TraceIdentifier);
            RequestJournal.SetJobId(context, result.Incident.Job.Id);
            if (result.Created)
                context.Response.Headers.Location = $"/jobs/{result.Incident.Job.Id}";
            return Results.Json(JobResponse.From(result.Incident), statusCode: result.Created ? 201 : 200);
        })
        .WithName("CreateJob")
        .WithTags("incidents")
        .WithSummary("Create an incident")
        .Accepts<CreateJobRequest>("application/json")
        .Produces<JobResponse>(StatusCodes.Status201Created)
        .Produces<JobResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
        .Produces<ErrorResponse>(StatusCodes.Status413PayloadTooLarge)
        .Produces<ErrorResponse>(StatusCodes.Status415UnsupportedMediaType)
        .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError);

        app.MapGet("/jobs/{id}", (string id, HttpContext context, IncidentService service) =>
        {
            var jobId = ApiInput.Id(id);
            RequestJournal.SetJobId(context, jobId);
            return Results.Json(JobResponse.From(service.Get(jobId, context.TraceIdentifier)));
        })
        .WithName("GetJob")
        .WithTags("incidents")
        .WithSummary("Get incident state and result")
        .Produces<JobResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError);

        app.MapPost("/jobs/{id}/operations", async (string id, HttpContext context, IncidentService service) =>
        {
            var jobId = ApiInput.Id(id);
            RequestJournal.SetJobId(context, jobId);
            using var document = await ApiInput.Read(context.Request);
            var (operation, parameters) = ApiInput.Operation(document.RootElement);
            return Results.Json(JobResponse.From(service.Execute(jobId, operation, parameters, context.TraceIdentifier)));
        })
        .WithName("RunJobOperation")
        .WithTags("incidents")
        .WithSummary("Assign, transition, reprioritize or escalate an incident")
        .Accepts<OperationRequest>("application/json")
        .Produces<JobResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
        .Produces<ErrorResponse>(StatusCodes.Status413PayloadTooLarge)
        .Produces<ErrorResponse>(StatusCodes.Status415UnsupportedMediaType)
        .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)
        .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError)
        .WithMetadata(new OperatorOnly());

        AdviceEndpoints.Map(app);
        ServiceHealth.Map(app);
        app.MapOpenApi();
        return app;
    }
}
