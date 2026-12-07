using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Application.PositionApprovals;

/// <summary>Result of a change: the change set it was saved under (null when nothing needed saving).</summary>
public sealed record PositionApprovalChange(Guid? ChangeSetId);

/// <summary>Identifies a shared row by natural key plus the end date the user saw.</summary>
public sealed record ReportingLineKey(int SuperiorPositionId, int SubordinatePositionId, DateOnly StartDate, DateOnly? ExpectedEndDate);

/// <inheritdoc cref="ReportingLineKey"/>
public sealed record ActingKey(int PositionId, int EmployeeId, DateOnly StartDate, DateOnly? ExpectedEndDate);

/// <summary>
/// Position Approval Setup (Phase 1 of the approval workflow): Leave Recommender / Leave Approver per position, and the
/// reporting lines and acting appointments SHARED with Overtime.
/// <list type="bullet">
/// <item>Rights belong to positions; the holder is the incumbent, or an active acting employee instead.</item>
/// <item>Roles: one row per position with an integer version; every saved change is recorded with its previous values.</item>
/// <item>Shared rows: changed row by row (never a delete-and-re-insert of a position's rows), only while they still have
/// the values that were read, one Leave change at a time (exclusive lock), never backdated, and logged in
/// dbo.Leave_PositionStructureChange. Overtime's approval flags are never written.</item>
/// <item>Existing invalid data is reported as exceptions, never corrected automatically.</item>
/// </list>
/// Remaining risk (documented, not preventable from Leave): an Overtime save of a position page opened before a Leave
/// change re-writes that position's rows and drops the Leave change; such changes are reported as exceptions.
/// </summary>
public sealed class PositionApprovalService(
    IPositionApprovalRepository repository,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    private const string ChangedMessage =
        "The position configuration was changed by someone else after you opened it. Reload it and try again.";

    private const string LockedMessage =
        "Another position change is being saved. Wait a moment and try again.";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<PositionApprovalSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        var schema = await repository.GetSharedSchemaStatusAsync(cancellationToken);
        var positions = (await repository.GetPositionsAsync(cancellationToken)).ToDictionary(p => p.Id);
        var employees = (await repository.GetEmployeesAsync(cancellationToken)).ToDictionary(e => e.Id);
        var structure = await repository.GetSharedStructureAsync(schema, cancellationToken);
        var roles = (await repository.GetRolesAsync(cancellationToken)).ToDictionary(r => r.PositionId);
        var master = await repository.GetMasterApproverPositionIdAsync(cancellationToken);
        var changes = await repository.GetStructureChangesAsync(null, cancellationToken);
        return new PositionApprovalSnapshot(Today, schema, positions, employees, structure, roles, master, changes);
    }

    public Task<IReadOnlyList<PositionApprovalRoleHistory>> GetRoleHistoryAsync(int positionId, CancellationToken cancellationToken) =>
        repository.GetRoleHistoryAsync(positionId, cancellationToken);

    public Task<IReadOnlyList<Platinum.Leave.Application.LeaveRequests.OrganisationUnit>> GetDepartmentsAsync(CancellationToken cancellationToken) =>
        repository.GetDepartmentsAsync(cancellationToken);

    public Task<IReadOnlyList<Platinum.Leave.Application.LeaveRequests.OrganisationUnit>> GetDivisionsAsync(CancellationToken cancellationToken) =>
        repository.GetDivisionsAsync(cancellationToken);

    /// <summary>Employees employed today, by name, employee code or Employee ID; an exact id or code first; at most 50.</summary>
    public async Task<IReadOnlyList<EmployeeInfo>> SearchEmployeesAsync(string? search, CancellationToken cancellationToken)
    {
        var text = search?.Trim() ?? string.Empty;
        int? id = text.Length > 0 && text.All(char.IsAsciiDigit) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
        var today = Today;
        return [.. (await repository.GetEmployeesAsync(cancellationToken))
            .Where(e => e.IsEmployedOn(today))
            .Where(e => text.Length == 0
                || e.Id == id
                || e.FullName.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (e.EmpCode?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(e => e.Id == id || string.Equals(e.EmpCode, text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .Take(50)];
    }

    /// <summary>
    /// Saves the Leave Recommender / Leave Approver check boxes. <paramref name="version"/> is the version the user
    /// opened (null when the position had no role row yet); a different stored version is a conflict.
    /// </summary>
    public async Task<OperationResult<PositionApprovalChange>> SaveRolesAsync(
        int positionId,
        long? version,
        bool isRecommender,
        bool isApprover,
        CancellationToken cancellationToken)
    {
        var position = await repository.GetPositionAsync(positionId, cancellationToken);
        if (position is null)
        {
            return OperationResult.NotFound<PositionApprovalChange>("The position does not exist.");
        }

        if ((isRecommender || isApprover) && !position.IsActive)
        {
            return OperationResult.Invalid<PositionApprovalChange>(string.Empty,
                $"{position.Description} is disabled or obsolete, so it cannot be given Leave approval roles.");
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        try
        {
            return await repository.ExecuteInTransactionAsync(async () =>
            {
                var current = await repository.GetRoleAsync(positionId, cancellationToken);
                if (current is null)
                {
                    if (version is not null)
                    {
                        return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
                    }

                    if (!isRecommender && !isApprover)
                    {
                        return OperationResult.Succeeded(new PositionApprovalChange(null));
                    }

                    var created = PositionApprovalRole.Create(positionId, isRecommender, isApprover, userId, now);
                    await repository.InsertRoleAsync(created, cancellationToken);
                    await repository.AddRoleHistoryAsync(PositionApprovalRoleHistory.Record(null, created, userId, now), cancellationToken);
                    return OperationResult.Succeeded(new PositionApprovalChange(Guid.NewGuid()));
                }

                if (version != current.Version)
                {
                    return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
                }

                if (current.HasRoles(isRecommender, isApprover))
                {
                    return OperationResult.Succeeded(new PositionApprovalChange(null));
                }

                var updated = current.WithRoles(isRecommender, isApprover, userId, now);
                if (!await repository.TryUpdateRoleAsync(updated, current.Version, cancellationToken))
                {
                    return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
                }

                await repository.AddRoleHistoryAsync(PositionApprovalRoleHistory.Record(current, updated, userId, now), cancellationToken);
                return OperationResult.Succeeded(new PositionApprovalChange(Guid.NewGuid()));
            }, lockStructure: false, cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            // Another user created this position's role row at the same moment.
            return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
        }
    }

    /// <summary>
    /// <paramref name="subordinatePositionId"/> reports to <paramref name="superiorPositionId"/> (or to nobody) from
    /// <paramref name="effectiveDate"/> (today or later). <paramref name="expectedSuperiorPositionId"/> is the superior
    /// in force on that date when the user opened the page (null = none); if it changed since, nothing is saved.
    /// A line that starts on the effective date (e.g. entered wrongly today) is deleted and replaced: a same-day correction.
    /// With <paramref name="newLineOnly"/> (Add Position on the superior's page) the subordinate must not report to any
    /// position on or after the effective date: an existing line is never ended or replaced silently (the user ends or
    /// deletes it on the current superior's page first).
    /// </summary>
    public Task<OperationResult<PositionApprovalChange>> ChangeSuperiorAsync(
        int subordinatePositionId,
        int? superiorPositionId,
        DateOnly effectiveDate,
        int? expectedSuperiorPositionId,
        CancellationToken cancellationToken,
        bool newLineOnly = false) =>
        ChangeStructureAsync(async (snapshot, log) =>
        {
            if (!snapshot.Positions.TryGetValue(subordinatePositionId, out var subordinate))
            {
                return OperationResult.NotFound<PositionApprovalChange>("The position does not exist.");
            }

            if (newLineOnly)
            {
                var existing = snapshot.Structure.Lines
                    .Where(line => line.SubordinatePositionId == subordinatePositionId && (line.EndDate is null || line.EndDate >= effectiveDate))
                    .OrderBy(line => line.StartDate)
                    .FirstOrDefault();
                if (existing is not null)
                {
                    var period = existing.StartDate > effectiveDate ? $" from {Date(existing.StartDate)}" : string.Empty;
                    return Invalid(existing.SuperiorPositionId == superiorPositionId
                        ? $"{subordinate.Description} already reports to {snapshot.NameOf(existing.SuperiorPositionId)}{period}."
                        : $"{subordinate.Description} already reports to {snapshot.NameOf(existing.SuperiorPositionId)}{period}. " +
                          "A position reports to one position only. To move it, first end or delete its reporting line on the " +
                          $"{snapshot.NameOf(existing.SuperiorPositionId)} page (Positions Reporting Here).");
                }
            }

            PositionInfo? superior = null;
            if (superiorPositionId is int superiorId)
            {
                if (!snapshot.Positions.TryGetValue(superiorId, out superior) || !superior.IsActive)
                {
                    return Invalid("Select an enabled position that is not obsolete as the superior.");
                }

                if (!subordinate.IsActive)
                {
                    return Invalid($"{subordinate.Description} is disabled or obsolete, so it cannot be given a new reporting line.");
                }
            }

            var inForce = snapshot.SuperiorLinesOn(subordinatePositionId, effectiveDate);
            int? actual = inForce.Count == 1 ? inForce[0].SuperiorPositionId : null;
            if (inForce.Count <= 1 && actual != expectedSuperiorPositionId)
            {
                return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
            }

            var plan = ReportingLineRules.PlanSuperiorChange(
                snapshot.Structure.Lines, subordinatePositionId, superiorPositionId, effectiveDate, snapshot.Today, snapshot.NameOf);
            return plan.Succeeded
                ? await ApplyAsync(snapshot, plan.Value!, superior, subordinate, log)
                : Invalid(plan.Error!);
        }, cancellationToken);

    /// <summary>Ends a reporting line (or moves a current or future end). Never before today.</summary>
    public Task<OperationResult<PositionApprovalChange>> EndReportingLineAsync(ReportingLineKey key, DateOnly? endDate, CancellationToken cancellationToken) =>
        ChangeStructureAsync(async (snapshot, log) =>
        {
            ArgumentNullException.ThrowIfNull(key);

            var line = FindLine(snapshot, key, out var problem);
            if (line is null)
            {
                return problem!;
            }

            var plan = ReportingLineRules.PlanEnd(snapshot.Structure.Lines, line, endDate, snapshot.Today, snapshot.NameOf);
            return plan.Succeeded
                ? await ApplyAsync(snapshot, plan.Value!, null, snapshot.Positions.GetValueOrDefault(line.SubordinatePositionId), log)
                : Invalid(plan.Error!);
        }, cancellationToken);

    /// <summary>Deletes a reporting line that starts today or later (it has no history yet).</summary>
    public Task<OperationResult<PositionApprovalChange>> DeleteReportingLineAsync(ReportingLineKey key, CancellationToken cancellationToken) =>
        ChangeStructureAsync(async (snapshot, log) =>
        {
            ArgumentNullException.ThrowIfNull(key);

            var line = FindLine(snapshot, key, out var problem);
            if (line is null)
            {
                return problem!;
            }

            var plan = ReportingLineRules.PlanDelete(line, snapshot.Today);
            return plan.Succeeded
                ? await ApplyAsync(snapshot, plan.Value!, null, null, log)
                : Invalid(plan.Error!);
        }, cancellationToken);

    /// <summary>
    /// Appoints <paramref name="employeeId"/> to act in <paramref name="positionId"/> from <paramref name="startDate"/>
    /// (today or later). While active, the acting employee replaces the incumbent for Leave approvals.
    /// </summary>
    public Task<OperationResult<PositionApprovalChange>> AddActingAsync(
        int positionId,
        int employeeId,
        DateOnly startDate,
        DateOnly? endDate,
        CancellationToken cancellationToken) =>
        ChangeStructureAsync(async (snapshot, log) =>
        {
            if (!snapshot.Positions.TryGetValue(positionId, out var position))
            {
                return OperationResult.NotFound<PositionApprovalChange>("The position does not exist.");
            }

            if (!position.IsActive)
            {
                return Invalid($"{position.Description} is disabled or obsolete, so nobody can be appointed to act in it.");
            }

            if (!snapshot.Employees.TryGetValue(employeeId, out var employee))
            {
                return Invalid("Select an employee.");
            }

            if (!employee.IsEmployedOn(startDate))
            {
                return Invalid($"{employee.FullName} is not employed on {Date(startDate)}.");
            }

            if (position.IncumbentEmployeeId == employeeId)
            {
                return Invalid($"{employee.FullName} already holds {position.Description} permanently.");
            }

            var error = ActingRules.CheckAdd([.. snapshot.ActingIn(positionId)], startDate, endDate, snapshot.Today);
            if (error is not null)
            {
                return Invalid(error);
            }

            var anchorId = await EnsureAnchorAsync(snapshot, position, log);
            await repository.InsertActingAsync(anchorId, position, employee, startDate, endDate, log.UtcNow, snapshot.Schema, log.CancellationToken);
            log.Changes.Add(PositionStructureChange.Acting(log.ChangeSetId, StructureChangeType.Added, positionId, employeeId,
                startDate, endDate, null, log.UserId, log.UtcNow));
            return OperationResult.Succeeded(new PositionApprovalChange(log.ChangeSetId));
        }, cancellationToken);

    /// <summary>Ends an acting appointment (or moves a current or future end). Never before today.</summary>
    public Task<OperationResult<PositionApprovalChange>> EndActingAsync(ActingKey key, DateOnly? endDate, CancellationToken cancellationToken) =>
        ChangeStructureAsync(async (snapshot, log) =>
        {
            ArgumentNullException.ThrowIfNull(key);

            var appointment = FindActing(snapshot, key, out var problem);
            if (appointment is null)
            {
                return problem!;
            }

            var error = ActingRules.CheckEnd([.. snapshot.ActingIn(key.PositionId)], appointment, endDate, snapshot.Today);
            if (error is not null)
            {
                return Invalid(error);
            }

            if (!await repository.TryEndActingAsync(appointment, endDate, log.UtcNow, log.CancellationToken))
            {
                return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
            }

            log.Changes.Add(PositionStructureChange.Acting(log.ChangeSetId, StructureChangeType.EndDateChanged, appointment.PositionId,
                appointment.EmployeeId, appointment.StartDate, endDate, appointment.EndDate, log.UserId, log.UtcNow));
            return OperationResult.Succeeded(new PositionApprovalChange(log.ChangeSetId));
        }, cancellationToken);

    /// <summary>Deletes an acting appointment that starts today or later (it has no history yet).</summary>
    public Task<OperationResult<PositionApprovalChange>> DeleteActingAsync(ActingKey key, CancellationToken cancellationToken) =>
        ChangeStructureAsync(async (snapshot, log) =>
        {
            ArgumentNullException.ThrowIfNull(key);

            var appointment = FindActing(snapshot, key, out var problem);
            if (appointment is null)
            {
                return problem!;
            }

            var error = ActingRules.CheckDelete(appointment, snapshot.Today);
            if (error is not null)
            {
                return Invalid(error);
            }

            if (!await repository.TryDeleteActingAsync(appointment, log.CancellationToken))
            {
                return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
            }

            log.Changes.Add(PositionStructureChange.Acting(log.ChangeSetId, StructureChangeType.Deleted, appointment.PositionId,
                appointment.EmployeeId, appointment.StartDate, appointment.EndDate, null, log.UserId, log.UtcNow));
            return OperationResult.Succeeded(new PositionApprovalChange(log.ChangeSetId));
        }, cancellationToken);

    /// <summary>The changes of one save, logged together when it succeeds.</summary>
    private sealed class ChangeLog(Guid changeSetId, int userId, DateTime utcNow, CancellationToken cancellationToken)
    {
        public Guid ChangeSetId { get; } = changeSetId;

        public int UserId { get; } = userId;

        public DateTime UtcNow { get; } = utcNow;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public List<PositionStructureChange> Changes { get; } = [];
    }

    /// <summary>
    /// Runs a change of the shared rows: checks the shared schema, takes the structure lock, re-reads everything inside
    /// the transaction (so the rules see the latest data) and logs the changes when the work succeeds.
    /// </summary>
    private async Task<OperationResult<PositionApprovalChange>> ChangeStructureAsync(
        Func<PositionApprovalSnapshot, ChangeLog, Task<OperationResult<PositionApprovalChange>>> work,
        CancellationToken cancellationToken)
    {
        var schema = await repository.GetSharedSchemaStatusAsync(cancellationToken);
        if (!schema.CanEdit)
        {
            return OperationResult.Conflict<PositionApprovalChange>(
                "Reporting lines and acting appointments cannot be changed from Leave in this database: " + string.Join(" ", schema.Problems));
        }

        var log = new ChangeLog(Guid.NewGuid(), currentUser.UserId, UtcNowToTheSecond(), cancellationToken);
        try
        {
            return await repository.ExecuteInTransactionAsync(async () =>
            {
                var snapshot = await LoadAsync(cancellationToken);
                var result = await work(snapshot, log);
                if (result.Status == OperationStatus.Succeeded && log.Changes.Count > 0)
                {
                    await repository.AddStructureChangesAsync(log.Changes, log.CancellationToken);
                }

                return result;
            }, lockStructure: true, cancellationToken);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<PositionApprovalChange>(LockedMessage);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
        }
        catch (UniqueConstraintViolationException)
        {
            // e.g. Overtime created the same position's anchor row at the same moment.
            return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
        }
    }

    private async Task<OperationResult<PositionApprovalChange>> ApplyAsync(
        PositionApprovalSnapshot snapshot,
        ReportingLineChange change,
        PositionInfo? superior,
        PositionInfo? subordinate,
        ChangeLog log)
    {
        foreach (var line in change.Deletes)
        {
            if (!await repository.TryDeleteReportingLineAsync(line, log.CancellationToken))
            {
                return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
            }

            log.Changes.Add(PositionStructureChange.ReportingLine(log.ChangeSetId, StructureChangeType.Deleted,
                line.SuperiorPositionId, line.SubordinatePositionId, line.StartDate, line.EndDate, null, log.UserId, log.UtcNow));
        }

        foreach (var end in change.Ends)
        {
            if (!await repository.TryEndReportingLineAsync(end.Line, end.EndDate, log.UtcNow, log.CancellationToken))
            {
                return OperationResult.Conflict<PositionApprovalChange>(ChangedMessage);
            }

            log.Changes.Add(PositionStructureChange.ReportingLine(log.ChangeSetId, StructureChangeType.EndDateChanged,
                end.Line.SuperiorPositionId, end.Line.SubordinatePositionId, end.Line.StartDate, end.EndDate, end.Line.EndDate, log.UserId, log.UtcNow));
        }

        if (change.Add is { } add)
        {
            var anchorId = await EnsureAnchorAsync(snapshot, superior!, log);
            await repository.InsertReportingLineAsync(anchorId, add, subordinate!, log.UtcNow, snapshot.Schema, log.CancellationToken);
            log.Changes.Add(PositionStructureChange.ReportingLine(log.ChangeSetId, StructureChangeType.Added,
                add.SuperiorPositionId, add.SubordinatePositionId, add.StartDate, add.EndDate, null, log.UserId, log.UtcNow));
        }

        return OperationResult.Succeeded(new PositionApprovalChange(log.ChangeSetId));
    }

    /// <summary>The position's dbo.Payroll_PositionApprovalConfig row; created (Overtime flags off) when it has none.</summary>
    private async Task<Guid> EnsureAnchorAsync(PositionApprovalSnapshot snapshot, PositionInfo position, ChangeLog log)
    {
        if (snapshot.AnchorOf(position.Id) is { } anchor)
        {
            return anchor.Id;
        }

        var id = await repository.InsertAnchorAsync(position, log.UserId, log.UtcNow, snapshot.Schema, log.CancellationToken);
        log.Changes.Add(PositionStructureChange.AnchorCreated(log.ChangeSetId, position.Id, log.UserId, log.UtcNow));
        return id;
    }

    private static ReportingLine? FindLine(PositionApprovalSnapshot snapshot, ReportingLineKey key, out OperationResult<PositionApprovalChange>? problem)
    {
        var matches = snapshot.Structure.Lines
            .Where(l => l.SuperiorPositionId == key.SuperiorPositionId && l.SubordinatePositionId == key.SubordinatePositionId && l.StartDate == key.StartDate)
            .ToList();
        problem = matches.Count == 1 && matches[0].EndDate == key.ExpectedEndDate
            ? null
            : OperationResult.Conflict<PositionApprovalChange>(matches.Count > 1
                ? "More than one identical reporting line exists (see Configuration Exceptions); it cannot be changed from Leave."
                : ChangedMessage);
        return problem is null ? matches[0] : null;
    }

    private static ActingAppointment? FindActing(PositionApprovalSnapshot snapshot, ActingKey key, out OperationResult<PositionApprovalChange>? problem)
    {
        var matches = snapshot.Structure.Acting
            .Where(a => a.PositionId == key.PositionId && a.EmployeeId == key.EmployeeId && a.StartDate == key.StartDate)
            .ToList();
        problem = matches.Count == 1 && matches[0].EndDate == key.ExpectedEndDate
            ? null
            : OperationResult.Conflict<PositionApprovalChange>(matches.Count > 1
                ? "More than one identical acting appointment exists (see Configuration Exceptions); it cannot be changed from Leave."
                : ChangedMessage);
        return problem is null ? matches[0] : null;
    }

    private static OperationResult<PositionApprovalChange> Invalid(string message) =>
        OperationResult.Invalid<PositionApprovalChange>(string.Empty, message);

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    // The audit columns store whole seconds; truncate so returned values match what was persisted.
    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
