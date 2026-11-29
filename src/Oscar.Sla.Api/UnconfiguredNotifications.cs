using Oscar.Sla.Core.Storage;

namespace Oscar.Sla.Api;

public sealed class UnconfiguredNotifications : INotificationAdapter
{
    public NotificationResult Send(Guid jobId, string kind, string payload) =>
        new(false, "Notification transport is not configured");
}
