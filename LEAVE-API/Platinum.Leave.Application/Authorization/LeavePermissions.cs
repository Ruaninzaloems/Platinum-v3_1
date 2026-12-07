namespace Platinum.Leave.Application.Authorization;

/// <summary>
/// Platinum Leave page permissions: dbo.Sys_Permission rows 3300-3316 (docs/database scripts 08, 10, 12, 16, 19, 23, 25 and 27), granted
/// to roles on the EMS role screen or on Leave Permissions (3312). The range 3300-3399 is reserved for the module.
/// </summary>
public static class LeavePermissions
{
    public const int FirstId = 3300;
    public const int LastId = 3399;

    public const int LeaveSetup = 3300;
    public const int LeaveTypes = 3301;
    public const int LeaveSchemes = 3302;
    public const int LeaveReasons = 3303;
    public const int PublicHolidays = 3304;
    public const int CaptureLeave = 3305;
    public const int SelfService = 3306;
    public const int EmployeeSchemes = 3307;
    public const int LeaveCalendar = 3308;
    public const int LeaveAdjustments = 3309;

    /// <summary>Control on the Leave Adjustments page: capture and submit Opening Balances (they follow the approval workflow).</summary>
    public const int OpeningBalances = 3310;

    /// <summary>
    /// Position Approval Setup (script 12): Leave Recommender / Leave Approver on positions, and the reporting lines and
    /// acting appointments shared with Overtime. The Leave Master Approver is on Leave Setup (3300).
    /// </summary>
    public const int PositionApprovals = 3311;

    /// <summary>
    /// Leave Permissions (script 16): grant the permissions above to EMS roles from Platinum Leave. Effective only while
    /// Leave Setup's AllowPermissionMaintenance is on; otherwise no user holds it, superusers included.
    /// </summary>
    public const int PermissionMaintenance = 3312;

    /// <summary>Accrual Runs (script 19): check EMS for final payroll runs, preview and process leave accruals.</summary>
    public const int AccrualRuns = 3313;

    /// <summary>Leave Register report (script 23): every employee's balances and approved movements for a date range.</summary>
    public const int LeaveRegister = 3314;

    /// <summary>Scheme Changes (script 25): move employees to another Leave Scheme or to Not Entitled, with what happens to lost balances.</summary>
    public const int SchemeChanges = 3315;

    /// <summary>
    /// Leave Reports (script 27): Captured Leave Transactions, Leave Transaction Status, Leave Taken, Leave Taken on a
    /// Monday and Leave Balance. Read-only. The Leave Register keeps 3314.
    /// </summary>
    public const int LeaveReports = 3316;
}

/// <summary>
/// The Platinum Leave permissions a user holds, resolved as EMS does (User_Permissions_sp):
/// <list type="bullet">
/// <item>User_UserDetail.SuperUser = 1: every enabled Platinum Leave permission.</item>
/// <item>Otherwise the union over the user's roles: User_UserRoles → Sys_RolePermission → Sys_Permission.</item>
/// </list>
/// Agreed refinements (2026-10-20): a delegated role counts only from DelegationStart to DelegationExpiry (whole days;
/// EMS instead deletes expired rows at login); a disabled Sys_Permission counts as not granted; roles named *_VIEW get
/// no special read-only treatment (none is in real use).
/// </summary>
public interface IUserPermissionReader
{
    Task<IReadOnlySet<int>> GetLeavePermissionsAsync(int userId, CancellationToken cancellationToken);

    /// <summary>User_UserDetail.SuperUser: shown on the session so the user (and support) can see why every page is open.</summary>
    Task<bool> IsSuperUserAsync(int userId, CancellationToken cancellationToken) => Task.FromResult(false);
}
