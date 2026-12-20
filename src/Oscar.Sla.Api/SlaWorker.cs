using Oscar.Sla.Application;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Infrastructure;

namespace Oscar.Sla.Api;

public sealed class SlaWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<SlaWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(configuration.GetValue("Sla:PollSeconds", 60)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var services = scope.ServiceProvider;
                services.GetRequiredService<DatabaseInitializer>().Initialize();
                var database = (PostgresJobDatabase)services.GetRequiredService<IJobDatabase>();
                var now = DateTimeOffset.UtcNow;
                var jobs = await database.FindOverdueJobs(now, stoppingToken);
                var incidents = services.GetRequiredService<IncidentService>();
                foreach (var job in jobs)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    TryEscalate(incidents, job.JobId, job.CreationCorrelationId, now);
                }
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("SLA scan failed: {error_code}", "sla_scan_failed");
            }
        }
    }

    private static void TryEscalate(IncidentService incidents, Guid jobId, string? creationCorrelationId, DateTimeOffset now)
    {
        try
        {
            incidents.EscalateOverdue(jobId, creationCorrelationId, now);
        }
        catch (Exception)
        {
            return;
        }
    }
}
