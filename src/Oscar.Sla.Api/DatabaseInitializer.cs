using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Infrastructure;

namespace Oscar.Sla.Api;

public sealed class DatabaseInitializer(PostgresJobDatabase database, IConfiguration configuration,
    IHostApplicationLifetime lifetime)
{
    private readonly object _sync = new();
    private Task? _initialization;

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_initialization is null || _initialization.IsCanceled || _initialization.IsFaulted)
                _initialization = Task.Run(InitializeCoreAsync, lifetime.ApplicationStopping);

            return _initialization.WaitAsync(cancellationToken);
        }
    }

    private async Task InitializeCoreAsync()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await using var context = database.CreateContext();
        await context.Database.MigrateAsync(deadline.Token);
        var assignees = (configuration["Assignees"] ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        await database.SeedAssigneesAsync(assignees.Select(id => new Assignee(id, true)), deadline.Token);
    }
}
