namespace Oscar.Sla.Core.Storage;

/// <summary>
/// Lookup of assignees for domain checks (exists, active). The tool sees no
/// competence and load rules, in line with docs/tool-contract.md.
/// </summary>
public interface IAssigneeDirectory
{
    Assignee? Find(string id);
}
