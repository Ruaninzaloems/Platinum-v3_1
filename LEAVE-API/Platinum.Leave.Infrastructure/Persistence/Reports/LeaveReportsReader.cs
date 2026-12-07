using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Reports;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Infrastructure.Persistence.Employees;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;
using Platinum.Leave.Infrastructure.Persistence.Users;

namespace Platinum.Leave.Infrastructure.Persistence.Reports;

/// <summary>Leave reports data (read-only): EMS employees, V2 requests, adjustments, approval runs and the posted ledger.</summary>
internal sealed class LeaveReportsReader(PlatinumLeaveDbContext dbContext) : ILeaveReportsReader
{
    public async Task<IReadOnlyList<ReportEmployee>> GetEmployeesAsync(CancellationToken cancellationToken)
    {
        var rows = await (
            from employee in dbContext.Set<EmployeeRow>().AsNoTracking()
            join position in dbContext.Set<PositionRow>() on employee.PositionId equals position.Id into positions
            from position in positions.DefaultIfEmpty()
            join department in dbContext.Set<DepartmentRow>() on position.DepartmentId equals department.Id into departments
            from department in departments.DefaultIfEmpty()
            join division in dbContext.Set<DivisionRow>() on position.DivisionId equals division.Id into divisions
            from division in divisions.DefaultIfEmpty()
            select new
            {
                employee.Id,
                employee.EmpCode,
                employee.FirstName,
                employee.SecondName,
                employee.Surname,
                employee.CycleId,
                DepartmentId = (int?)position.DepartmentId,
                Department = department.Name,
                DivisionId = position.DivisionId,
                Division = division.Name,
            }).ToListAsync(cancellationToken);

        return [.. rows.Select(row =>
        {
            var first = row.FirstName.Trim();
            var second = row.SecondName?.Trim();
            var names = string.IsNullOrEmpty(second) ? first : $"{first} {second}";
            return new ReportEmployee(
                row.Id,
                string.IsNullOrWhiteSpace(row.EmpCode) ? null : row.EmpCode.Trim(),
                names,
                row.Surname.Trim(),
                Initials(names),
                row.DepartmentId,
                row.Department?.Trim(),
                row.DivisionId,
                row.Division?.Trim(),
                row.CycleId);
        })];
    }

    public async Task<IReadOnlyList<ReportAssignment>> GetAssignmentsAsync(CancellationToken cancellationToken)
    {
        var rows = await (
            from assignment in dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
            where assignment.Status == AssignmentStatus.Active
            join scheme in dbContext.Set<LeaveScheme>() on assignment.LeaveSchemeId equals scheme.Id into schemes
            from scheme in schemes.DefaultIfEmpty()
            select new { assignment.EmployeeId, assignment.StartDate, assignment.EndDate, assignment.AssignmentType, assignment.LeaveSchemeId, Scheme = scheme.Description })
            .ToListAsync(cancellationToken);

        return [.. rows.Select(row => row.AssignmentType == AssignmentType.NotEntitled
            ? new ReportAssignment(row.EmployeeId, row.StartDate, row.EndDate, null, null)
            : new ReportAssignment(row.EmployeeId, row.StartDate, row.EndDate, row.LeaveSchemeId, row.Scheme))];
    }

