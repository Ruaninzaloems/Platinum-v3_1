namespace Platinum.Leave.Infrastructure.Persistence.Users;

/// <summary>
/// Read-only view of the Platinum user table (dbo.User_UserDetail), owned by Platinum/EMS.
/// Only the columns Leave needs are mapped; this module never writes to it.
/// </summary>
internal sealed class UserDetail
{
    public int UserId { get; private set; }

    public string UserName { get; private set; } = string.Empty;

    /// <summary>EMS password hash (see EmsPasswordVerifier). Only ever projected for login.</summary>
    public string Password { get; private set; } = string.Empty;

    public string FirstName { get; private set; } = string.Empty;

    public string LastName { get; private set; } = string.Empty;

    /// <summary>EmpID: the Payroll_Employee.Employee_ID this user is (Self-Service); null or 0 when not an employee.</summary>
    public int? EmployeeId { get; private set; }

    /// <summary>eMail: the login's email address (notifications to approvers and capturers).</summary>
    public string? Email { get; private set; }

    /// <summary>Enabled; null is treated as enabled (only notification addresses use it).</summary>
    public bool? Enabled { get; private set; }

    /// <summary>EMS "super super user": holds every permission.</summary>
    public bool SuperUser { get; private set; }
}
