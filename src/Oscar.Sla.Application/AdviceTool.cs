using Oscar.Sla.Core.Tools;

namespace Oscar.Sla.Application;

public sealed class AdviceTool : ITool
{
    public string Name => "advise";

    public ToolResult Execute(ToolRequest request)
    {
        var failed = request.Params["notification"] is "failed";
        var field = failed ? "notification" : "state";
        var (action, reason) = failed
            ? ("check_delivery", "Delivery was not confirmed. Check the provider log.")
            : request.Params["state"] is "CLOSED"
                ? ("review_resolution", "Incident closed. Check the recorded resolution.")
                : ("review_cancellation", "Incident cancelled. Verify the reason for cancellation.");
        return new ToolResult
        {
            Success = true,
            Data = new Dictionary<string, object?>
            {
                ["action"] = action,
                ["reason"] = reason,
                ["evidence"] = new[] { new Fact(field, (string)request.Params[field]!) },
                ["confidence"] = failed ? 0.8 : 1.0,
            },
        };
    }
}
