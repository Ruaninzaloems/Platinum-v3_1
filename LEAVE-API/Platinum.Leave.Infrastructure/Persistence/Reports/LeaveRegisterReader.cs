using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Application.Reports;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Infrastructure.Persistence.Accruals;
using Platinum.Leave.Infrastructure.Persistence.Employees;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

namespace Platinum.Leave.Infrastructure.Persistence.Reports;

/// <summary>Leave Register data (read-only): EMS employees and organisation, V2 assignments and the posted ledger.</summary>
internal sealed class LeaveRegisterReader(PlatinumLeaveDbContext dbContext, ICalendarDirectory directory) : ILeaveRegisterReader
{
    public async Task<LeaveRegisterFilters> GetFiltersAsync(CancellationToken cancellationToken)
    {
        var organisation = await directory.GetFiltersAsync(cancellationToken);
        var cycles = await dbContext.Set<PayrollCycleRow>().AsNoTracking()
            .OrderBy(row => row.Description)
            .Select(row => new RegisterOption(row.Id, row.Description))
            .ToListAsync(cancellationToken);
        var schemes = await dbContext.Set<LeaveScheme>().AsNoTracking()
            .OrderBy(scheme => scheme.Description)
            .Select(scheme => new RegisterOption(scheme.Id, scheme.Description))
            .ToListAsync(cancellationToken);
        var types = await dbContext.Set<LeaveType>().AsNoTracking()
            .OrderBy(type => type.Description)
            .Select(type => new RegisterOption(type.Id, type.Description))
            .ToListAsync(cancellationToken);
        var name = await dbContext.Set<ConfigSettingRow>().AsNoTracking()
            .Where(row => row.KeyName == "MuniName")
            .Select(row => row.KeyValue)
            .FirstOrDefaultAsync(cancellationToken);

        return new LeaveRegisterFilters(
            organisation.Departments,
            organisation.Divisions,
            [.. cycles.Select(c => c with { Name = c.Name.Trim() })],
            schemes,
            types,
            string.IsNullOrWhiteSpace(name) ? null : name.Trim());
    }

    public async Task<IReadOnlyList<RegisterEmployeeFacts>> GetEmployeesAsync(LeaveRegisterQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var start = query.From.ToDateTime(TimeOnly.MinValue);
        var end = query.To.ToDateTime(TimeOnly.MinValue);
        var assignments = dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
            .Where(a => a.Status == AssignmentStatus.Active && a.StartDate <= query.To && a.EndDate >= query.From);

        var employees =
            from employee in dbContext.Set<EmployeeRow>().AsNoTracking()
            join position in dbContext.Set<PositionRow>() on employee.PositionId equals position.Id into positions
            from position in positions.DefaultIfEmpty()
            join department in dbContext.Set<DepartmentRow>() on position.DepartmentId equals department.Id into departments
            from department in departments.DefaultIfEmpty()
            join division in dbContext.Set<DivisionRow>() on position.DivisionId equals division.Id into divisions
            from division in divisions.DefaultIfEmpty()
            join cycle in dbContext.Set<PayrollCycleRow>() on employee.CycleId equals cycle.Id into cycles
            from cycle in cycles.DefaultIfEmpty()
            where (employee.JoiningDate == null || employee.JoiningDate <= end) && (employee.EndDate == null || employee.EndDate >= start)
            select new
            {
                employee.Id,
                employee.EmpCode,
                employee.FirstName,
                employee.Surname,
                employee.JoiningDate,
                employee.EndDate,
                employee.CycleId,
                DepartmentId = (int?)position.DepartmentId,
                Department = department.Name,
                DivisionId = position.DivisionId,
                Division = division.Name,
                Cycle = cycle.Description,
            };

        if (query.DepartmentId is int departmentId)
        {
            employees = employees.Where(row => row.DepartmentId == departmentId);
        }

        if (query.DivisionId is int divisionId)
        {
            employees = employees.Where(row => row.DivisionId == divisionId);
        }

        if (query.CycleId is int cycleId)
        {
            employees = employees.Where(row => row.CycleId == cycleId);
        }

        if (query.LeaveSchemeId is int schemeId)
        {
            employees = employees.Where(row => assignments.Any(a => a.EmployeeId == row.Id && a.LeaveSchemeId == schemeId));
        }

        var rows = await employees.ToListAsync(cancellationToken);
        var text = query.Search?.Trim();
        var matching = rows
            .Where(row => string.IsNullOrEmpty(text)
                || $"{row.FirstName.Trim()} {row.Surname.Trim()}".Contains(text, StringComparison.OrdinalIgnoreCase)
                || $"{row.Surname.Trim()}, {row.FirstName.Trim()}".Contains(text, StringComparison.OrdinalIgnoreCase)
                || (row.EmpCode?.Trim().Equals(text, StringComparison.OrdinalIgnoreCase) ?? false)
                || (row.EmpCode?.Trim().TrimStart('0').Equals(text.TrimStart('0'), StringComparison.OrdinalIgnoreCase) ?? false)
                || row.Id.ToString(CultureInfo.InvariantCulture) == text)
            .ToList();

        var ids = matching.Select(row => row.Id).ToList();
        var held = await assignments
            .Where(a => ids.Contains(a.EmployeeId))
            .Select(a => new { a.EmployeeId, a.AssignmentType, a.LeaveSchemeId, a.StartDate, a.EndDate })
            .ToListAsync(cancellationToken);
        var schemeNames = await dbContext.Set<LeaveScheme>().AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Description, cancellationToken);
        var byEmployee = held.ToLookup(a => a.EmployeeId);