    public async Task<IReadOnlyList<RegisterLeaveTypeFacts>> GetLeaveTypesAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveType>().AsNoTracking()
            .Select(type => new RegisterLeaveTypeFacts(type.Id, type.Description, type.BalanceUnit))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ReportTransaction>> GetTransactionsAsync(ReportTransactionWindow window, int? leaveTypeId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(window);

        // Drafts are not transactions yet; a draft discarded before it was submitted never was one.
        var requestQuery = dbContext.Set<LeaveRequest>().AsNoTracking()
            .Where(r => r.Status != LeaveRequestStatus.Draft && !(r.Status == LeaveRequestStatus.Cancelled && r.SubmittedDate == null));
        var adjustmentQuery = dbContext.Set<LeaveAdjustment>().AsNoTracking()
            .Where(a => a.Status != LeaveRequestStatus.Draft && !(a.Status == LeaveRequestStatus.Cancelled && a.SubmittedDate == null));

        if (window.CapturedFromUtc is DateTime capturedFrom && window.CapturedToUtc is DateTime capturedTo)
        {
            requestQuery = requestQuery.Where(r => r.CreatedDate >= capturedFrom && r.CreatedDate < capturedTo);
            adjustmentQuery = adjustmentQuery.Where(a => a.CreatedDate >= capturedFrom && a.CreatedDate < capturedTo);
        }

        if (window.LeaveFrom is DateOnly leaveFrom && window.LeaveTo is DateOnly leaveTo)
        {
            requestQuery = requestQuery.Where(r => r.StartDate <= leaveTo && r.EndDate >= leaveFrom);
            adjustmentQuery = adjustmentQuery.Where(a => a.EffectiveDate >= leaveFrom && a.EffectiveDate <= leaveTo);
        }

        if (leaveTypeId is int typeId)
        {
            requestQuery = requestQuery.Where(r => r.LeaveTypeId == typeId);
            adjustmentQuery = adjustmentQuery.Where(a => a.LeaveTypeId == typeId);
        }

        var requests = await requestQuery
            .Select(r => new
            {
                r.Id,
                r.EmployeeId,
                r.LeaveTypeId,
                r.Source,
                r.UploadBatchId,
                r.ManualDocumentNumber,
                Reason = r.LeaveReasonDescription,
                r.StartDate,
                r.EndDate,
                r.TotalUnits,
                r.Status,
                r.CreatedDate,
                r.CreatedBy,
            })
            .ToListAsync(cancellationToken);
        var adjustments = await adjustmentQuery
            .Select(a => new
            {
                a.Id,
                a.EmployeeId,
                a.LeaveTypeId,
                a.AdjustmentType,
                a.Source,
                a.UploadBatchId,
                a.ManualDocumentNumber,
                a.Reason,
                a.EffectiveDate,
                a.Units,
                a.Status,
                a.CreatedDate,
                a.CreatedBy,
            })
            .ToListAsync(cancellationToken);

        var requestIds = requests.Select(r => r.Id).ToList();
        var adjustmentIds = adjustments.Select(a => a.Id).ToList();
        var batchIds = requests.Select(r => r.UploadBatchId).Concat(adjustments.Select(a => a.UploadBatchId))
            .OfType<int>().Distinct().ToList();

        var requestDocuments = requestIds.Count == 0
            ? []
            : (await dbContext.Set<LeaveDocument>().AsNoTracking()
                .Where(d => !d.IsDeleted && d.LeaveRequestId != null && requestIds.Contains(d.LeaveRequestId.Value))
                .Select(d => d.LeaveRequestId!.Value)
                .Distinct()
                .ToListAsync(cancellationToken)).ToHashSet();
        var adjustmentDocuments = adjustmentIds.Count == 0
            ? []
            : (await dbContext.Set<LeaveDocument>().AsNoTracking()
                .Where(d => !d.IsDeleted && d.LeaveAdjustmentId != null && adjustmentIds.Contains(d.LeaveAdjustmentId.Value))
                .Select(d => d.LeaveAdjustmentId!.Value)
                .Distinct()
                .ToListAsync(cancellationToken)).ToHashSet();

        var levels = await LevelsAsync(requestIds, adjustmentIds, batchIds, cancellationToken);
        var creators = await UserNamesAsync(requests.Select(r => r.CreatedBy).Concat(adjustments.Select(a => a.CreatedBy)), cancellationToken);

        IReadOnlyList<ReportApprovalLevel> Levels(Subject subject, int? batchId) =>
            levels.GetValueOrDefault(subject)
            ?? (batchId is int batch ? levels.GetValueOrDefault(new Subject(SubjectKind.Batch, batch)) : null)
            ?? [];

        var result = new List<ReportTransaction>(requests.Count + adjustments.Count);
        result.AddRange(requests.Select(r => new ReportTransaction(
            true,
            r.Id,
            r.EmployeeId,
            r.LeaveTypeId,
            "Leave",
            r.UploadBatchId is int requestBatch ? Batch(requestBatch) : r.Source switch
            {
                LeaveRequestSource.SelfService => "Request Leave (Self-Service)",
                LeaveRequestSource.BulkUpload => "Bulk upload",
                _ => "Capture Leave (HR)",
            },
            r.ManualDocumentNumber,
            r.Reason,
            r.StartDate,
            r.EndDate,
            r.TotalUnits,
            r.Status,
            requestDocuments.Contains(r.Id),
            r.CreatedDate,
            creators.GetValueOrDefault(r.CreatedBy),
            Levels(new Subject(SubjectKind.Request, r.Id), r.UploadBatchId))));
        result.AddRange(adjustments.Select(a => new ReportTransaction(
            false,
            a.Id,
            a.EmployeeId,
            a.LeaveTypeId,
            a.AdjustmentType switch
            {
                LeaveAdjustmentType.OpeningBalance => "Opening balance",
                LeaveAdjustmentType.Encashment => "Encashment",
                _ => "Adjustment",
            },
            a.UploadBatchId is int adjustmentBatch ? Batch(adjustmentBatch) : a.Source == LeaveAdjustmentSource.BulkUpload ? "Bulk upload" : "Leave Adjustments",
            a.ManualDocumentNumber,
            a.Reason,
            a.EffectiveDate,
            a.EffectiveDate,
            a.Units,
            a.Status,
            adjustmentDocuments.Contains(a.Id),
            a.CreatedDate,
            creators.GetValueOrDefault(a.CreatedBy),
            Levels(new Subject(SubjectKind.Adjustment, a.Id), a.UploadBatchId))));
        return result;
    }

