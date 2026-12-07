namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>
/// An EMS salary head (dbo.Payroll_SalaryHead) whose final-run wage units count as days or hours worked for a Days
/// Worked or Hours Worked rule (dbo.Leave_TypeRuleSalaryHead, owned by the rule).
/// </summary>
public sealed class LeaveTypeRuleSalaryHead
{
    private LeaveTypeRuleSalaryHead()
    {
    }

    public int SalaryHeadId { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    internal static LeaveTypeRuleSalaryHead Create(int salaryHeadId, int userId, DateTime now) =>
        new() { SalaryHeadId = salaryHeadId, CreatedBy = userId, CreatedDate = now };
}
