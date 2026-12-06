using Oscar.Sla.Core;
using Oscar.Sla.Infrastructure;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Application.Tests;

public sealed class IdempotencyTests(PostgreSqlFixture fixture)
    : IncidentServiceTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public void Same_Key_Replays_Original_Response_Even_After_Job_Changes_And_Restart()
    {
        var first = Service.Create("key", Details);
        Service.Execute(first.Incident.Job.Id, "assign", Parameters("assignee_id", "u-1"));
        var restarted = new IncidentService(new PostgresJobDatabase(TestDatabase.ConnectionString), Notifications);

        var replay = restarted.Create("key", Details);
        var current = restarted.Get(first.Incident.Job.Id);

        Assert.False(replay.Created);
        Assert.Equal(first.Incident.Job.Id, replay.Incident.Job.Id);
        Assert.Equal(JobState.Open, replay.Incident.Job.State);
        Assert.Null(replay.Incident.AssigneeId);
        Assert.Equal(first.Incident.Job.UpdatedAt, replay.Incident.Job.UpdatedAt);
        Assert.Equal(JobState.InProgress, current.Job.State);
    }

    [Fact]
    public void Same_Key_With_Different_Body_Is_Conflict()
    {
        Service.Create("key", Details);

        var error = Record.Exception(() => Service.Create("key", Details with { Title = "Changed" }));

        Assert.Equal("idempotency_conflict", Assert.IsType<OperationException>(error).Code);
    }

    [Fact]
    public async Task Concurrent_Creates_With_One_Key_Create_Exactly_One_Job()
    {
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => Service.Create("same-key", Details)));

        var results = await Task.WhenAll(tasks);

        Assert.Single(results, result => result.Created);
        Assert.Single(results.Select(result => result.Incident.Job.Id).Distinct());
    }

    [Fact]
    public void Source_Event_Deduplicates_Across_Keys_And_Replays_Assignee()
    {
        var details = Details with { SourceEventId = "event-1" };
        var first = Service.Create("key-1", details);
        Service.Execute(first.Incident.Job.Id, "assign", Parameters("assignee_id", "u-1"));

        var second = Service.Create("key-2", details);
        var replay = Service.Create("key-2", details);

        Assert.False(second.Created);
        Assert.Equal(first.Incident.Job.Id, second.Incident.Job.Id);
        Assert.Equal("u-1", second.Incident.AssigneeId);
        Assert.Equal("u-1", replay.Incident.AssigneeId);
    }

    [Fact]
    public async Task Concurrent_Source_Events_With_Different_Keys_Create_One_Job()
    {
        var tasks = Enumerable.Range(0, 6).Select(index => Task.Run(() =>
            Service.Create($"key-{index}", Details with { SourceEventId = "shared-event" })));

        var results = await Task.WhenAll(tasks);

        Assert.Single(results, result => result.Created);
        Assert.Single(results.Select(result => result.Incident.Job.Id).Distinct());
    }

    [Fact]
    public async Task Concurrent_Different_Bodies_With_One_Key_Conflict()
    {
        var tasks = Enumerable.Range(0, 6).Select(index => Task.Run(() => TryCreate(index)));

        var results = await Task.WhenAll(tasks);

        Assert.Single(results, result => result == "created");
        Assert.Equal(5, results.Count(result => result == "idempotency_conflict"));
    }

    private string TryCreate(int index)
    {
        try
        {
            Service.Create("shared-key", Details with { Title = $"Title-{index}" });
            return "created";
        }
        catch (OperationException error)
        {
            return error.Code;
        }
    }
}
