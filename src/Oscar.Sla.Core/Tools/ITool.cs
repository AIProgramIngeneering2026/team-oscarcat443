namespace Oscar.Sla.Core.Tools;

/// <summary>
/// A single operation executable by the Dispatcher. The contract is fixed in
/// docs/tool-contract.md: the Dispatcher depends only on <see cref = "ITool"/>
/// and <see cref = "ToolRegistry"/>, never on a concrete tool. Adding a new tool
/// requires no change to the Dispatcher.
/// </summary>
public interface ITool
{
    string Name { get; }

    ToolResult Execute(ToolRequest request);
}
