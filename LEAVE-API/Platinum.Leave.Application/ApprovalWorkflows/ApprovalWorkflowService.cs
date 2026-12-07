using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Application.ApprovalWorkflows;

/// <summary>dbo.Leave_ApprovalSetup, Leave_ApprovalWorkflow, Leave_ApprovalWorkflowPosition and Leave_ApprovalConfigHistory.</summary>
public interface IApprovalWorkflowRepository
{
    Task<IReadOnlyList<ApprovalSetup>> GetSetupsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ApprovalWorkflow>> GetWorkflowsAsync(CancellationToken cancellationToken);

    /// <summary>The positions of one workflow, or of all workflows when <paramref name="workflowId"/> is null.</summary>
    Task<IReadOnlyList<ApprovalWorkflowPosition>> GetWorkflowPositionsAsync(int? workflowId, CancellationToken cancellationToken);

    /// <summary>Newest first; filtered by transaction type and/or workflow when given.</summary>
    Task<IReadOnlyList<ApprovalConfigHistory>> GetHistoryAsync(ApprovalTransactionType? type, int? workflowId, CancellationToken cancellationToken);

    /// <summary>Payroll_Employee.PositionID: the employee's current position.</summary>
    Task<int?> GetEmployeePositionIdAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction that first takes the exclusive approval-configuration lock (so
    /// a method change and a deactivation cannot race), committing only when it succeeds.
    /// </summary>
    Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    /// <summary>Throws UniqueConstraintViolationException when the type already has a setup row.</summary>
    Task InsertSetupAsync(ApprovalSetup setup, CancellationToken cancellationToken);

    Task<bool> TryUpdateSetupAsync(ApprovalSetup updated, int expectedVersion, CancellationToken cancellationToken);

    /// <summary>Inserts the workflow and assigns its Id; throws UniqueConstraintViolationException on a duplicate.</summary>
    Task InsertWorkflowAsync(ApprovalWorkflow workflow, CancellationToken cancellationToken);

    /// <summary>Writes <paramref name="updated"/> only while the row still has <paramref name="expectedVersion"/>.</summary>
    Task<bool> TryUpdateWorkflowAsync(ApprovalWorkflow updated, int expectedVersion, CancellationToken cancellationToken);

    /// <summary>True when any approval run (dbo.Leave_ApprovalInstance) was ever routed through the workflow.</summary>
    Task<bool> WorkflowHasRunsAsync(int workflowId, CancellationToken cancellationToken);

    /// <summary>Replaces the positions of one workflow (Leave-owned rows; every change is in the history).</summary>
    Task ReplaceWorkflowPositionsAsync(int workflowId, IReadOnlyList<ApprovalWorkflowPosition> positions, CancellationToken cancellationToken);

    Task AddHistoryAsync(IReadOnlyList<ApprovalConfigHistory> history, CancellationToken cancellationToken);
}

/// <summary>A workflow as entered on the page. The transaction type is fixed after creation.</summary>
public sealed record WorkflowDetails(
    ApprovalTransactionType? TransactionType,
    string? Name,
    int? DepartmentId,
    int? DivisionId,
    IReadOnlyList<WorkflowLevel> Levels)
{
    public string? TrimmedName => string.IsNullOrWhiteSpace(Name) ? null : Name.Trim();
}

/// <summary>A workflow with its levels.</summary>
public sealed record WorkflowWithLevels(ApprovalWorkflow Workflow, IReadOnlyList<WorkflowLevel> Levels);

/// <summary>Everything the Approval Workflows page shows.</summary>
public sealed record ApprovalConfigurationSnapshot(
    IReadOnlyDictionary<ApprovalTransactionType, ApprovalSetup> Setups,
    IReadOnlyList<WorkflowWithLevels> Workflows,
    IReadOnlyDictionary<int, PositionInfo> Positions,
    IReadOnlyDictionary<int, OrganisationUnit> Departments,
    IReadOnlyDictionary<int, OrganisationUnit> Divisions)
{
    public ApprovalWorkflow? ActiveDefault(ApprovalTransactionType type) =>
        Workflows.Select(w => w.Workflow).FirstOrDefault(w => w.TransactionType == type && w.IsActive && w.Scope.IsDefault);

    public string ScopeText(WorkflowScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.DivisionId is int division)
        {
            return $"Division: {Divisions.GetValueOrDefault(division)?.Name ?? Id(division)}" +
                   (scope.DepartmentId is int department ? $" ({Departments.GetValueOrDefault(department)?.Name ?? Id(department)})" : string.Empty);
        }

        return scope.DepartmentId is int dept
            ? $"Department: {Departments.GetValueOrDefault(dept)?.Name ?? Id(dept)}"
            : "Default (all departments and divisions)";
    }

