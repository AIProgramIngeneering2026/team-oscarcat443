using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Infrastructure;

namespace Oscar.Sla.Api;

public sealed class DatabaseInitializer(PostgresJobDatabase database, IConfiguration configuration) : IDisposable
{
    private readonly SemaphoreSlim _sync = new(1);
    private volatile bool _initialized;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
            return;

        await _sync.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
                return;

            await using var context = database.CreateContext();
            await context.Database.MigrateAsync(cancellationToken);
            var assignees = (configuration["Assignees"] ?? "")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            await database.SeedAssigneesAsync(assignees.Select(id => new Assignee(id, true)), cancellationToken);
            _initialized = true;
        }
        finally
        {
            _sync.Release();
        }
    }

    public void Dispose() => _sync.Dispose();
}
