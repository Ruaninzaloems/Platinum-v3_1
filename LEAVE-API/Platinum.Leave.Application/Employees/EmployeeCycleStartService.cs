using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.Employees;

/// <summary>dbo.Leave_EmployeeCycleStart and its history (script 24). Current rows come with <see cref="EmployeeLeaveData"/>.</summary>
public interface IEmployeeCycleStartRepository
{
    /// <summary>The employee's history, oldest first (ChangedDate, then Id).</summary>
    Task<IReadOnlyList<EmployeeCycleStartHistory>> GetHistoryAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>Per Leave Type id: the latest effective date of the employee's accrual-run or cycle-end ledger entries.</summary>
    Task<IReadOnlyDictionary<int, DateOnly>> LastCyclePostingsAsync(int employeeId, CancellationToken cancellationToken);

    Task InsertAsync(EmployeeCycleStart row, CancellationToken cancellationToken);

    /// <summary>One conditional UPDATE on the row's ModifiedDate (or NULL ModifiedDate and CreatedDate); false when it no longer matches.</summary>
    Task<bool> TryUpdateAsync(EmployeeCycleStart updated, EmployeeCycleStart expected, CancellationToken cancellationToken);

    Task AddHistoryAsync(EmployeeCycleStartHistory history, CancellationToken cancellationToken);
}

/// <param name="LockedReason">Why the row can no longer be changed (accruals or cycle ends posted under it), or null.</param>
public sealed record CycleStartRowView(EmployeeCycleStart Row, string LeaveType, string? LockedReason);

/// <summary>A Leave Type that can have cycle start dates: an Employee start date cycle the employee is (or was) entitled to.</summary>
/// <param name="PostedUntil">The latest accrual or cycle-end posting; a new date must be after it.</param>
public sealed record CycleStartOption(int LeaveTypeId, string Description, int CycleLengthMonths, DateOnly? PostedUntil);

public sealed record EmployeeCycleStartView(
    int EmployeeId,
    DateOnly? JoiningDate,
    IReadOnlyList<CycleStartRowView> Rows,
    IReadOnlyList<CycleStartOption> Options,
    IReadOnlyList<EmployeeCycleStartHistory> History);