    public string PositionsText(IEnumerable<int> positionIds) =>
        string.Join("; ", positionIds.Select(id => Positions.GetValueOrDefault(id)?.Description.Trim() ?? $"Position {Id(id)}"));

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Which approvals a transaction of an employee would need, as configured today (no routing yet).</summary>
public sealed record ApprovalPreview(
    ApprovalTransactionType TransactionType,
    EmployeeInfo Employee,
    PositionInfo? Position,
    ApprovalSetup? Setup,
    WorkflowWithLevels? Workflow,
    string? MatchedBy,
    string Message);

/// <summary>
/// Approval Workflow Configuration (phase 2): the approval method of each of the five transaction types, and the
/// Configured Approval Workflows. Authority belongs to positions only. Rules:
/// <list type="bullet">
/// <item>One workflow per transaction type (fixed at creation); levels 1..4 without gaps; any one holder of any
/// position of a level completes it; a position at most once per workflow.</item>
/// <item>Scope: default, a department, or a division of that department; one active workflow per type and scope.</item>
/// <item>Activation needs every level to have enabled, non-obsolete positions. Workflows are deactivated, never deleted.</item>
/// <item>The configured method needs an active default workflow; that default cannot be deactivated or moved away
/// from the default scope while the type uses the configured method.</item>
/// <item>Every change is recorded field by field (previous and new value) in one change set per save.</item>
/// </list>
/// Pending transactions are not affected by configuration changes: phase 3 fixes their positions at submission.
/// </summary>
public sealed class ApprovalWorkflowService(
    IApprovalWorkflowRepository repository,
    IPositionApprovalRepository positions,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string UniqueNameIndex = "UX_Leave_ApprovalWorkflow_Name";
    public const string ActiveScopePrefix = "UX_Leave_ApprovalWorkflow_Active";

    private const string ChangedMessage =
        "The approval configuration was changed by someone else after you opened it. Reload it and try again.";

    /// <summary>
    /// Whether the workflow's transaction may still change: it is inactive and no approval run was ever routed through it
    /// (otherwise a new workflow is created for the other transaction).
    /// </summary>
    public async Task<bool> CanChangeTransactionTypeAsync(ApprovalWorkflow workflow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        return !workflow.IsActive && !await repository.WorkflowHasRunsAsync(workflow.Id, cancellationToken);
    }

    public async Task<ApprovalConfigurationSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        var setups = (await repository.GetSetupsAsync(cancellationToken)).ToDictionary(s => s.TransactionType);
        var workflows = await repository.GetWorkflowsAsync(cancellationToken);
        var levels = (await repository.GetWorkflowPositionsAsync(null, cancellationToken)).ToLookup(p => p.WorkflowId);
        var allPositions = (await positions.GetPositionsAsync(cancellationToken)).ToDictionary(p => p.Id);
        var departments = (await positions.GetDepartmentsAsync(cancellationToken)).ToDictionary(d => d.Id);
        var divisions = (await positions.GetDivisionsAsync(cancellationToken)).ToDictionary(d => d.Id);
        return new ApprovalConfigurationSnapshot(
            setups,
            [.. workflows.Select(w => new WorkflowWithLevels(w, ToLevels(levels[w.Id])))],
            allPositions,
            departments,
            divisions);
    }

    public Task<IReadOnlyList<ApprovalConfigHistory>> GetHistoryAsync(ApprovalTransactionType? type, int? workflowId, CancellationToken cancellationToken) =>
        repository.GetHistoryAsync(type, workflowId, cancellationToken);

