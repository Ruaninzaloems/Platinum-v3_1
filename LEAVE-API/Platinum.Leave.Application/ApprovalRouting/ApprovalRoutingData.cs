using System.Globalization;
using Platinum.Leave.Application.ApprovalWorkflows;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Application.ApprovalRouting;

/// <summary>
/// The configuration and holders routing reads, loaded once per action. A position's holder on a date is its active
/// acting employee, else its incumbent; an employee who is not employed on that date (ended, or not yet joined) holds
/// nothing, so a terminated incumbent leaves the position vacant.
/// </summary>
public sealed class ApprovalRoutingData : IApprovalRoutingData
{
    private readonly IReadOnlyDictionary<int, PositionInfo> positions;
    private readonly IReadOnlyDictionary<int, EmployeeInfo> employees;
    private readonly SharedStructure structure;
    private readonly IReadOnlyDictionary<int, PositionApprovalRole> roles;
    private readonly IReadOnlyDictionary<ApprovalTransactionType, ApprovalSetup> setups;
    private readonly IReadOnlyList<ApprovalWorkflow> workflows;
    private readonly ILookup<int, ApprovalWorkflowPosition> workflowPositions;
    private readonly IReadOnlyDictionary<int, int?> employeePositions;

    public ApprovalRoutingData(
        DateOnly today,
        IReadOnlyDictionary<int, PositionInfo> positions,
        IReadOnlyDictionary<int, EmployeeInfo> employees,
        SharedStructure structure,
        IReadOnlyDictionary<int, PositionApprovalRole> roles,
        int? masterApproverPositionId,
        IReadOnlyDictionary<ApprovalTransactionType, ApprovalSetup> setups,
        IReadOnlyList<ApprovalWorkflow> workflows,
        IEnumerable<ApprovalWorkflowPosition> workflowPositions,
        IReadOnlyDictionary<int, int?> employeePositions)
    {
        ArgumentNullException.ThrowIfNull(structure);
        Today = today;
        this.positions = positions;
        this.employees = employees;
        this.structure = structure;
        this.roles = roles;
        MasterApproverPositionId = masterApproverPositionId is > 0 ? masterApproverPositionId : null;
        this.setups = setups;
        this.workflows = workflows;
        this.workflowPositions = workflowPositions.ToLookup(p => p.WorkflowId);
        this.employeePositions = employeePositions;
    }

    public DateOnly Today { get; }

    public int? MasterApproverPositionId { get; }

    public bool HasUnreadableReportingRows => structure.Unreadable.Any(row => row.Kind == StructureItemKind.ReportingLine);

    public ApprovalSetup? SetupOf(ApprovalTransactionType type) => setups.GetValueOrDefault(type);

    public bool PositionExists(int positionId) => positions.ContainsKey(positionId);

    public bool IsPositionActive(int positionId) => positions.TryGetValue(positionId, out var position) && position.IsActive;

    public string DescriptionOf(int positionId) =>
        positions.TryGetValue(positionId, out var position) ? position.Description.Trim() : $"Position {positionId.ToString(CultureInfo.InvariantCulture)}";

    public string EmployeeNameOf(int employeeId) =>
        employees.TryGetValue(employeeId, out var employee) ? employee.FullName : $"Employee {employeeId.ToString(CultureInfo.InvariantCulture)}";

    public PositionHolder HolderOf(int positionId, DateOnly onDate)
    {
        var incumbent = positions.GetValueOrDefault(positionId)?.IncumbentEmployeeId;
        var acting = structure.Acting.Where(a => a.PositionId == positionId && IsEmployed(a.EmployeeId, onDate));
        return PositionHolder.Resolve(incumbent is int id && IsEmployed(id, onDate) ? id : null, acting, onDate);
    }

    public bool HasRole(int positionId, ApprovalStepRole role) =>
        roles.TryGetValue(positionId, out var assigned) && role switch
        {
            ApprovalStepRole.LeaveRecommender => assigned.IsRecommender,
            ApprovalStepRole.LeaveApprover => assigned.IsApprover,
            _ => false,
        };

    public IReadOnlyList<int> SuperiorsOn(int positionId, DateOnly onDate) =>
        [.. structure.Lines.Where(line => line.SubordinatePositionId == positionId && line.Covers(onDate)).Select(line => line.SuperiorPositionId).Distinct()];

    public EmployeePlacement? PlacementOf(int employeeId) =>
        employeePositions.GetValueOrDefault(employeeId) is int positionId && positions.TryGetValue(positionId, out var position)
            ? new EmployeePlacement(positionId, position.DepartmentId, position.DivisionId)
            : null;