        return [.. matching
            .Select(row =>
            {
                // The scheme on the last day of the range the employee was employed, else the latest one in the range.
                var lastDay = row.EndDate is DateTime ended && DateOnly.FromDateTime(ended) < query.To ? DateOnly.FromDateTime(ended) : query.To;
                var assignment = byEmployee[row.Id].Where(a => a.StartDate <= lastDay && lastDay <= a.EndDate).FirstOrDefault()
                    ?? byEmployee[row.Id].OrderByDescending(a => a.EndDate).FirstOrDefault();
                var scheme = assignment switch
                {
                    null => null,
                    { AssignmentType: AssignmentType.NotEntitled } => "Not entitled",
                    { LeaveSchemeId: int id } => schemeNames.GetValueOrDefault(id),
                    _ => null,
                };
                return new RegisterEmployeeFacts(
                    row.Id,
                    string.IsNullOrWhiteSpace(row.EmpCode) ? null : row.EmpCode.Trim(),
                    $"{row.FirstName.Trim()} {row.Surname.Trim()}",
                    row.JoiningDate is DateTime joined ? DateOnly.FromDateTime(joined) : null,
                    row.EndDate is DateTime left && left.Year < 9999 ? DateOnly.FromDateTime(left) : null,
                    row.Department?.Trim(),
                    row.Division?.Trim(),
                    row.Cycle?.Trim(),
                    scheme);
            })
            .OrderBy(e => e.EmpCode is null)
            .ThenBy(e => e.EmpCode?.Length ?? 0)
            .ThenBy(e => e.EmpCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => SortName(e.Name), StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<RegisterLedger> GetLedgerAsync(
        IReadOnlyCollection<int> employeeIds,
        DateOnly firstDate,
        DateOnly lastDate,
        int? leaveTypeId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        var ids = employeeIds.ToList();
        var types = await dbContext.Set<LeaveType>().AsNoTracking()
            .Select(type => new RegisterLeaveTypeFacts(type.Id, type.Description, type.BalanceUnit))
            .ToListAsync(cancellationToken);
        var rules = await dbContext.Set<LeaveTypeRule>().AsNoTracking()
            .Select(rule => new RegisterRuleFacts(rule.Id, rule.LeaveTypeId, rule.DeductionPriority, rule.Description))
            .ToListAsync(cancellationToken);
        if (ids.Count == 0)
        {
            return new RegisterLedger(types, rules, [], [], new Dictionary<int, RegisterDocumentFacts>(), new Dictionary<int, RegisterDocumentFacts>());
        }

        var ledger = dbContext.Set<LedgerEntryRow>().AsNoTracking().Where(entry => ids.Contains(entry.EmployeeId));
        if (leaveTypeId is int typeId)
        {
            ledger = ledger.Where(entry => entry.LeaveTypeId == typeId);
        }

        var broughtForward = await ledger
            .Where(entry => entry.EffectiveDate < firstDate)
            .GroupBy(entry => new { entry.EmployeeId, entry.LeaveTypeRuleId })
            .Select(group => new RegisterBroughtForward(group.Key.EmployeeId, group.Key.LeaveTypeRuleId, group.Sum(entry => entry.Units)))
            .ToListAsync(cancellationToken);
        var rows = await ledger
            .Where(entry => entry.EffectiveDate >= firstDate && entry.EffectiveDate <= lastDate)
            .Select(entry => new
            {
                entry.Id,
                entry.EmployeeId,
                entry.LeaveTypeId,
                entry.LeaveTypeRuleId,
                entry.EntryType,
                entry.EffectiveDate,
                entry.Units,
                entry.SourceKind,
                entry.SourceId,
                IsReversal = entry.ReversesEntryId != null,
                entry.PostedAt,
            })
            .ToListAsync(cancellationToken);
        var entries = rows.Select(row => new RegisterEntry(
            row.Id,
            row.EmployeeId,
            row.LeaveTypeId,
            row.LeaveTypeRuleId,
            (LedgerEntryType)row.EntryType,
            row.EffectiveDate,
            row.Units,
            (LedgerSourceKind)row.SourceKind,
            row.SourceId,
            row.IsReversal,
            row.PostedAt)).ToList();

        var requestIds = entries.Where(e => e.SourceKind == LedgerSourceKind.LeaveRequest && e.SourceId is not null).Select(e => e.SourceId!.Value).Distinct().ToList();
        var adjustmentIds = entries.Where(e => e.SourceKind == LedgerSourceKind.LeaveAdjustment && e.SourceId is not null).Select(e => e.SourceId!.Value).Distinct().ToList();
        var requests = requestIds.Count == 0
            ? []
            : await dbContext.Set<LeaveRequest>().AsNoTracking()
                .Where(request => requestIds.Contains(request.Id))
                .Select(request => new RegisterDocumentFacts(request.Id, request.ManualDocumentNumber, request.LeaveReasonDescription, request.CreatedDate))
                .ToListAsync(cancellationToken);
        var adjustments = adjustmentIds.Count == 0
            ? []
            : await dbContext.Set<LeaveAdjustment>().AsNoTracking()
                .Where(adjustment => adjustmentIds.Contains(adjustment.Id))
                .Select(adjustment => new RegisterDocumentFacts(adjustment.Id, adjustment.ManualDocumentNumber, adjustment.Reason, adjustment.CreatedDate))
                .ToListAsync(cancellationToken);

        return new RegisterLedger(
            types,
            rules,
            broughtForward,
            entries,
            requests.ToDictionary(r => r.Id),
            adjustments.ToDictionary(a => a.Id));
    }

    /// <summary>"First Surname" sorts by surname, as the legacy register does.</summary>
    private static string SortName(string name)
    {
        var space = name.LastIndexOf(' ');
        return space < 0 ? name : $"{name[(space + 1)..]} {name[..space]}";
    }
}