    /// <summary>Sets the approval method of a transaction type. <paramref name="version"/> is null while it has no setup row.</summary>
    public Task<OperationResult<ApprovalSetup>> SaveSetupAsync(
        ApprovalTransactionType type,
        long? version,
        ApprovalMethod? method,
        byte? organogramLevels,
        CancellationToken cancellationToken)
    {
        if (!ApprovalTransactionTypes.IsDefined(type))
        {
            return Task.FromResult(OperationResult.NotFound<ApprovalSetup>("Unknown transaction type."));
        }

        if (method is not ApprovalMethod chosen || !Enum.IsDefined(chosen))
        {
            return Task.FromResult(OperationResult.Invalid<ApprovalSetup>("method", "Choose the approval method."));
        }

        if (ApprovalTransactionTypes.IsBatch(type) && chosen != ApprovalMethod.Configured)
        {
            return Task.FromResult(OperationResult.Invalid<ApprovalSetup>("method",
                $"{ApprovalTransactionTypes.Label(type)} must use the Configured Approval Workflow: a file has no single employee to follow the organogram from."));
        }

        if (chosen == ApprovalMethod.Organogram && organogramLevels is not (1 or 2))
        {
            return Task.FromResult(OperationResult.Invalid<ApprovalSetup>("organogramLevels", "The organogram method has 1 or 2 levels."));
        }

        return SaveAsync<ApprovalSetup>(async log =>
        {
            var snapshot = await LoadAsync(cancellationToken);
            var current = snapshot.Setups.GetValueOrDefault(type);
            if ((current is null && version is not null) || (current is not null && version != current.Version))
            {
                return OperationResult.Conflict<ApprovalSetup>(ChangedMessage);
            }

            if (chosen == ApprovalMethod.Configured && snapshot.ActiveDefault(type) is null)
            {
                return OperationResult.Invalid<ApprovalSetup>("method",
                    $"{ApprovalTransactionTypes.Label(type)} needs an active default workflow before it can use the Configured Approval Workflow.");
            }

            if (current is not null && current.HasSettings(chosen, organogramLevels))
            {
                return OperationResult.Succeeded(current);
            }

            ApprovalSetup saved;
            if (current is null)
            {
                saved = ApprovalSetup.Create(type, chosen, organogramLevels, log.UserId, log.UtcNow);
                await repository.InsertSetupAsync(saved, cancellationToken);
            }
            else
            {
                saved = current.WithSettings(chosen, organogramLevels, log.UserId, log.UtcNow);
                if (!await repository.TryUpdateSetupAsync(saved, current.Version, cancellationToken))
                {
                    return OperationResult.Conflict<ApprovalSetup>(ChangedMessage);
                }
            }

            log.Field(type, null, "Method", current is null ? null : MethodText(current.Method), MethodText(saved.Method));
            log.Field(type, null, "Organogram levels", current?.OrganogramLevels?.ToString(CultureInfo.InvariantCulture),
                saved.OrganogramLevels?.ToString(CultureInfo.InvariantCulture));
            return OperationResult.Succeeded(saved);
        }, cancellationToken);
    }

    /// <summary>Creates an inactive workflow (it can be activated once complete).</summary>
    public Task<OperationResult<ApprovalWorkflow>> CreateWorkflowAsync(WorkflowDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        if (details.TransactionType is not ApprovalTransactionType type || !ApprovalTransactionTypes.IsDefined(type))
        {
            return Task.FromResult(OperationResult.Invalid<ApprovalWorkflow>("transactionType", "Choose the transaction type."));
        }

        return SaveAsync<ApprovalWorkflow>(async log =>
        {
            var snapshot = await LoadAsync(cancellationToken);
            var errors = Validate(snapshot, details, type, null, active: false, out var scope);
            if (errors.Count > 0)
            {
                return OperationResult.Invalid<ApprovalWorkflow>(errors);
            }

            var workflow = ApprovalWorkflow.Create(type, details.TrimmedName!, scope, log.UserId, log.UtcNow);
            await repository.InsertWorkflowAsync(workflow, cancellationToken);
            await repository.ReplaceWorkflowPositionsAsync(workflow.Id, ToRows(workflow.Id, details.Levels), cancellationToken);

            log.Field(type, workflow.Id, "Workflow", null, "Created");
            log.Field(type, workflow.Id, "Name", null, workflow.Name);
            log.Field(type, workflow.Id, "Scope", null, snapshot.ScopeText(scope));
            log.Field(type, workflow.Id, "Status", null, "Inactive");
            foreach (var level in details.Levels.OrderBy(l => l.LevelNo))
            {
                log.Field(type, workflow.Id, $"Level {level.LevelNo}", null, snapshot.PositionsText(level.PositionIds));
            }

            return OperationResult.Succeeded(workflow);
        }, cancellationToken);
    }

