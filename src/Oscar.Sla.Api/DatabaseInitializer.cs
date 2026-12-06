using Oscar.Sla.Core.Storage;
using Oscar.Sla.Infrastructure;

namespace Oscar.Sla.Api;

public sealed class DatabaseInitializer(
    IJobDatabase database,
    IConfiguration configuration)
{
    private readonly object _sync = new();
    private bool _initialized;

    public void Initialize()
    {
        if (_initialized)
            return;

        lock (_sync)
        {
            if (_initialized)
                return;

            var postgres = (PostgresJobDatabase)database;
            postgres.Migrate();
            var assignees = (configuration["Assignees"] ?? "")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            postgres.SeedAssignees(assignees.Select(id => new Assignee(id, true)));
            _initialized = true;
        }
    }
}
