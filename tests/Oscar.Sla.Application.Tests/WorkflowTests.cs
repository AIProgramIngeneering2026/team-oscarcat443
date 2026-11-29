using Oscar.Sla.Core;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Application.Tests;

public sealed class WorkflowTests(PostgreSqlFixture fixture)
    : IncidentServiceTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public void Resolution_Is_Persisted_With_State_And_History()
    {
        var id = Service.Create("key", Details).Incident.Job.Id;
        Service.Execute(id, "assign", Parameters("assignee_id", "u-1"));

        Service.Execute(id, "transition", new Dictionary<string, object?>
        {
            ["to"] = "RESOLVED",
            ["resolution"] = "Cable replaced",
        });
        var loaded = Service.Get(id);

        Assert.Equal(JobState.Resolved, loaded.Job.State);
        Assert.Equal("Cable replaced", loaded.Job.Resolution);
        Assert.Equal(2, loaded.Job.History.Length);
    }

    [Fact]
    public void Invalid_Resolution_Does_Not_Change_Database()
    {
        var id = Service.Create("key", Details).Incident.Job.Id;
        Service.Execute(id, "assign", Parameters("assignee_id", "u-1"));

        var error = Record.Exception(() =>
            Service.Execute(id, "transition", Parameters("to", "RESOLVED")));
        var current = Service.Get(id);

        Assert.IsType<JobValidationException>(error);
        Assert.Equal(JobState.InProgress, current.Job.State);
        Assert.Null(current.Job.Resolution);
    }

    [Fact]
    public void Escalation_Replay_Does_Not_Transition_Notify_Or_Add_History()
    {
        var id = Service.Create("key", Details).Incident.Job.Id;
        var parameters = Parameters("reason", "reaction_sla_breached");

        var first = Service.Execute(id, "escalate", parameters);
        var second = Service.Execute(id, "escalate", parameters);

        Assert.Equal(JobState.Escalated, second.Job.State);
        Assert.Equal(first.Job.History, second.Job.History);
        Assert.Equal(first.Job.Events, second.Job.Events);
        Assert.Equal(1, Notifications.Calls);
    }

    [Fact]
    public void Notification_Exception_Does_Not_Roll_Back_Escalation_And_Is_Not_Exposed()
    {
        Notifications.Fail = true;
        var id = Service.Create("key", Details).Incident.Job.Id;

        var result = Service.Execute(id, "escalate", Parameters("reason", "reaction_sla_breached"));

        Assert.Equal(JobState.Escalated, result.Job.State);
        Assert.Contains(result.Job.Events, entry => entry.Kind == "notification_failed");
        Assert.DoesNotContain(result.Job.Events, entry => entry.Current?.Contains("secret") == true);
    }
}