    /// <summary>Saves name, scope and levels over the version the user opened. An active workflow must stay complete.</summary>
    public Task<OperationResult<ApprovalWorkflow>> UpdateWorkflowAsync(int id, long version, WorkflowDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        return SaveAsync<ApprovalWorkflow>(async log =>
        {
            var snapshot = await LoadAsync(cancellationToken);
            var current = snapshot.Workflows.FirstOrDefault(w => w.Workflow.Id == id);
            if (current is null)
            {
                return OperationResult.NotFound<ApprovalWorkflow>("The workflow does not exist.");
            }

            var workflow = current.Workflow;
            if (version != workflow.Version)
            {
                return OperationResult.Conflict<ApprovalWorkflow>(ChangedMessage);
            }

            // The transaction type can change only while nothing depends on it: the workflow is inactive (so it is not the
            // workflow of any type and scope) and no approval run was ever routed through it (runs keep their workflow).
            var type = workflow.TransactionType;
            if (details.TransactionType is ApprovalTransactionType requested && requested != workflow.TransactionType)
            {
                if (!ApprovalTransactionTypes.IsDefined(requested))
                {
                    return OperationResult.Invalid<ApprovalWorkflow>("transactionType", "Select a valid transaction.");
                }

                if (workflow.IsActive)
                {
                    return OperationResult.Invalid<ApprovalWorkflow>("transactionType",
                        "Deactivate the workflow before changing its transaction.");
                }

                if (await repository.WorkflowHasRunsAsync(id, cancellationToken))
                {
                    return OperationResult.Invalid<ApprovalWorkflow>("transactionType",
                        "Approvals were already routed through this workflow, so its transaction cannot change. Create a new workflow for the other transaction.");
                }

                type = requested;
            }

            var previousType = workflow.TransactionType;
            var errors = Validate(snapshot, details, type, id, workflow.IsActive, out var scope);
            if (errors.Count == 0 && workflow.IsActive && workflow.Scope.IsDefault && !scope.IsDefault && UsesConfigured(snapshot, type))
            {
                errors.Add(new(string.Empty,
                    $"This is the active default workflow of {ApprovalTransactionTypes.Label(type)}, which uses the Configured Approval Workflow; its scope cannot change."));
            }

            if (errors.Count > 0)
            {
                return OperationResult.Invalid<ApprovalWorkflow>(errors);
            }

            var updated = workflow.With(details.TrimmedName!, scope, workflow.IsActive, log.UserId, log.UtcNow, type);
            var levelsChanged = !SameLevels(current.Levels, details.Levels);
            if (updated.Name == workflow.Name && updated.Scope == workflow.Scope && !levelsChanged && type == previousType)
            {
                return OperationResult.Succeeded(workflow);
            }

            if (!await repository.TryUpdateWorkflowAsync(updated, workflow.Version, cancellationToken))
            {
                return OperationResult.Conflict<ApprovalWorkflow>(ChangedMessage);
            }

            if (levelsChanged)
            {
                await repository.ReplaceWorkflowPositionsAsync(id, ToRows(id, details.Levels), cancellationToken);
            }

            log.Changed(type, id, "Transaction", ApprovalTransactionTypes.Label(previousType), ApprovalTransactionTypes.Label(type));
            log.Changed(type, id, "Name", workflow.Name, updated.Name);
            log.Changed(type, id, "Scope", snapshot.ScopeText(workflow.Scope), snapshot.ScopeText(updated.Scope));
            for (byte level = 1; level <= ApprovalWorkflow.MaxLevels; level++)
            {
                var before = current.Levels.FirstOrDefault(l => l.LevelNo == level);
                var after = details.Levels.FirstOrDefault(l => l.LevelNo == level);
                log.Changed(type, id, $"Level {level}",
                    before is null ? null : snapshot.PositionsText(before.PositionIds),
                    after is null ? null : snapshot.PositionsText(after.PositionIds));
            }

            return OperationResult.Succeeded(updated);
        }, cancellationToken);
    }

    /// <summary>Activates a complete workflow; another active workflow of the same type and scope must be deactivated first.</summary>
    public Task<OperationResult<ApprovalWorkflow>> ActivateAsync(int id, long version, CancellationToken cancellationToken) =>
        SetActiveAsync(id, version, active: true, cancellationToken);