    public async Task<IReadOnlyList<ReportTakenDay>> GetTakenAsync(DateOnly firstDate, DateOnly lastDate, int? leaveTypeId, CancellationToken cancellationToken)
    {
        const byte taken = (byte)LedgerEntryType.Taken;
        const byte request = (byte)LedgerSourceKind.LeaveRequest;
        var ledger = dbContext.Set<LedgerEntryRow>().AsNoTracking()
            .Where(e => e.EntryType == taken && e.SourceKind == request && e.SourceId != null && e.EffectiveDate >= firstDate && e.EffectiveDate <= lastDate);
        if (leaveTypeId is int typeId)
        {
            ledger = ledger.Where(e => e.LeaveTypeId == typeId);
        }

        // Taken entries are negative; reversals (cancellations, edits) are positive and net them out.
        var rows = await ledger
            .GroupBy(e => new { RequestId = e.SourceId!.Value, e.EmployeeId, e.LeaveTypeId, e.EffectiveDate })
            .Select(g => new { g.Key.RequestId, g.Key.EmployeeId, g.Key.LeaveTypeId, g.Key.EffectiveDate, Units = g.Sum(e => e.Units) })
            .ToListAsync(cancellationToken);

        return [.. rows.Where(r => r.Units != 0m).Select(r => new ReportTakenDay(r.RequestId, r.EmployeeId, r.LeaveTypeId, r.EffectiveDate, -r.Units))];
    }

    public async Task<IReadOnlyDictionary<int, ReportRequestFacts>> GetRequestsAsync(IReadOnlyCollection<int> requestIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requestIds);
        if (requestIds.Count == 0)
        {
            return new Dictionary<int, ReportRequestFacts>();
        }