/// <summary>
/// Cycle start dates per employee and Leave Type (employment change design §6, E5). A date restarts the Leave Type's
/// Employee start date cycles; the cycle in progress ends the day before. Every write re-reads the employee inside one
/// transaction holding the shared entitlement lock, and writes history. A date is refused, and an existing row locked,
/// once accrual or cycle-end entries of the Leave Type are posted on or after the earliest date it affects, because
/// processed periods are never reopened.
/// </summary>
public sealed class EmployeeCycleStartService(
    IEmployeeLeaveDataReader reader,
    IEmployeeAssignmentRepository assignments,
    IEmployeeCycleStartRepository cycleStarts,
    ILeaveTypeRepository leaveTypes,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    private const string ChangedMessage =
        "This cycle start date was changed by another user after you opened it. Reload the employee, then make your change again.";

    private const string LockMessage =
        "Another leave entitlement change is being saved right now, so this one was not saved. Wait a moment, then try again.";

    public async Task<EmployeeCycleStartView?> GetAsync(int employeeId, CancellationToken cancellationToken)
    {
        var data = await reader.LoadForEmployeeAsync(employeeId, cancellationToken);
        if (data.Employees.Count == 0)
        {
            return null;
        }

        var state = await StateAsync(data, cancellationToken);
        return new EmployeeCycleStartView(
            employeeId,
            state.Employee.JoiningDate,
            [.. (data.CycleStarts ?? [])
                .OrderBy(r => r.Status == AssignmentStatus.Active ? 0 : 1).ThenBy(r => Name(state, r.LeaveTypeId)).ThenBy(r => r.StartDate)
                .Select(r => new CycleStartRowView(r, Name(state, r.LeaveTypeId),
                    r.Status == AssignmentStatus.Active ? LockedReason(state, r.LeaveTypeId, r.StartDate) : null))],
            [.. state.Options.Values.OrderBy(o => o.Description, StringComparer.OrdinalIgnoreCase)],
            await cycleStarts.GetHistoryAsync(employeeId, cancellationToken));
    }

    public Task<OperationResult<EmployeeCycleStart>> CreateAsync(int employeeId, CycleStartDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var shapeErrors = details.Validate();
        return shapeErrors.Count > 0
            ? Task.FromResult(OperationResult.Invalid<EmployeeCycleStart>(shapeErrors))
            : LockedAsync(employeeId, async state =>
            {
                var errors = Validate(state, details.LeaveTypeId!.Value, details.StartDate!.Value, current: null);
                if (errors.Count > 0)
                {
                    return OperationResult.Invalid<EmployeeCycleStart>(errors);
                }

                var userId = currentUser.UserId;
                var now = UtcNowToTheSecond();
                var row = EmployeeCycleStart.Create(employeeId, details.LeaveTypeId.Value, details.StartDate.Value, details.TrimmedReason!,
                    CycleStartSource.Manual, null, userId, now);
                await cycleStarts.InsertAsync(row, cancellationToken);
                await cycleStarts.AddHistoryAsync(EmployeeCycleStartHistory.Capture(row, CycleStartChangeType.Created, null, userId, now), cancellationToken);
                return OperationResult.Succeeded(row);
            }, cancellationToken);
    }

    /// <summary>Corrects the date or reason of an Active row. The Leave Type is fixed; the change reason is mandatory.</summary>
    public Task<OperationResult<EmployeeCycleStart>> CorrectAsync(
        int employeeId,
        int id,
        long version,
        CycleStartDetails details,
        string? changeReason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var reason = Trimmed(changeReason);
        var shapeErrors = details.Validate().ToList();
        if (reason is null)
        {
            shapeErrors.Add(new("ChangeReason", "A reason for the change is required."));
        }

        if (shapeErrors.Count > 0)
        {
            return Task.FromResult(OperationResult.Invalid<EmployeeCycleStart>(shapeErrors));
        }

        return LockedAsync(employeeId, async state =>
        {
            if (Target(state, id, version, out var current) is { } problem)
            {
                return problem;
            }

            if (details.LeaveTypeId != current!.LeaveTypeId)
            {
                return OperationResult.Invalid<EmployeeCycleStart>(nameof(CycleStartDetails.LeaveTypeId),
                    "The Leave Type cannot be changed. Cancel this cycle start date and add a new one.");
            }

            if (current.StartDate == details.StartDate && current.Reason == details.TrimmedReason)
            {
                return OperationResult.Succeeded(current);
            }

            var errors = Validate(state, current.LeaveTypeId, details.StartDate!.Value, current);
            if (errors.Count > 0)
            {
                return OperationResult.Invalid<EmployeeCycleStart>(errors);
            }

            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var corrected = current.Corrected(details.StartDate.Value, details.TrimmedReason!, userId, now);
            if (!await cycleStarts.TryUpdateAsync(corrected, current, cancellationToken))
            {
                return OperationResult.Conflict<EmployeeCycleStart>(ChangedMessage);
            }

            await cycleStarts.AddHistoryAsync(EmployeeCycleStartHistory.Capture(corrected, CycleStartChangeType.Updated, reason, userId, now), cancellationToken);
            return OperationResult.Succeeded(corrected);
        }, cancellationToken);
    }

    /// <summary>Cancels an Active row: kept as Cancelled with history, never deleted. Locked rows cannot be cancelled.</summary>
    public Task<OperationResult<EmployeeCycleStart>> CancelAsync(int employeeId, int id, long version, string? changeReason, CancellationToken cancellationToken)
    {
        var reason = Trimmed(changeReason);
        if (reason is null)
        {
            return Task.FromResult(OperationResult.Invalid<EmployeeCycleStart>("ChangeReason", "A reason for the cancellation is required."));
        }

        return LockedAsync(employeeId, async state =>
        {
            if (Target(state, id, version, out var current) is { } problem)
            {
                return problem;
            }

            if (LockedReason(state, current!.LeaveTypeId, current.StartDate) is { } locked)
            {
                return OperationResult.Invalid<EmployeeCycleStart>(string.Empty, locked);
            }

            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var cancelled = current.Cancelled(userId, now);
            if (!await cycleStarts.TryUpdateAsync(cancelled, current, cancellationToken))
            {
                return OperationResult.Conflict<EmployeeCycleStart>(ChangedMessage);
            }

            await cycleStarts.AddHistoryAsync(EmployeeCycleStartHistory.Capture(cancelled, CycleStartChangeType.Cancelled, reason, userId, now), cancellationToken);
            return OperationResult.Succeeded(cancelled);
        }, cancellationToken);
    }

    private sealed record State(
        EmployeeRecord Employee,
        EmployeeLeaveData Data,
        IReadOnlyList<EntitlementPeriod> Entitlement,
        IReadOnlyDictionary<int, CycleStartOption> Options,
        IReadOnlyDictionary<int, LeaveTypeFacts> Types);

    /// <summary>Leave Type, cycle basis, employment, entitlement, duplicate and posting checks.</summary>
    private static List<FieldError> Validate(State state, int leaveTypeId, DateOnly startDate, EmployeeCycleStart? current)
    {
        var errors = new List<FieldError>();
        var employee = state.Employee;
        if (!state.Options.TryGetValue(leaveTypeId, out var option))
        {
            errors.Add(new(nameof(CycleStartDetails.LeaveTypeId), state.Types.TryGetValue(leaveTypeId, out var type)
                ? $"{type.Description} does not start its cycles on the employee's start date, or the employee is not entitled to it, so it has no cycle start dates."
                : "Select a valid Leave Type."));
            return errors;
        }

        if (employee.JoiningDate is not DateOnly joined)
        {
            errors.Add(new(string.Empty, "The employee has no joining date in Payroll."));
            return errors;
        }

        if (startDate < joined)
        {
            errors.Add(new(nameof(CycleStartDetails.StartDate), $"The date cannot be before the joining date ({Date(joined)})."));
        }
        else if (employee.EndDate is DateOnly ended && startDate > ended)
        {
            errors.Add(new(nameof(CycleStartDetails.StartDate), $"The date cannot be after employment ends ({Date(ended)})."));
        }
        else if (!state.Entitlement.Any(p => p.LeaveTypeId == leaveTypeId && p.StartDate <= startDate && startDate <= p.EndDate))
        {
            errors.Add(new(nameof(CycleStartDetails.StartDate), $"The employee is not entitled to {option.Description} on {Date(startDate)}."));
        }

        if ((state.Data.CycleStarts ?? []).Any(r => r.Status == AssignmentStatus.Active && r.Id != current?.Id
                && r.LeaveTypeId == leaveTypeId && r.StartDate == startDate))
        {
            errors.Add(new(nameof(CycleStartDetails.StartDate), $"{option.Description} already has a cycle start date on {Date(startDate)}."));
        }

        var affected = current is not null && current.StartDate < startDate ? current.StartDate : startDate;
        if (LockedReason(state, leaveTypeId, affected) is { } locked)
        {
            errors.Add(new(nameof(CycleStartDetails.StartDate), locked));
        }

        return errors;
    }

    /// <summary>Why cycles from <paramref name="from"/> can no longer change: accruals or cycle ends are posted on or after it.</summary>
    private static string? LockedReason(State state, int leaveTypeId, DateOnly from) =>
        state.Options.TryGetValue(leaveTypeId, out var option) && option.PostedUntil is DateOnly posted && posted >= from
            ? $"Accruals or cycle ends of {option.Description} are posted up to {Date(posted)} under the current cycles, " +
              "so cycles from that date cannot change. A cycle start date must be after it."
            : null;

    private async Task<State> StateAsync(EmployeeLeaveData data, CancellationToken cancellationToken)
    {
        var employee = data.Employees[0];
        var entitlement = LeaveEntitlement.Periods(data.Assignments, data.Extras, data.Schemes.ToDictionary(s => s.Id));
        var posted = await cycleStarts.LastCyclePostingsAsync(employee.Id, cancellationToken);
        var options = new Dictionary<int, CycleStartOption>();
        foreach (var typeId in entitlement.Select(p => p.LeaveTypeId).Concat((data.CycleStarts ?? []).Select(r => r.LeaveTypeId)).Distinct())
        {
            if (await leaveTypes.GetAsync(typeId, cancellationToken) is { CycleStartBasis: CycleStartBasis.EmployeeStartDate } type)
            {
                options[typeId] = new CycleStartOption(type.Id, type.Description, type.CycleLengthMonths,
                    posted.TryGetValue(typeId, out var until) ? until : null);
            }
        }

        return new State(employee, data, entitlement, options, data.LeaveTypes.ToDictionary(t => t.Id));
    }

    private async Task<OperationResult<EmployeeCycleStart>> LockedAsync(
        int employeeId,
        Func<State, Task<OperationResult<EmployeeCycleStart>>> work,
        CancellationToken cancellationToken)
    {
        try
        {
            return await assignments.ExecuteLockedAsync(async () =>
            {
                var data = await reader.LoadForEmployeeAsync(employeeId, cancellationToken);
                return data.Employees.Count == 0
                    ? OperationResult.NotFound<EmployeeCycleStart>("The employee no longer exists.")
                    : await work(await StateAsync(data, cancellationToken));
            }, cancellationToken);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<EmployeeCycleStart>(LockMessage);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<EmployeeCycleStart>(ChangedMessage);
        }
        catch (UniqueConstraintViolationException)
        {
            // UX_Leave_EmployeeCycleStart_Active: another save added the same date at the same time.
            return OperationResult.Conflict<EmployeeCycleStart>(ChangedMessage);
        }
    }

    private static OperationResult<EmployeeCycleStart>? Target(State state, int id, long version, out EmployeeCycleStart? current)
    {
        current = (state.Data.CycleStarts ?? []).FirstOrDefault(r => r.Id == id);
        if (current is null)
        {
            return OperationResult.NotFound<EmployeeCycleStart>("The cycle start date no longer exists for this employee.");
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<EmployeeCycleStart>(ChangedMessage);
        }

        return current.Status == AssignmentStatus.Active
            ? null
            : OperationResult.Invalid<EmployeeCycleStart>(string.Empty, "This cycle start date is cancelled.");
    }

    private static string Name(State state, int leaveTypeId) =>
        state.Options.TryGetValue(leaveTypeId, out var option) ? option.Description
        : state.Types.TryGetValue(leaveTypeId, out var type) ? type.Description
        : $"Leave Type {leaveTypeId.ToString(CultureInfo.InvariantCulture)}";

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