    /// <summary>Deactivates a workflow, unless it is the default a type using the configured method depends on.</summary>
    public Task<OperationResult<ApprovalWorkflow>> DeactivateAsync(int id, long version, CancellationToken cancellationToken) =>
        SetActiveAsync(id, version, active: false, cancellationToken);

    /// <summary>
    /// Which workflow (or method) would apply today to a transaction of <paramref name="employeeId"/>: the scope comes
    /// from the employee's current position. A preview of the configuration; routing comes in phase 3.
    /// </summary>
    public async Task<OperationResult<ApprovalPreview>> PreviewAsync(ApprovalTransactionType type, int employeeId, CancellationToken cancellationToken)
    {
        if (!ApprovalTransactionTypes.IsDefined(type))
        {
            return OperationResult.NotFound<ApprovalPreview>("Unknown transaction type.");
        }

        var employee = await positions.GetEmployeeAsync(employeeId, cancellationToken);
        if (employee is null)
        {
            return OperationResult.NotFound<ApprovalPreview>("The employee does not exist.");
        }

        var snapshot = await LoadAsync(cancellationToken);
        var positionId = await repository.GetEmployeePositionIdAsync(employeeId, cancellationToken);
        var position = positionId is int pid ? snapshot.Positions.GetValueOrDefault(pid) : null;
        var setup = snapshot.Setups.GetValueOrDefault(type);
        var label = ApprovalTransactionTypes.Label(type);

        if (setup is null)
        {
            return OperationResult.Succeeded(new ApprovalPreview(type, employee, position, null, null, null,
                $"{label} has no approval method yet, so such transactions cannot be submitted."));
        }

        if (setup.Method == ApprovalMethod.Organogram)
        {
            return OperationResult.Succeeded(new ApprovalPreview(type, employee, position, setup, null, null,
                setup.OrganogramLevels == 1
                    ? $"{label} uses the organogram with 1 level: the first eligible Leave Recommender above the employee's position gives final approval."
                    : $"{label} uses the organogram with 2 levels: the first eligible Leave Recommender above the employee's position recommends, then the next eligible Leave Approver above it approves."));
        }

        if (position is null)
        {
            return OperationResult.Succeeded(new ApprovalPreview(type, employee, null, setup, null, null,
                "The employee has no current position, so no department or division workflow can be chosen."));
        }

        var active = snapshot.Workflows.Where(w => w.Workflow.TransactionType == type && w.Workflow.IsActive).ToList();
        var chosen = WorkflowRules.Resolve(active.Select(w => w.Workflow), position.DepartmentId, position.DivisionId);
        var match = chosen is null ? null : active.First(w => w.Workflow.Id == chosen.Id);
        var matchedBy = chosen is null ? null : chosen.Scope.IsDivision ? "Division" : chosen.Scope.IsDefault ? "Default" : "Department";
        return OperationResult.Succeeded(new ApprovalPreview(type, employee, position, setup, match, matchedBy,
            match is null
                ? $"No active workflow applies (the default workflow of {label} is missing)."
                : $"{label} uses \"{match.Workflow.Name}\" ({matchedBy!.ToLowerInvariant()} match), {match.Levels.Count} level(s)."));
    }

