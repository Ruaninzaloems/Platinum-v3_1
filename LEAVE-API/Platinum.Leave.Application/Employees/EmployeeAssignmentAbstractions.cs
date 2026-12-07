using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>dbo.Leave_EmployeeAssignment and its history.</summary>
public interface IEmployeeAssignmentRepository
{
    /// <summary>All of the employee's assignment rows (every status), read-only.</summary>
    Task<IReadOnlyList<EmployeeLeaveAssignment>> GetAssignmentsAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>The employee's assignment history, oldest first (ChangedDate, then Id).</summary>
    Task<IReadOnlyList<EmployeeLeaveAssignmentHistory>> GetHistoryAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction holding the shared entitlement lock (<see cref="IEntitlementLock"/>),
    /// so overlap and validity checks cannot interleave with another V2 entitlement write. Commits only on success.
    /// </summary>
    Task<Configuration.OperationResult<T>> ExecuteLockedAsync<T>(Func<Task<Configuration.OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    Task InsertAsync(EmployeeLeaveAssignment assignment, CancellationToken cancellationToken);

    /// <summary>
    /// One UPDATE that only matches while the row still has <paramref name="expected"/>'s ModifiedDate (or a NULL
    /// ModifiedDate and the same CreatedDate). False when it no longer matches.
    /// </summary>
    Task<bool> TryUpdateAsync(EmployeeLeaveAssignment updated, EmployeeLeaveAssignment expected, CancellationToken cancellationToken);

    Task AddHistoryAsync(EmployeeLeaveAssignmentHistory history, CancellationToken cancellationToken);
}

/// <summary>
/// The application lock shared by every V2 write that can change entitlement: employee assignments and scheme
/// validity/link changes (later also additional Leave Types). Must be taken inside the caller's transaction; throws
/// <see cref="Abstractions.ConfigurationLockUnavailableException"/> when not granted.
/// </summary>
public interface IEntitlementLock
{
    Task AcquireAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Whether the employee's assignments may still be changed directly (the pre-engine path). Once V2 balances or
/// transactions exist, changes must go through the scheme transition workflow instead. Fails closed: when it cannot
/// tell, it refuses.
/// </summary>
public interface IEmployeeLeaveUsage
{
    Task<DirectChangeCheck> CheckAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>The first refusal among <paramref name="employeeIds"/>, or Allow. Implementations may answer in one query.</summary>
    async Task<DirectChangeCheck> CheckAllAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        foreach (var employeeId in employeeIds)
        {
            var check = await CheckAsync(employeeId, cancellationToken);
            if (!check.Allowed)
            {
                return check;
            }
        }

        return DirectChangeCheck.Allow;
    }
}

/// <summary>Employees whose V2 entitlement a configuration change can affect (current rows only, read inside the lock).</summary>
public interface IEntitlementUsers
{
    /// <summary>Employees with an Active assignment to the scheme.</summary>
    Task<IReadOnlyList<int>> SchemeEmployeesAsync(int schemeId, CancellationToken cancellationToken);

    /// <summary>
    /// Employees who get the Leave Type: an Active scheme assignment whose scheme links the type during the assignment,
    /// or an Active or Superseded additional Leave Type of that type.
    /// </summary>
    Task<IReadOnlyList<int>> LeaveTypeEmployeesAsync(int leaveTypeId, CancellationToken cancellationToken);
}

/// <summary>
/// The pre-engine safeguard for configuration maintenance: a scheme or Leave Type change that can alter employees'
/// entitlement is refused when the (fail-closed) <see cref="IEmployeeLeaveUsage"/> check refuses direct changes for
/// any affected employee. Changes that affect no employee are not gated. Call inside the entitlement lock.
/// </summary>
public sealed class EntitlementChangeGate(IEntitlementUsers users, IEmployeeLeaveUsage usage)
{
    public async Task<string?> SchemeRefusalAsync(int schemeId, CancellationToken cancellationToken) =>
        await RefusalAsync("Leave Scheme", await users.SchemeEmployeesAsync(schemeId, cancellationToken), cancellationToken);

    public async Task<string?> LeaveTypeRefusalAsync(int leaveTypeId, CancellationToken cancellationToken) =>
        await RefusalAsync("Leave Type", await users.LeaveTypeEmployeesAsync(leaveTypeId, cancellationToken), cancellationToken);

    private async Task<string?> RefusalAsync(string what, IReadOnlyList<int> employees, CancellationToken cancellationToken)
    {
        if (employees.Count == 0)
        {
            return null;
        }

        var check = await usage.CheckAllAsync(employees, cancellationToken);
        return check.Allowed
            ? null
            : $"This {what} applies to {employees.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} employee(s), so this change is not saved: " +
              (check.Message ?? "direct changes are not allowed.");
    }
}

/// <summary>A configuration change refused by the pre-engine safeguard (see <see cref="EntitlementChangeGate"/>).</summary>
public sealed class EntitlementChangeRefusedException : Exception
{
    public EntitlementChangeRefusedException()
    {
    }

    public EntitlementChangeRefusedException(string message)
        : base(message)
    {
    }

    public EntitlementChangeRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <param name="Allowed">True only when it is known that no V2 balances or transactions exist for the employee.</param>
/// <param name="Message">Why direct changes are refused, when they are.</param>
public sealed record DirectChangeCheck(bool Allowed, string? Message)
{
    public static DirectChangeCheck Allow { get; } = new(true, null);
}
