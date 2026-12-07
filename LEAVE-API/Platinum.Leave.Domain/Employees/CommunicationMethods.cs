namespace Platinum.Leave.Domain.Employees;

/// <summary>
/// dbo.Payroll_Employee.MethodofCommunication: the employee's communication methods on the employee master, the same
/// flags EMS uses for payslips (Shared.Enums.Payroll.CommunicationMethod). Leave notifications to employees follow
/// them (V3 spec: "the same notification setup for payslips on the employee master").
/// </summary>
[Flags]
public enum CommunicationMethods
{
    None = 0,
    Sms = 1,
    Print = 2,
    Email = 4,
}

public static class CommunicationMethodLabels
{
    /// <summary>The set flags as labels in EMS order (SMS, Print, Email); unknown bits are ignored.</summary>
    public static IReadOnlyList<string> Of(CommunicationMethods methods)
    {
        var labels = new List<string>(3);
        if (methods.HasFlag(CommunicationMethods.Sms))
        {
            labels.Add("SMS");
        }

        if (methods.HasFlag(CommunicationMethods.Print))
        {
            labels.Add("Print");
        }

        if (methods.HasFlag(CommunicationMethods.Email))
        {
            labels.Add("Email");
        }

        return labels;
    }
}
