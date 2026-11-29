using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Infrastructure.Tests;

public sealed class TransactionTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public void Dispose_Without_Commit_Rolls_Back_State_Result_And_History()
    {
        using var database = new TestDatabase(fixture);
        var job = NewJob();
        job.TransitionTo(JobState.InProgress);
        Persist(database, job);

        using (var failed = database.Store.Open())
        {
            var loaded = failed.Find(job.Id)!;
            loaded.Resolve("Should roll back");
            failed.Save(loaded);
        }
        using var check = database.Store.Open();
        var restored = check.Find(job.Id)!;

        Assert.Equal(JobState.InProgress, restored.State);
        Assert.Null(restored.Resolution);
        Assert.Single(restored.History);
    }

    [Fact]
    public void Failure_During_History_Write_Rolls_Back_Job_Update()
    {
        using var database = new TestDatabase(fixture);
        var job = NewJob();
        Persist(database, job);
        database.Execute("""
            CREATE FUNCTION reject_history() RETURNS TRIGGER LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'injected failure'; END $$;
            CREATE TRIGGER reject_history BEFORE INSERT ON job_transitions
            FOR EACH ROW EXECUTE FUNCTION reject_history();
            """);

        Exception? error;
        using (var failed = database.Store.Open())
        {
            job.TransitionTo(JobState.InProgress);
            error = Record.Exception(() => failed.Save(job));
        }
        using var check = database.Store.Open();
        var restored = check.Find(job.Id)!;

        Assert.IsType<DbUpdateException>(error);
        Assert.Equal(JobState.Open, restored.State);
        Assert.Empty(restored.History);
    }

    [Fact]
    public void Assignment_And_Escalation_Are_Transactional()
    {
        using var database = new TestDatabase(fixture);
        database.Store.SeedAssignees([new Assignee("u-1", true)]);
        var job = NewJob();
        Persist(database, job);

        using (var failed = database.Store.Open())
        {
            ((IAssignmentStore)failed).Save(job.Id, "u-1");
            ((IEscalationStore)failed).Save(job.Id, "reaction_sla_breached");
        }
        using var check = database.Store.Open();
        var assignment = check.Get(job.Id);
        var escalation = check.Find(job.Id, "reaction_sla_breached");

        Assert.Null(assignment);
        Assert.Null(escalation);
    }

    private static Job NewJob() => Job.Create(Guid.NewGuid(),
        new JobDetails("Network", "Cannot connect", "network", "high"), DateTimeOffset.UtcNow);

    private static void Persist(TestDatabase database, Job job)
    {
        using var session = database.Store.Open();
        session.Save(job);
        session.Commit();
    }
}