    private async Task<OperationResult<ApprovalWorkflow>> SetActiveAsync(int id, long version, bool active, CancellationToken cancellationToken) =>
        await SaveAsync<ApprovalWorkflow>(async log =>
        {
            var snapshot = await LoadAsync(cancellationToken);
            var current = snapshot.Workflows.FirstOrDefault(w => w.Workflow.Id == id);
            if (current is null)
            {
                return OperationResult.NotFound<ApprovalWorkflow>("The workflow does not exist.");
            }

            var workflow = current.Workflow;
            if (version != workflow.Version)
            {
                return OperationResult.Conflict<ApprovalWorkflow>(ChangedMessage);
            }

            if (workflow.IsActive == active)
            {
                return OperationResult.Succeeded(workflow);
            }

            var type = workflow.TransactionType;
            if (active)
            {
                var errors = LevelErrors(snapshot, current.Levels, forActivation: true);
                if (ScopeConflict(snapshot, type, workflow.Scope, id) is { } conflict)
                {
                    errors.Add(conflict);
                }

                if (errors.Count > 0)
                {
                    return OperationResult.Invalid<ApprovalWorkflow>(errors);
                }
            }
            else if (workflow.Scope.IsDefault && UsesConfigured(snapshot, type))
            {
                return OperationResult.Invalid<ApprovalWorkflow>(string.Empty,
                    $"This is the default workflow of {ApprovalTransactionTypes.Label(type)}, which uses the Configured Approval Workflow. " +
                    "Activate another default workflow first, or change the approval method.");
            }

            var updated = workflow.With(workflow.Name, workflow.Scope, active, log.UserId, log.UtcNow);
            if (!await repository.TryUpdateWorkflowAsync(updated, workflow.Version, cancellationToken))
            {
                return OperationResult.Conflict<ApprovalWorkflow>(ChangedMessage);
            }

            log.Field(type, id, "Status", Status(workflow.IsActive), Status(active));
            return OperationResult.Succeeded(updated);
        }, cancellationToken);