        var ids = requestIds.ToList();
        return await dbContext.Set<LeaveRequest>().AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .Select(r => new ReportRequestFacts(r.Id, r.StartDate, r.EndDate, r.ManualDocumentNumber, r.LeaveReasonDescription))
            .ToDictionaryAsync(r => r.Id, cancellationToken);
    }

    public async Task<IReadOnlyList<ReportBalance>> GetBalancesAsync(DateOnly asAt, int? leaveTypeId, CancellationToken cancellationToken)
    {
        var ledger = dbContext.Set<LedgerEntryRow>().AsNoTracking().Where(e => e.EffectiveDate <= asAt);
        var requests = dbContext.Set<LeaveRequest>().AsNoTracking().Where(r => r.Status == LeaveRequestStatus.Submitted);
        var adjustments = dbContext.Set<LeaveAdjustment>().AsNoTracking().Where(a => a.Status == LeaveRequestStatus.Submitted && a.Units < 0);
        if (leaveTypeId is int typeId)
        {
            ledger = ledger.Where(e => e.LeaveTypeId == typeId);
            requests = requests.Where(r => r.LeaveTypeId == typeId);
            adjustments = adjustments.Where(a => a.LeaveTypeId == typeId);
        }

        var balances = await ledger
            .GroupBy(e => new { e.EmployeeId, e.LeaveTypeId })
            .Select(g => new { g.Key.EmployeeId, g.Key.LeaveTypeId, Units = g.Sum(e => e.Units) })
            .ToListAsync(cancellationToken);
        var pendingLeave = await requests
            .GroupBy(r => new { r.EmployeeId, r.LeaveTypeId })
            .Select(g => new { g.Key.EmployeeId, g.Key.LeaveTypeId, Units = g.Sum(r => r.TotalUnits) })
            .ToListAsync(cancellationToken);
        var pendingAdjustments = await adjustments
            .GroupBy(a => new { a.EmployeeId, a.LeaveTypeId })
            .Select(g => new { g.Key.EmployeeId, g.Key.LeaveTypeId, Units = -g.Sum(a => a.Units) })
            .ToListAsync(cancellationToken);

        var pending = pendingLeave.Concat(pendingAdjustments)
            .GroupBy(p => (p.EmployeeId, p.LeaveTypeId))
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Units));
        var keys = balances.Select(b => (b.EmployeeId, b.LeaveTypeId)).Concat(pending.Keys).Distinct();
        var byKey = balances.ToDictionary(b => (b.EmployeeId, b.LeaveTypeId), b => b.Units);
        return [.. keys.Select(k => new ReportBalance(k.EmployeeId, k.LeaveTypeId, byKey.GetValueOrDefault(k), pending.GetValueOrDefault(k)))];
    }

    /// <summary>The levels of each subject's current (latest round's) approval run.</summary>
    private async Task<Dictionary<Subject, IReadOnlyList<ReportApprovalLevel>>> LevelsAsync(
        List<int> requestIds,
        List<int> adjustmentIds,
        List<int> batchIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Subject, IReadOnlyList<ReportApprovalLevel>>();
        if (requestIds.Count + adjustmentIds.Count + batchIds.Count == 0)
        {
            return result;
        }

        var instances = await dbContext.Set<ApprovalInstance>().AsNoTracking()
            .Where(i => (i.LeaveRequestId != null && requestIds.Contains(i.LeaveRequestId.Value))
                || (i.LeaveAdjustmentId != null && adjustmentIds.Contains(i.LeaveAdjustmentId.Value))
                || (i.UploadBatchId != null && i.LeaveRequestId == null && i.LeaveAdjustmentId == null && batchIds.Contains(i.UploadBatchId.Value)))
            .Select(i => new { i.Id, i.LeaveRequestId, i.LeaveAdjustmentId, i.UploadBatchId, i.RoundNo })
            .ToListAsync(cancellationToken);
        var current = instances
            .GroupBy(i => i.LeaveRequestId is int request ? new Subject(SubjectKind.Request, request)
                : i.LeaveAdjustmentId is int adjustment ? new Subject(SubjectKind.Adjustment, adjustment)
                : new Subject(SubjectKind.Batch, i.UploadBatchId!.Value))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.RoundNo).ThenByDescending(i => i.Id).First().Id);
        var instanceIds = current.Values.ToList();

        var steps = await dbContext.Set<ApprovalStep>().AsNoTracking()
            .Where(s => instanceIds.Contains(s.InstanceId))
            .Select(s => new { s.Id, s.InstanceId, s.LevelNo, s.Status, s.ActionedByEmployeeId, s.ActionedByUserId })
            .ToListAsync(cancellationToken);
        var stepIds = steps.Select(s => s.Id).ToList();
        var positions = stepIds.Count == 0
            ? []
            : await dbContext.Set<ApprovalStepPosition>().AsNoTracking()
                .Where(p => stepIds.Contains(p.StepId))
                .Select(p => new { p.StepId, p.PositionDescription })
                .ToListAsync(cancellationToken);
        var positionsByStep = positions.ToLookup(p => p.StepId, p => p.PositionDescription.Trim());

        var employeeIds = steps.Select(s => s.ActionedByEmployeeId).OfType<int>().Distinct().ToList();
        var employeeNames = employeeIds.Count == 0
            ? []
            : (await dbContext.Set<EmployeeRow>().AsNoTracking()
                .Where(e => employeeIds.Contains(e.Id))
                .Select(e => new { e.Id, e.FirstName, e.Surname })
                .ToListAsync(cancellationToken))
                .ToDictionary(e => e.Id, e => $"{e.FirstName.Trim()} {e.Surname.Trim()}");
        var userNames = await UserNamesAsync(steps.Where(s => s.ActionedByEmployeeId == null).Select(s => s.ActionedByUserId).OfType<int>(), cancellationToken);

        var stepsByInstance = steps.ToLookup(s => s.InstanceId);
        foreach (var (subject, instanceId) in current)
        {
            result[subject] = [.. stepsByInstance[instanceId]
                .OrderBy(s => s.LevelNo)
                .Select(s =>
                {
                    string? approver = s.ActionedByEmployeeId is int employee ? employeeNames.GetValueOrDefault(employee)
                        : s.ActionedByUserId is int user ? userNames.GetValueOrDefault(user)
                        : null;
                    if (approver is null)
                    {
                        var routed = positionsByStep[s.Id].Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        approver = routed.Count switch
                        {
                            0 => null,
                            <= 2 => string.Join(" / ", routed),
                            _ => $"{routed[0]} / {routed[1]} +{(routed.Count - 2).ToString(CultureInfo.InvariantCulture)}",
                        };
                    }

                    return new ReportApprovalLevel(s.LevelNo, StepStatus(s.Status), approver);
                })];
        }

        return result;
    }

    private async Task<Dictionary<int, string>> UserNamesAsync(IEnumerable<int> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return (await dbContext.Set<UserDetail>().AsNoTracking()
                .Where(u => ids.Contains(u.UserId))
                .Select(u => new { u.UserId, u.FirstName, u.LastName })
                .ToListAsync(cancellationToken))
            .ToDictionary(u => u.UserId, u => $"{u.FirstName.Trim()} {u.LastName.Trim()}");
    }

    private static string StepStatus(ApprovalStepStatus status) => status switch
    {
        ApprovalStepStatus.Approved => "Approved",
        ApprovalStepStatus.Declined => "Declined",
        ApprovalStepStatus.Pending => "Pending",
        ApprovalStepStatus.Waiting => "Waiting",
        ApprovalStepStatus.Unresolved => "Unresolved",
        ApprovalStepStatus.SkippedRequester => "Skipped",
        ApprovalStepStatus.SkippedByOverride => "Skipped by Master Approver",
        _ => "Withdrawn",
    };

    private static string Batch(int batchId) => $"Bulk upload BU-{batchId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>"Tanduxolo Peter" → "TP".</summary>
    private static string Initials(string names) =>
        string.Concat(names.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => char.ToUpperInvariant(part[0])));

    private enum SubjectKind
    {
        Request,
        Adjustment,
        Batch,
    }

    private readonly record struct Subject(SubjectKind Kind, int Id);
}
