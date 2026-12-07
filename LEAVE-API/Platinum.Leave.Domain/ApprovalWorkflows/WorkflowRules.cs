namespace Platinum.Leave.Domain.ApprovalWorkflows;

/// <summary>The positions of each level as entered: level 1 first.</summary>
public sealed record WorkflowLevel(byte LevelNo, IReadOnlyList<int> PositionIds);

/// <summary>Rules of a Configured Approval Workflow's levels and of choosing the workflow that applies.</summary>
public static class WorkflowRules
{
    /// <summary>
    /// Problems with the levels as entered (structure only; position validity is checked against stored data):
    /// levels 1..N without gaps, N at most 4, each with at least one position (a level is stored only as its positions),
    /// a position at most once in the workflow. An inactive workflow may have no levels yet;
    /// <paramref name="forActivation"/> also requires at least one level.
    /// </summary>
    public static IReadOnlyList<string> Check(IReadOnlyList<WorkflowLevel> levels, bool forActivation)
    {
        ArgumentNullException.ThrowIfNull(levels);

        var errors = new List<string>();
        var numbers = levels.Select(l => (int)l.LevelNo).ToList();
        if (numbers.Distinct().Count() != numbers.Count)
        {
            errors.Add("Each level may appear only once.");
        }

        if (numbers.Any(n => n < 1 || n > ApprovalWorkflow.MaxLevels))
        {
            errors.Add($"Levels are numbered 1 to {ApprovalWorkflow.MaxLevels}.");
        }
        else if (numbers.Count > 0 && numbers.Max() != numbers.Count)
        {
            errors.Add("Levels must follow each other without gaps, starting at level 1.");
        }

        var positions = levels.SelectMany(l => l.PositionIds).ToList();
        if (positions.Distinct().Count() != positions.Count)
        {
            errors.Add("A position may appear only once in a workflow (on one level).");
        }

        foreach (var level in levels.Where(l => l.PositionIds.Count == 0).OrderBy(l => l.LevelNo))
        {
            errors.Add($"Level {level.LevelNo} has no positions. Add a position or remove the level.");
        }

        if (forActivation && levels.Count == 0)
        {
            errors.Add("An active workflow needs at least one level.");
        }

        return errors;
    }

    /// <summary>
    /// The active workflow that applies to an employee in <paramref name="departmentId"/> / <paramref name="divisionId"/>:
    /// the one for that exact division, else that department, else the default (no matching to parent divisions).
    /// </summary>
    public static ApprovalWorkflow? Resolve(IEnumerable<ApprovalWorkflow> activeWorkflowsOfType, int? departmentId, int? divisionId)
    {
        ArgumentNullException.ThrowIfNull(activeWorkflowsOfType);

        var active = activeWorkflowsOfType.Where(w => w.IsActive).ToList();
        return (divisionId is int division ? active.FirstOrDefault(w => w.DivisionId == division) : null)
            ?? (departmentId is int department ? active.FirstOrDefault(w => w.DivisionId is null && w.DepartmentId == department) : null)
            ?? active.FirstOrDefault(w => w.Scope.IsDefault);
    }
}
