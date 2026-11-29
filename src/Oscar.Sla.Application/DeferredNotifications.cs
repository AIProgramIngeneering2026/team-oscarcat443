using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Oscar.Sla.Application;

internal sealed class DeferredNotifications : INotificationAdapter
{
    public List<PendingNotification> Items { get; } = new();

    public NotificationResult Send(Guid jobId, string kind, string payload)
    {
        Items.Add(new PendingNotification(jobId, kind, payload));
        return new NotificationResult(true, null);
    }
}
