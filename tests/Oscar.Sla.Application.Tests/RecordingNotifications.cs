using Oscar.Sla.Core.Storage;

namespace Oscar.Sla.Application.Tests;

public sealed class RecordingNotifications : INotificationAdapter
{
    public int Calls { get; private set; }
    public bool Fail { get; set; }

    public NotificationResult Send(Guid jobId, string kind, string payload)
    {
        Calls++;
        if (Fail)
            throw new InvalidOperationException("secret SQL server path");
        return new NotificationResult(true, null);
    }
}
