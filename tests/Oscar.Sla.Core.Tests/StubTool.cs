using Oscar.Sla.Core.Tools;

namespace Oscar.Sla.Core.Tests;

internal sealed class StubTool : ITool
{
    public StubTool(string name, Func<ToolRequest, ToolResult> handler)
    {
        Name = name;
        _handler = handler;
    }

    public string Name { get; }

    private readonly Func<ToolRequest, ToolResult> _handler;
    public ToolResult Execute(ToolRequest request) => _handler(request);
}
