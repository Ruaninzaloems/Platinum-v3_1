using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Infrastructure.Persistence.Lookups;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

/// <summary>Reads employees and their V2 leave configuration in one pass (all read-only, no tracking).</summary>
internal sealed class EmployeeLeaveDataReader(PlatinumLeaveDbContext dbContext) : IEmployeeLeaveDataReader
{
    public Task<EmployeeLeaveData> LoadAsync(CancellationToken cancellationToken) => LoadCoreAsync(null, cancellationToken);

    public Task<EmployeeLeaveData> LoadForEmployeeAsync(int employeeId, CancellationToken cancellationToken) => LoadCoreAsync(employeeId, cancellationToken);

    public async Task<IReadOnlyList<SchemeFacts>> LoadSchemesAsync(CancellationToken cancellationToken)
    {
        var schemes = await dbContext.Set<LeaveScheme>().AsNoTracking().Include(s => s.Links).ToListAsync(cancellationToken);
        return [.. schemes.Select(s => new SchemeFacts(
            s.Id,
            s.Description,
            s.ConditionOfServiceId,
            s.StartDate,
            s.EndDate,
            [.. s.Links.Select(l => new SchemeLinkFacts(l.Id, l.LeaveTypeId, l.StartDate, l.EndDate))]))];
    }

    public async Task<IReadOnlyList<LeaveTypeFacts>> LoadLeaveTypesAsync(CancellationToken cancellationToken)
    {
        var leaveTypes = await dbContext.Set<LeaveType>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. leaveTypes.Select(t => new LeaveTypeFacts(t.Id, t.Description, t.ApplicableGenderId, t.StartDate, t.EndDate, t.LeaveClassificationId))];
    }

    private async Task<EmployeeLeaveData> LoadCoreAsync(int? employeeId, CancellationToken cancellationToken)
    {
        var employeeRows = dbContext.Set<EmployeeRow>().AsNoTracking();
        if (employeeId is int only)
        {
            employeeRows = employeeRows.Where(e => e.Id == only);
        }

        var employees = await employeeRows.OrderBy(e => e.Surname).ThenBy(e => e.FirstName).ToListAsync(cancellationToken);
        var types = await dbContext.Set<EmployeeTypeRow>().AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Description, cancellationToken);
        var subtypes = await dbContext.Set<EmployeeSubtypeRow>().AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Description, cancellationToken);
        var conditions = await dbContext.Set<ConditionOfServiceRow>().AsNoTracking()
            .ToDictionaryAsync(r => r.Id, r => $"{r.Code.Trim()} – {r.Description.Trim()}", cancellationToken);
        var genders = await dbContext.Set<GenderRow>().AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Description, cancellationToken);
        var shifts = await dbContext.Set<ShiftRow>().AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
        var rotations = await dbContext.Set<ShiftRotationRow>().AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, cancellationToken);
        var weeks = await dbContext.Set<ShiftRotationWeekRow>().AsNoTracking().ToDictionaryAsync(r => r.Id, cancellationToken);

        var records = employees.Select(e => new EmployeeRecord(
                e.Id,
                string.IsNullOrWhiteSpace(e.EmpCode) ? null : e.EmpCode.Trim(),
                FullName(e),
                e.JoiningDate is DateTime joined ? DateOnly.FromDateTime(joined) : null,
                e.EndDate is DateTime ended ? DateOnly.FromDateTime(ended) : null,
                e.GenderId,
                genders.GetValueOrDefault(e.GenderId),
                e.EmployeeTypeId,
                e.EmployeeTypeId is int type ? types.GetValueOrDefault(type)?.Trim() : null,
                e.EmployeeSubtypeId,
                e.EmployeeSubtypeId is int subtype ? subtypes.GetValueOrDefault(subtype)?.Trim() : null,
                e.ConditionOfServiceId,
                e.ConditionOfServiceId is int cos ? conditions.GetValueOrDefault(cos) : null,
                e.RotationId is int patternWeek && weeks.TryGetValue(patternWeek, out var pattern) ? WeekPattern(pattern, shifts) : null,
                e.ShiftRotationId,
                e.ShiftRotationId is int rotation ? rotations.GetValueOrDefault(rotation)?.Trim() : null,
                e.RotationId,
                e.RotationId is int week && weeks.TryGetValue(week, out var w)
                    ? (string.IsNullOrWhiteSpace(w.Description) ? $"Week {w.WeekNo}" : w.Description.Trim())
                    : null,
                (CommunicationMethods)(e.MethodOfCommunication ?? 0),
                string.IsNullOrWhiteSpace(e.EmailAddress) ? null : e.EmailAddress.Trim(),
                string.IsNullOrWhiteSpace(e.CellNumber) ? null : e.CellNumber.Trim()))
            .ToList();

        var assignmentRows = dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking();
        var extraRows = dbContext.Set<EmployeeExtraLeaveType>().AsNoTracking();
        var cycleStartRows = dbContext.Set<EmployeeCycleStart>().AsNoTracking();
        if (employeeId is int one)
        {
            assignmentRows = assignmentRows.Where(a => a.EmployeeId == one);
            extraRows = extraRows.Where(x => x.EmployeeId == one);
            cycleStartRows = cycleStartRows.Where(c => c.EmployeeId == one);
        }

        var assignments = await assignmentRows.ToListAsync(cancellationToken);
        var extras = await extraRows.ToListAsync(cancellationToken);
        var cycleStarts = await cycleStartRows.ToListAsync(cancellationToken);
        return new EmployeeLeaveData(
            records, assignments, extras, await LoadSchemesAsync(cancellationToken), await LoadLeaveTypesAsync(cancellationToken), cycleStarts);
    }

    private static readonly string[] DayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    /// <summary>The rotation week's daily shifts, consecutive days with the same shift grouped: "Mon–Fri: Normal Working Hours; Sat–Sun: Day Off".</summary>
    internal static string WeekPattern(ShiftRotationWeekRow week, IReadOnlyDictionary<int, string> shifts)
    {
        var days = week.Week;
        var parts = new List<string>();
        var start = 0;
        for (var i = 1; i <= days.Length; i++)
        {
            if (i < days.Length && days[i] == days[start])
            {
                continue;
            }

            var range = i - 1 == start ? DayNames[start] : $"{DayNames[start]}–{DayNames[i - 1]}";
            parts.Add($"{range}: {shifts.GetValueOrDefault(days[start])?.Trim() ?? $"Shift {days[start]}"}");
            start = i;
        }

        return string.Join("; ", parts);
    }

    private static string FullName(EmployeeRow e) =>
        string.Join(' ', new[] { e.FirstName, e.SecondName, e.Surname }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
}

