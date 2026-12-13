using Oscar.Sla.Core.Tools;

namespace Oscar.Sla.Core.Tests;

public sealed class DispatcherStateContractTests
{
    [Fact]
    public void test_Dispatcher_WhenToolReportsStringState_AppliesTransition()
    {
        var job = new Job(Guid.NewGuid(), JobState.Open);
        var toolResult = new ToolResult
        {
            Success = true,
            Data = new Dictionary<string, object?>
            {
                [Dispatcher.StateDataKey] = "inPROGRESS",
            },
        };
        var tool = new StubTool("assign", _ => toolResult);
        var dispatcher = new Dispatcher(new ToolRegistry([tool]));

        var result = dispatcher.Dispatch(job, tool.Name, new Dictionary<string, object?>());

        Assert.Same(toolResult, result);
        Assert.Equal(JobState.InProgress, job.State);
        Assert.Equal(new JobTransition(JobState.Open, JobState.InProgress), Assert.Single(job.History));
    }
}
