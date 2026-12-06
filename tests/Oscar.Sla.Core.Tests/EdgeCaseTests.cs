using Oscar.Sla.Core.Tools;

namespace Oscar.Sla.Core.Tests;

public sealed class EdgeCaseTests
{
    [Theory]
    [InlineData("999", false)]
    [InlineData("not_a_state", false)]
    [InlineData(JobState.InProgress, true)]
    public void test_Dispatcher_WithInvalidToolStateOrMutatingReplay_RejectsWithoutChangingJob(
        object state, bool isReplay)
    {
        var job = new Job(Guid.NewGuid());
        var tool = new StubTool("stub", _ => new ToolResult
        {
            Success = true,
            IsReplay = isReplay,
            Data = new Dictionary<string, object?> { [Dispatcher.StateDataKey] = state },
        });
        var dispatcher = new Dispatcher(new ToolRegistry([tool]));

        var result = dispatcher.Dispatch(job, tool.Name, new Dictionary<string, object?>());

        Assert.False(result.Success);
        Assert.Equal(Dispatcher.ToolContractErrorCode, result.ErrorCode);
        Assert.Equal(JobState.Open, job.State);
        Assert.Empty(job.History);
        Assert.Empty(job.Events);
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(10_001)]
    public void test_Job_Resolve_AtUnicodeLengthBoundary_EnforcesLimit(int runeCount)
    {
        var job = new Job(Guid.NewGuid(), JobState.InProgress);
        var resolution = string.Concat(Enumerable.Repeat("\U0001F600", runeCount));

        var error = Record.Exception(() => job.Resolve(resolution));

        if (runeCount == 10_000)
        {
            Assert.Null(error);
            Assert.Equal(JobState.Resolved, job.State);
            Assert.Equal(resolution, job.Resolution);
            Assert.Single(job.History);
            Assert.Single(job.Events);
            return;
        }

        Assert.Equal("resolution", Assert.IsType<JobValidationException>(error).Field);
        Assert.Equal(JobState.InProgress, job.State);
        Assert.Null(job.Resolution);
        Assert.Empty(job.History);
        Assert.Empty(job.Events);
    }

    [Theory]
    [InlineData(JobState.Closed)]
    [InlineData(JobState.Cancelled)]
    public void test_Job_ChangePriority_WhenTerminal_PreservesDeadlinesAndEvents(JobState terminalState)
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var job = Job.Create(Guid.NewGuid(), new JobDetails("Network", "Offline", "network", "high"), now);
        if (terminalState == JobState.Closed)
        {
            job.TransitionTo(JobState.InProgress);
            job.Resolve("Cable replaced");
        }
        job.TransitionTo(terminalState);
        var before = job.Snapshot();

        var error = Record.Exception(() => job.ChangePriority("critical"));

        Assert.Equal("priority", Assert.IsType<JobValidationException>(error).Field);
        Assert.Equal(before.State, job.State);
        Assert.Equal(before.Details.Priority, job.Details.Priority);
        Assert.Equal(before.ReactionDueAt, job.ReactionDueAt);
        Assert.Equal(before.ResolutionDueAt, job.ResolutionDueAt);
        Assert.Equal(before.UpdatedAt, job.UpdatedAt);
        Assert.Equal(before.History, job.History);
        Assert.Equal(before.Events, job.Events);
    }
}