/// <summary>AAAA_ConfigSettings KeyName 'LeaveProcessingVersion'; missing means legacy.</summary>
internal sealed class LeaveProcessingModeReader(PlatinumLeaveDbContext dbContext) : ILeaveProcessingModeReader
{
    public async Task<LeaveProcessingMode> GetAsync(CancellationToken cancellationToken)
    {
        var values = await dbContext.Set<ConfigSettingRow>()
            .AsNoTracking()
            .Where(row => row.KeyName == LeaveProcessingMode.KeyName)
            .Select(row => row.KeyValue)
            .ToListAsync(cancellationToken);
        return LeaveProcessingMode.From(values);
    }
}

/// <summary>AAAA_ConfigSettings KeyName 'FinYearStartMonth' (1-12); missing or invalid means July.</summary>
internal sealed class FinancialYearSettingsReader(PlatinumLeaveDbContext dbContext) : IFinancialYearSettingsReader
{
    public const string KeyName = "FinYearStartMonth";

    public async Task<int> GetStartMonthAsync(CancellationToken cancellationToken)
    {
        var value = await dbContext.Set<ConfigSettingRow>()
            .AsNoTracking()
            .Where(row => row.KeyName == KeyName)
            .Select(row => row.KeyValue)
            .FirstOrDefaultAsync(cancellationToken);
        return int.TryParse(value?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var month) && month is >= 1 and <= 12
            ? month
            : Domain.Configuration.FinancialYearLock.DefaultStartMonth;
    }
}
