using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Infrastructure.Tests;

public sealed class PersistenceTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public void Job_Result_History_And_Keys_Survive_New_Database_Instance()
    {
        using var database = new TestDatabase(fixture);
        var job = Job.Create(Guid.NewGuid(), new JobDetails("Network", "Cannot connect", "network", "high"), DateTimeOffset.UtcNow);
        job.TransitionTo(JobState.InProgress);
        job.Resolve("Restored access");

        using (var session = database.Store.Open())
        {
            session.Save(job);
            session.SaveRequest(new StoredRequest("key", "fingerprint", job.Snapshot()));
            session.Commit();
        }
        using var reopened = new PostgresJobDatabase(database.ConnectionString).Open();
        var restored = reopened.Find(job.Id)!;
        var request = reopened.FindRequest("key");

        Assert.Equal(JobState.Resolved, restored.State);
        Assert.Equal(job.Details, restored.Details);
        Assert.Equal("Restored access", restored.Resolution);
        Assert.Equal(job.History, restored.History);
        Assert.Equal(job.Events, restored.Events);
        Assert.Equal(job.ReactionDueAt, restored.ReactionDueAt);
        Assert.Equal("fingerprint", request!.Fingerprint);
    }
}
