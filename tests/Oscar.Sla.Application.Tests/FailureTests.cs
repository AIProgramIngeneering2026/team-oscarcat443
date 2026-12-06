using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Core;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Application.Tests;

public sealed class FailureTests(PostgreSqlFixture fixture)
    : IncidentServiceTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public void Failed_Transaction_Does_Not_Send_Notification_Or_Save_Escalation()
    {
        var id = Service.Create("key", Details).Incident.Job.Id;
        TestDatabase.Execute("""
            CREATE FUNCTION reject_updates() RETURNS TRIGGER LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'injected failure'; END $$;
            CREATE TRIGGER reject_updates BEFORE UPDATE ON jobs
            FOR EACH ROW EXECUTE FUNCTION reject_updates();
            """);

        var error = Record.Exception(() =>
            Service.Execute(id, "escalate", Parameters("reason", "reaction_sla_breached")));
        using var session = Database.Open();
        var current = session.Find(id)!;
        var escalation = session.Find(id, "reaction_sla_breached");

        Assert.IsType<DbUpdateException>(error);
        Assert.Equal(0, Notifications.Calls);
        Assert.Equal(JobState.Open, current.State);
        Assert.Null(escalation);
    }
}