    public ResolvedWorkflow? WorkflowFor(ApprovalTransactionType type, int? departmentId, int? divisionId)
    {
        var chosen = WorkflowRules.Resolve(workflows.Where(w => w.TransactionType == type && w.IsActive), departmentId, divisionId);
        if (chosen is null)
        {
            return null;
        }

        var match = chosen.DivisionId is not null ? WorkflowMatch.Division : chosen.DepartmentId is not null ? WorkflowMatch.Department : WorkflowMatch.Default;
        var levels = workflowPositions[chosen.Id]
            .GroupBy(p => p.LevelNo)
            .OrderBy(g => g.Key)
            .Select(g => new WorkflowLevel(g.Key, [.. g.Select(p => p.PositionId).OrderBy(id => id)]))
            .ToList();
        return new ResolvedWorkflow(chosen, match, levels);
    }

    public PositionInfo? PositionOf(int positionId) => positions.GetValueOrDefault(positionId);

    /// <summary>The position can approve leave: a Leave role, a level of an active workflow, or the Master Approver.</summary>
    public bool IsApprovalPosition(int positionId) =>
        positionId == MasterApproverPositionId
        || (roles.TryGetValue(positionId, out var role) && (role.IsRecommender || role.IsApprover))
        || workflows.Any(w => w.IsActive && workflowPositions[w.Id].Any(p => p.PositionId == positionId));

    public EmployeeInfo? EmployeeOf(int employeeId) => employees.GetValueOrDefault(employeeId);

    public bool IsEmployed(int employeeId, DateOnly date) =>
        employees.TryGetValue(employeeId, out var employee) && employee.IsEmployedOn(date);

    /// <summary>Positions whose authority <paramref name="employeeId"/> holds on the date (incumbent, or acting instead).</summary>
    public IReadOnlyList<int> PositionsHeldBy(int employeeId, DateOnly onDate) =>
        [.. positions.Keys.Where(positionId => HolderOf(positionId, onDate).EmployeeId == employeeId).Order()];

    /// <summary>
    /// Every position below <paramref name="roots"/> (direct and indirect reports) through the shared reporting lines
    /// in force on the date. Vacant positions are passed through; a cycle is walked once; the roots are not included.
    /// </summary>
    public IReadOnlySet<int> PositionsBelow(IEnumerable<int> roots, DateOnly onDate)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var subordinatesOf = structure.Lines.Where(line => line.Covers(onDate)).ToLookup(line => line.SuperiorPositionId, line => line.SubordinatePositionId);
        var start = roots.ToHashSet();
        var below = new HashSet<int>();
        var queue = new Queue<int>(start);
        while (queue.Count > 0)
        {
            foreach (var subordinate in subordinatesOf[queue.Dequeue()])
            {
                if (!start.Contains(subordinate) && below.Add(subordinate))
                {
                    queue.Enqueue(subordinate);
                }
            }
        }

        return below;
    }
}

/// <summary>Loads <see cref="ApprovalRoutingData"/> from the Phase 1 and Phase 2 configuration.</summary>
public sealed class ApprovalRoutingDataLoader(
    IPositionApprovalRepository positions,
    IApprovalWorkflowRepository workflows,
    TimeProvider timeProvider)
{
    /// <param name="employeeIds">Employees whose current position routing may need (the requesters).</param>
    public async Task<ApprovalRoutingData> LoadAsync(IEnumerable<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);

        var schema = await positions.GetSharedSchemaStatusAsync(cancellationToken);
        var structure = await positions.GetSharedStructureAsync(schema, cancellationToken);
        var employeePositions = new Dictionary<int, int?>();
        foreach (var employeeId in employeeIds.Distinct())
        {
            employeePositions[employeeId] = await workflows.GetEmployeePositionIdAsync(employeeId, cancellationToken);
        }

        return new ApprovalRoutingData(
            DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime),
            (await positions.GetPositionsAsync(cancellationToken)).ToDictionary(p => p.Id),
            (await positions.GetEmployeesAsync(cancellationToken)).ToDictionary(e => e.Id),
            structure,
            (await positions.GetRolesAsync(cancellationToken)).ToDictionary(r => r.PositionId),
            await positions.GetMasterApproverPositionIdAsync(cancellationToken),
            (await workflows.GetSetupsAsync(cancellationToken)).ToDictionary(s => s.TransactionType),
            await workflows.GetWorkflowsAsync(cancellationToken),
            await workflows.GetWorkflowPositionsAsync(null, cancellationToken),
            employeePositions);
    }
}
