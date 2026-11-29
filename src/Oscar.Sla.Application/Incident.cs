using Oscar.Sla.Core;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Core.Tools;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Oscar.Sla.Application;

public sealed record Incident(JobSnapshot Job, string? AssigneeId);
