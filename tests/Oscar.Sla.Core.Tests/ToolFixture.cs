using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;

namespace Oscar.Sla.Core.Tests;

internal sealed class ToolFixture
{
    public ToolFixture(params (string Id, bool Active)[] assignees)
    {
        Jobs = new InMemoryJobRepository();
        Assignees = new InMemoryAssigneeDirectory(assignees.Select(a => new Assignee(a.Id, a.Active)));
        Assignments = new InMemoryAssignmentStore();
        Escalations = new InMemoryEscalationStore();
        Notifications = new RecordingNotificationAdapter();
    }

    public InMemoryJobRepository Jobs { get; }
    public InMemoryAssigneeDirectory Assignees { get; }
    public InMemoryAssignmentStore Assignments { get; }
    public InMemoryEscalationStore Escalations { get; }
    public RecordingNotificationAdapter Notifications { get; }
    public RoutingTool RoutingTool => new(Jobs, Assignees, Assignments);
    public EscalationTool EscalationTool => new(Jobs, Escalations, Notifications);
    public ToolRegistry Registry => new(new ITool[] { RoutingTool, EscalationTool });
    public Dispatcher Dispatcher => new(Registry);
}
