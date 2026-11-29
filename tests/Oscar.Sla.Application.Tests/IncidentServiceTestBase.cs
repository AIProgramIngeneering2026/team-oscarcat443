using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Infrastructure;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Application.Tests;

public abstract class IncidentServiceTestBase : IDisposable
{
    protected IncidentServiceTestBase(PostgreSqlFixture fixture)
    {
        TestDatabase = new TestDatabase(fixture);
        Database = TestDatabase.Store;
        Database.SeedAssignees([new Assignee("u-1", true)]);
        Notifications = new RecordingNotifications();
        Service = new IncidentService(Database, Notifications);
    }

    protected TestDatabase TestDatabase { get; }
    protected PostgresJobDatabase Database { get; }
    protected RecordingNotifications Notifications { get; }
    protected IncidentService Service { get; }
    protected static JobDetails Details => new("Network", "Cannot connect", "network", "high");

    protected static Dictionary<string, object?> Parameters(string key, string value) => new()
    {
        [key] = value,
    };

    public void Dispose() => TestDatabase.Dispose();
}