    private static List<FieldError> Validate(
        ApprovalConfigurationSnapshot snapshot,
        WorkflowDetails details,
        ApprovalTransactionType type,
        int? excludingId,
        bool active,
        out WorkflowScope scope)
    {
        var errors = new List<FieldError>();
        var name = details.TrimmedName;
        if (name is null)
        {
            errors.Add(new("name", "The workflow name is required."));
        }
        else if (name.Length > ApprovalWorkflow.NameMaxLength)
        {
            errors.Add(new("name", $"The workflow name may have at most {ApprovalWorkflow.NameMaxLength} characters."));
        }
        else if (snapshot.Workflows.Any(w => w.Workflow.TransactionType == type && w.Workflow.Id != excludingId
                     && string.Equals(w.Workflow.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add(new("name", $"A {ApprovalTransactionTypes.Label(type)} workflow named \"{name}\" already exists."));
        }

        scope = WorkflowScope.Default;
        if (ApprovalTransactionTypes.IsBatch(type) && (details.DivisionId is not null || details.DepartmentId is not null))
        {
            // A bulk upload batch has no employee, so only the default workflow can apply to it.
            errors.Add(new("departmentId", $"{ApprovalTransactionTypes.Label(type)} workflows apply to the whole file, so they have the default scope only."));
            return errors;
        }

        if (details.DivisionId is int divisionId)
        {
            if (!snapshot.Divisions.TryGetValue(divisionId, out var division) || !division.Enabled)
            {
                errors.Add(new("divisionId", "Select an enabled division."));
            }
            else if (details.DepartmentId is int dept && dept != division.DepartmentId)
            {
                errors.Add(new("divisionId", $"{division.Name} does not belong to the selected department."));
            }
            else
            {
                scope = new WorkflowScope(division.DepartmentId, divisionId);
            }
        }
        else if (details.DepartmentId is int departmentId)
        {
            if (!snapshot.Departments.TryGetValue(departmentId, out var department) || !department.Enabled)
            {
                errors.Add(new("departmentId", "Select an enabled department."));
            }
            else
            {
                scope = new WorkflowScope(departmentId, null);
            }
        }

        errors.AddRange(LevelErrors(snapshot, details.Levels, forActivation: active));
        if (active && errors.Count == 0 && ScopeConflict(snapshot, type, scope, excludingId) is { } conflict)
        {
            errors.Add(conflict);
        }

        return errors;
    }

    private static List<FieldError> LevelErrors(ApprovalConfigurationSnapshot snapshot, IReadOnlyList<WorkflowLevel> levels, bool forActivation)
    {
        var errors = WorkflowRules.Check(levels, forActivation).Select(message => new FieldError("levels", message)).ToList();
        foreach (var level in levels.OrderBy(l => l.LevelNo))
        {
            foreach (var positionId in level.PositionIds)
            {
                if (!snapshot.Positions.TryGetValue(positionId, out var position))
                {
                    errors.Add(new("levels", $"Level {level.LevelNo}: position {positionId.ToString(CultureInfo.InvariantCulture)} does not exist."));
                }
                else if (!position.IsActive)
                {
                    errors.Add(new("levels", $"Level {level.LevelNo}: {position.Description.Trim()} is disabled or obsolete."));
                }
            }
        }

        return errors;
    }

    private static FieldError? ScopeConflict(ApprovalConfigurationSnapshot snapshot, ApprovalTransactionType type, WorkflowScope scope, int? excludingId)
    {
        var other = snapshot.Workflows.Select(w => w.Workflow).FirstOrDefault(w =>
            w.TransactionType == type && w.IsActive && w.Id != excludingId && w.Scope == scope);
        return other is null
            ? null
            : new FieldError(string.Empty,
                $"\"{other.Name}\" is already the active {snapshot.ScopeText(scope).ToLowerInvariant()} workflow of {ApprovalTransactionTypes.Label(type)}. Deactivate it first.");
    }

    private static bool UsesConfigured(ApprovalConfigurationSnapshot snapshot, ApprovalTransactionType type) =>
        snapshot.Setups.GetValueOrDefault(type)?.Method == ApprovalMethod.Configured;

    private static bool SameLevels(IReadOnlyList<WorkflowLevel> a, IReadOnlyList<WorkflowLevel> b) =>
        a.Count == b.Count && a.OrderBy(l => l.LevelNo).Zip(b.OrderBy(l => l.LevelNo))
            .All(pair => pair.First.LevelNo == pair.Second.LevelNo
                && pair.First.PositionIds.Order().SequenceEqual(pair.Second.PositionIds.Order()));

    private static IReadOnlyList<WorkflowLevel> ToLevels(IEnumerable<ApprovalWorkflowPosition> rows) =>
        [.. rows.GroupBy(r => r.LevelNo).OrderBy(g => g.Key).Select(g => new WorkflowLevel(g.Key, [.. g.Select(r => r.PositionId).Order()]))];

    private static List<ApprovalWorkflowPosition> ToRows(int workflowId, IReadOnlyList<WorkflowLevel> levels) =>
        [.. levels.SelectMany(l => l.PositionIds.Distinct().Select(p => new ApprovalWorkflowPosition(workflowId, l.LevelNo, p)))];

    private static string MethodText(ApprovalMethod method) =>
        method == ApprovalMethod.Configured ? "Configured Approval Workflow" : "Organogram Approval Workflow";

    private static string Status(bool active) => active ? "Active" : "Inactive";

    /// <summary>The field-level history of one save, written when the save succeeds.</summary>
    private sealed class ChangeLog(int userId, DateTime utcNow)
    {
        private readonly Guid changeSetId = Guid.NewGuid();

        public int UserId { get; } = userId;

        public DateTime UtcNow { get; } = utcNow;

        public List<ApprovalConfigHistory> Entries { get; } = [];

        public void Field(ApprovalTransactionType type, int? workflowId, string field, string? previous, string? now)
        {
            if (previous is null && now is null)
            {
                return;
            }

            Entries.Add(ApprovalConfigHistory.Record(changeSetId, type, workflowId, field, previous, now, UserId, UtcNow));
        }

        public void Changed(ApprovalTransactionType type, int workflowId, string field, string? previous, string? now)
        {
            if (!string.Equals(previous, now, StringComparison.Ordinal))
            {
                Field(type, workflowId, field, previous, now);
            }
        }
    }

    private async Task<OperationResult<T>> SaveAsync<T>(Func<ChangeLog, Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        var log = new ChangeLog(currentUser.UserId, UtcNowToTheSecond());
        try
        {
            return await repository.ExecuteInTransactionAsync(async () =>
            {
                var result = await work(log);
                if (result.Status == OperationStatus.Succeeded && log.Entries.Count > 0)
                {
                    await repository.AddHistoryAsync(log.Entries, cancellationToken);
                }

                return result;
            }, cancellationToken);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueNameIndex))
        {
            return OperationResult.Invalid<T>("name", "Another workflow of this transaction type already has this name.");
        }
        catch (UniqueConstraintViolationException exception) when (exception.ConstraintName?.StartsWith(ActiveScopePrefix, StringComparison.OrdinalIgnoreCase) == true)
        {
            return OperationResult.Invalid<T>(string.Empty, "Another workflow is already active for this transaction type and scope. Deactivate it first.");
        }
        catch (UniqueConstraintViolationException)
        {
            return OperationResult.Conflict<T>(ChangedMessage);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<T>(ChangedMessage);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<T>("Another approval configuration change is being saved. Wait a moment and try again.");
        }
    }

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
