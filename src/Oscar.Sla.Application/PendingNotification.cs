using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Oscar.Sla.Application;

internal sealed record PendingNotification(Guid JobId, string Kind, string Payload);
