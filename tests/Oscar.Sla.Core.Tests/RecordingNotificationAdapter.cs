using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;

namespace Oscar.Sla.Core.Tests;

internal sealed class RecordingNotificationAdapter : INotificationAdapter
{
    public bool FailNext { get; set; }
    public int Calls { get; private set; }

    public NotificationResult Send(Guid jobId, string kind, string payload)
    {
        Calls++;
        return FailNext ? new NotificationResult(false, "timeout") : new NotificationResult(true, null);
    }
}
