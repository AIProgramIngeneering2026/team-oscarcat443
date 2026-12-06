namespace Oscar.Sla.Core.Tests;

public sealed class IncidentTests
{
    [Fact]
    public void Priority_Change_Recalculates_Deadlines_And_Records_Previous_Values()
    {
        var created = DateTimeOffset.Parse("2026-11-29T10:00:00Z");
        var job = Job.Create(Guid.NewGuid(), new JobDetails("Title", "Description", "network", "medium"), created);

        job.ChangePriority("critical");

        Assert.Equal(created.AddHours(1), job.ReactionDueAt);
        Assert.Equal(created.AddHours(4), job.ResolutionDueAt);

        Assert.Contains("medium", job.Events.Last().Previous);
        Assert.Contains(created.AddHours(24).ToString("O"), job.Events.Last().Previous);
    }

    [Fact]
    public void Invalid_Resolution_Changes_Neither_State_Nor_History()
    {
        var job = Job.Create(Guid.NewGuid(), new JobDetails("Title", "Description", "network", "medium"), DateTimeOffset.UtcNow);
        job.TransitionTo(JobState.InProgress);

        var error = Record.Exception(() => job.Resolve(" "));

        Assert.IsType<JobValidationException>(error);
        Assert.Equal(JobState.InProgress, job.State);

        Assert.Null(job.Resolution);
        Assert.Single(job.History);
    }
}
