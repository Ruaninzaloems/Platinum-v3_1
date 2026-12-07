using System.Globalization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.Reports;

/// <summary>
/// Reports › Leave Reports (permission 3316): the V3 reports Captured Leave Transactions, Leave Transaction Status, Leave
/// Taken, Leave Taken on a Monday and Leave Balance. Each report is a table (columns and rows) that the page shows,
/// prints and exports to Excel. Read-only. See docs/leave-reports.md.
/// </summary>
public sealed class LeaveReportsService(ILeaveReportsReader reader, ILeaveRegisterReader registerReader, TimeProvider timeProvider)
{
    /// <summary>Longest range one report may cover (as the Leave Register).</summary>
    public const int MaxDays = LeaveRegisterService.MaxDays;

    /// <summary>The URL key of each report.</summary>
    public static readonly IReadOnlyDictionary<string, LeaveReportKind> Keys = new Dictionary<string, LeaveReportKind>(StringComparer.OrdinalIgnoreCase)
    {
        ["captured-transactions"] = LeaveReportKind.CapturedTransactions,
        ["transaction-status"] = LeaveReportKind.TransactionStatus,
        ["leave-taken"] = LeaveReportKind.LeaveTaken,
        ["leave-taken-on-monday"] = LeaveReportKind.LeaveTakenOnMonday,
        ["leave-balance"] = LeaveReportKind.LeaveBalance,
    };

    private static readonly string[] Statuses = ["pending", "approved", "declined", "cancelled"];

    public Task<LeaveRegisterFilters> GetFiltersAsync(CancellationToken cancellationToken) => registerReader.GetFiltersAsync(cancellationToken);

    private DateTime Now => TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), timeProvider.LocalTimeZone).DateTime;

    private DateOnly Today => DateOnly.FromDateTime(Now);

    public async Task<OperationResult<LeaveReport>> RunAsync(LeaveReportQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var balance = query.Kind == LeaveReportKind.LeaveBalance;
        if (!balance && query.To < query.From)
        {
            return OperationResult.Invalid<LeaveReport>("to", "The To Date must be on or after the From Date.");
        }

        if (!balance && query.To.DayNumber - query.From.DayNumber + 1 > MaxDays)
        {
            return OperationResult.Invalid<LeaveReport>("to", "A report can cover at most three years. Choose a shorter range.");
        }

        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim().ToLowerInvariant();
        if (status is not null && !Statuses.Contains(status))
        {
            return OperationResult.Invalid<LeaveReport>("status", "Choose a status: pending, approved, declined or cancelled.");
        }

        query = balance ? query with { From = query.To, Status = null } : query with { Status = status };
        var filters = await registerReader.GetFiltersAsync(cancellationToken);
        var context = new Context(
            query,
            (await reader.GetEmployeesAsync(cancellationToken)).ToDictionary(e => e.Id),
            (await reader.GetAssignmentsAsync(cancellationToken)).ToLookup(a => a.EmployeeId),
            (await reader.GetLeaveTypesAsync(cancellationToken)).ToDictionary(t => t.Id));

        var built = query.Kind switch
        {
            LeaveReportKind.CapturedTransactions or LeaveReportKind.TransactionStatus => await TransactionsAsync(context, cancellationToken),
            LeaveReportKind.LeaveTaken => await TakenAsync(context, cancellationToken),
            LeaveReportKind.LeaveTakenOnMonday => await MondaysAsync(context, cancellationToken),
            _ => await BalancesAsync(context, cancellationToken),
        };

        return OperationResult.Succeeded(new LeaveReport(
            Keys.First(k => k.Value == query.Kind).Key,
            Title(query.Kind),
            filters.OrganisationName,
            Now,
            Criteria(query, filters),
            built.Notes,
            built.Columns,
            built.Rows,
            built.TotalsLabel,
            built.Totals));
    }

    public static string Title(LeaveReportKind kind) => kind switch
    {
        LeaveReportKind.CapturedTransactions => "Captured Leave Transactions",
        LeaveReportKind.TransactionStatus => "Leave Transaction Status",
        LeaveReportKind.LeaveTaken => "Leave Taken",
        LeaveReportKind.LeaveTakenOnMonday => "Leave Taken on a Monday",
        _ => "Leave Balance",
    };

    // ---- Captured Leave Transactions and Leave Transaction Status -------------------------------------------------

    private async Task<Built> TransactionsAsync(Context context, CancellationToken cancellationToken)
    {
        var query = context.Query;
        var captured = query.Kind == LeaveReportKind.CapturedTransactions;
        var zone = timeProvider.LocalTimeZone;
        var window = captured
            ? new ReportTransactionWindow(Utc(query.From, zone), Utc(query.To.AddDays(1), zone), null, null)
            : new ReportTransactionWindow(null, null, query.From, query.To);
        var transactions = await reader.GetTransactionsAsync(window, query.LeaveTypeId, cancellationToken);

        var rows = transactions
            .Where(t => context.Includes(t.EmployeeId) && StatusMatches(t.Status, query.Status))
            .Select(t => (Transaction: t, Employee: context.Employees[t.EmployeeId]))
            .OrderBy(r => r.Employee, EmployeeOrder.Instance)
            .ThenBy(r => r.Transaction.StartDate)
            .ThenBy(r => r.Transaction.CreatedDate)
            .Select(r =>
            {
                var (t, e) = r;
                var first = t.Levels.FirstOrDefault(l => l.LevelNo == 1);
                var second = t.Levels.FirstOrDefault(l => l.LevelNo == 2);
                var final = t.Levels.Count >= 3 ? t.Levels[^1] : null;
                var type = context.LeaveTypes.GetValueOrDefault(t.LeaveTypeId);
                var row = Employee(e);
                row["leaveScheme"] = context.SchemeOn(e.Id, t.StartDate);
                row["leaveType"] = type?.Description ?? $"Leave Type {t.LeaveTypeId.ToString(CultureInfo.InvariantCulture)}";
                row["transaction"] = t.Transaction;
                row["documentNumber"] = $"{(t.IsRequest ? "LR" : "LA")}-{t.Id.ToString(CultureInfo.InvariantCulture)}";
                row["manualDocumentNumber"] = Blank(t.ManualDocumentNumber);
                row["reason"] = Blank(t.Reason);
                row["startDate"] = t.StartDate;
                row["endDate"] = t.EndDate;
                row["days"] = t.Units;
                row["unit"] = ReportUnits.Name(type?.Unit ?? BalanceUnit.Days);
                row["status"] = StatusText(t.Status);
                row["firstApprover"] = LevelText(first);
                row["secondApprover"] = LevelText(second);
                row["finalApprover"] = LevelText(final);
                row["documents"] = t.HasDocuments ? "Yes" : "No";
                row["capturedVia"] = t.CapturedVia;
                row["dateCaptured"] = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(t.CreatedDate, DateTimeKind.Utc), zone));
                row["capturedBy"] = t.CreatedByName;
                return (IReadOnlyDictionary<string, object?>)row;
            })
            .ToList();

        var now = Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        List<string> notes = captured
            ?
            [
                "Leave requests and adjustments captured in the range (Date Captured), whatever their leave dates; including bulk uploads. Drafts are not listed.",
                $"Approval status and approvers as at {now}. An approver in brackets has not acted yet: the level shows the positions it is with.",
            ]
            :
            [
                "Leave requests whose leave dates overlap the range, and adjustments dated in it; including bulk uploads. Drafts are not listed.",
                $"Status and approvers as at {now}. Final Approver shows the last level when there are three or more levels.",
            ];

        List<ReportColumn> columns = captured
            ?
            [
                .. EmployeeColumns(initials: true),
                new("leaveScheme", "Leave Scheme", "text", 4),
                new("leaveType", "Leave Type", "text", 4),
                new("transaction", "Transaction", "text", 2.5),
                new("documentNumber", "Document Number", "text", 2),
                new("manualDocumentNumber", "Manual Document Number", "text", 2.5),
                new("reason", "Reason for Leave", "text", 4),
                new("startDate", "Start Date", "date", 2),
                new("endDate", "End Date", "date", 2),
                new("days", "Days", "number", 1.5),
                new("unit", "Unit", "text", 1),
                new("status", "Approval Status", "text", 2.5),
                new("firstApprover", "First Approver", "text", 4),
                new("documents", "Documents Attached", "text", 1.5),
                new("capturedVia", "Captured Via", "text", 3),
                new("dateCaptured", "Date Captured", "date", 2),
                new("capturedBy", "Captured By", "text", 3),
            ]
            :
            [
                .. EmployeeColumns(initials: false),
                new("leaveType", "Leave Type", "text", 4),
                new("transaction", "Transaction", "text", 2.5),
                new("documentNumber", "Document Number", "text", 2),
                new("manualDocumentNumber", "Manual Document Number", "text", 2.5),
                new("reason", "Reason for Leave", "text", 4),
                new("startDate", "Start Date", "date", 2),
                new("endDate", "End Date", "date", 2),
                new("days", "Days", "number", 1.5),
                new("unit", "Unit", "text", 1),
                new("status", "Status", "text", 2.5),
                new("firstApprover", "First Approver", "text", 4),
                new("secondApprover", "Second Approver", "text", 4),
                new("finalApprover", "Final Approver", "text", 4),
                new("documents", "Documents Attached", "text", 1.5),
            ];

        return new Built(notes, columns, rows, null, []);
    }

    // ---- Leave Taken ----------------------------------------------------------------------------------------------

    private async Task<Built> TakenAsync(Context context, CancellationToken cancellationToken)
    {
        var query = context.Query;
        var days = (await reader.GetTakenAsync(query.From, query.To, query.LeaveTypeId, cancellationToken))
            .Where(d => context.Includes(d.EmployeeId))
            .ToList();
        var requests = await reader.GetRequestsAsync([.. days.Select(d => d.RequestId).Distinct()], cancellationToken);

        var taken = days
            .GroupBy(d => (d.RequestId, d.EmployeeId, d.LeaveTypeId))
            .Select(g => (g.Key.RequestId, g.Key.EmployeeId, g.Key.LeaveTypeId, Units: g.Sum(d => d.Units), First: g.Min(d => d.Date), Last: g.Max(d => d.Date)))
            .Where(t => t.Units != 0m)
            .Select(t => (Taken: t, Employee: context.Employees[t.EmployeeId], Request: requests.GetValueOrDefault(t.RequestId)))
            .OrderBy(r => r.Employee, EmployeeOrder.Instance)
            .ThenBy(r => r.Request?.StartDate ?? r.Taken.First)
            .ThenBy(r => r.Taken.RequestId)
            .ToList();

        var rows = taken.Select(r =>
        {
            var type = context.LeaveTypes.GetValueOrDefault(r.Taken.LeaveTypeId);
            var row = Employee(r.Employee);
            row["department"] = r.Employee.Department;
            row["division"] = r.Employee.Division;
            row["leaveType"] = type?.Description;
            row["documentNumber"] = $"LR-{r.Taken.RequestId.ToString(CultureInfo.InvariantCulture)}";
            row["manualDocumentNumber"] = Blank(r.Request?.ManualDocumentNumber);
            row["fromDate"] = r.Request?.StartDate ?? r.Taken.First;
            row["toDate"] = r.Request?.EndDate ?? r.Taken.Last;
            row["daysTaken"] = r.Taken.Units;
            row["unit"] = ReportUnits.Name(type?.Unit ?? BalanceUnit.Days);
            row["reason"] = Blank(r.Request?.Reason);
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();

        var totals = Totals(taken.Select(r => (r.Taken.LeaveTypeId, r.Employee.Id, r.Taken.Units)), context);
        return new Built(
            [
                "Approved leave only. Leave that starts before the From Date or ends after the To Date shows its full dates, " +
                    "but Days Taken counts only its days inside the range. Cancelled leave is left out.",
            ],
            [
                .. EmployeeColumns(initials: false),
                new("department", "Department", "text", 4),
                new("division", "Division", "text", 4),
                new("leaveType", "Leave Type", "text", 4),
                new("documentNumber", "Document Number", "text", 2),
                new("manualDocumentNumber", "Manual Document Number", "text", 2.5),
                new("fromDate", "From Date", "date", 2),
                new("toDate", "To Date", "date", 2),
                new("daysTaken", "Days Taken", "number", 1.5),
                new("unit", "Unit", "text", 1),
                new("reason", "Reason for Leave", "text", 4),
            ],
            rows,
            "Taken",
            totals);
    }

    // ---- Leave Taken on a Monday ----------------------------------------------------------------------------------

    private async Task<Built> MondaysAsync(Context context, CancellationToken cancellationToken)
    {
        var query = context.Query;
        var mondays = (await reader.GetTakenAsync(query.From, query.To, query.LeaveTypeId, cancellationToken))
            .Where(d => d.Date.DayOfWeek == DayOfWeek.Monday && context.Includes(d.EmployeeId))
            .GroupBy(d => (d.RequestId, d.EmployeeId, d.LeaveTypeId, d.Date))
            .Select(g => (g.Key.RequestId, g.Key.EmployeeId, g.Key.LeaveTypeId, g.Key.Date, Units: g.Sum(d => d.Units)))
            .Where(d => d.Units != 0m)
            .ToList();
        var requests = await reader.GetRequestsAsync([.. mondays.Select(d => d.RequestId).Distinct()], cancellationToken);

        var ordered = mondays
            .Select(d => (Day: d, Employee: context.Employees[d.EmployeeId], Request: requests.GetValueOrDefault(d.RequestId)))
            .OrderBy(r => r.Employee, EmployeeOrder.Instance)
            .ThenBy(r => r.Day.Date)
            .ThenBy(r => r.Day.RequestId)
            .ToList();

        var rows = ordered.Select(r =>
        {
            var type = context.LeaveTypes.GetValueOrDefault(r.Day.LeaveTypeId);
            var row = Employee(r.Employee);
            row["department"] = r.Employee.Department;
            row["division"] = r.Employee.Division;
            row["leaveType"] = type?.Description;
            row["documentNumber"] = $"LR-{r.Day.RequestId.ToString(CultureInfo.InvariantCulture)}";
            row["manualDocumentNumber"] = Blank(r.Request?.ManualDocumentNumber);
            row["startDate"] = r.Request?.StartDate;
            row["endDate"] = r.Request?.EndDate;
            row["monday"] = r.Day.Date;
            row["days"] = r.Day.Units;
            row["unit"] = ReportUnits.Name(type?.Unit ?? BalanceUnit.Days);
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();

        var totals = Totals(ordered.Select(r => (r.Day.LeaveTypeId, r.Employee.Id, r.Day.Units)), context);
        return new Built(
            ["Approved leave only: one row for each Monday inside the range that an approved leave request charged. Cancelled leave is left out."],
            [
                .. EmployeeColumns(initials: false),
                new("department", "Department", "text", 4),
                new("division", "Division", "text", 4),
                new("leaveType", "Leave Type", "text", 4),
                new("documentNumber", "Document Number", "text", 2),
                new("manualDocumentNumber", "Manual Document Number", "text", 2.5),
                new("startDate", "Start Date", "date", 2),
                new("endDate", "End Date", "date", 2),
                new("monday", "Monday", "date", 2),
                new("days", "Days", "number", 1.5),
                new("unit", "Unit", "text", 1),
            ],
            rows,
            "Taken on Mondays",
            totals);
    }

    // ---- Leave Balance --------------------------------------------------------------------------------------------

    private async Task<Built> BalancesAsync(Context context, CancellationToken cancellationToken)
    {
        var asAt = context.Query.To;
        var withPending = asAt >= Today;
        var balances = (await reader.GetBalancesAsync(asAt, context.Query.LeaveTypeId, cancellationToken))
            .Where(b => context.Includes(b.EmployeeId))
            .Select(b => withPending ? b : b with { Pending = 0m })
            .Where(b => b.Balance != 0m || b.Pending != 0m)
            .Select(b => (Balance: b, Employee: context.Employees[b.EmployeeId], Type: context.LeaveTypes.GetValueOrDefault(b.LeaveTypeId)))
            .OrderBy(r => r.Employee, EmployeeOrder.Instance)
            .ThenBy(r => r.Type?.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rows = balances.Select(r =>
        {
            var row = Employee(r.Employee);
            row["department"] = r.Employee.Department;
            row["division"] = r.Employee.Division;
            row["leaveScheme"] = context.SchemeOn(r.Employee.Id, asAt);
            row["leaveType"] = r.Type?.Description;
            row["balance"] = r.Balance.Balance;
            row["pending"] = r.Balance.Pending;
            row["available"] = r.Balance.Balance - r.Balance.Pending;
            row["unit"] = ReportUnits.Name(r.Type?.Unit ?? BalanceUnit.Days);
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();

        var totals = Totals(balances.Select(r => (r.Balance.LeaveTypeId, r.Employee.Id, r.Balance.Balance - r.Balance.Pending)), context);
        return new Built(
            [
                $"Balances at the close of {asAt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} from approved transactions only (the posted ledger). Leave Types with a zero balance are left out.",
                withPending
                    ? "Pending is leave and negative adjustments awaiting approval now; Available = Balance − Pending."
                    : "The as-at date is in the past, so nothing is shown as pending; Available = Balance.",
            ],
            [
                .. EmployeeColumns(initials: false),
                new("department", "Department", "text", 4),
                new("division", "Division", "text", 4),
                new("leaveScheme", "Leave Scheme", "text", 4),
                new("leaveType", "Leave Type", "text", 4),
                new("balance", "Balance", "number", 1.5),
                new("pending", "Pending", "number", 1.5),
                new("available", "Available Leave Balance", "number", 2),
                new("unit", "Unit", "text", 1),
            ],
            rows,
            "Available",
            totals);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------

    private static List<ReportColumn> EmployeeColumns(bool initials) => initials
        ?
        [
            new("employeeNumber", "Employee Number", "text", 2),
            new("initials", "Initials", "text", 1.5),
            new("surname", "Employee Surname", "text", 3),
        ]
        :
        [
            new("employeeNumber", "Employee Number", "text", 2),
            new("employeeName", "Employee Name", "text", 3),
            new("surname", "Employee Surname", "text", 3),
        ];

    private static Dictionary<string, object?> Employee(ReportEmployee employee) => new()
    {
        ["employeeId"] = employee.Id,
        ["employeeNumber"] = employee.EmpCode ?? employee.Id.ToString(CultureInfo.InvariantCulture),
        ["initials"] = employee.Initials,
        ["employeeName"] = employee.FirstNames,
        ["surname"] = employee.Surname,
    };

    private static List<ReportTotal> Totals(IEnumerable<(int LeaveTypeId, int EmployeeId, decimal Units)> items, Context context) =>
    [
        .. items
            .GroupBy(i => i.LeaveTypeId)
            .Select(g =>
            {
                var type = context.LeaveTypes.GetValueOrDefault(g.Key);
                return new ReportTotal(
                    type?.Description ?? $"Leave Type {g.Key.ToString(CultureInfo.InvariantCulture)}",
                    ReportUnits.Name(type?.Unit ?? BalanceUnit.Days),
                    g.Count(),
                    g.Select(i => i.EmployeeId).Distinct().Count(),
                    g.Sum(i => i.Units));
            })
            .OrderBy(t => t.LeaveType, StringComparer.OrdinalIgnoreCase),
    ];

    private static bool StatusMatches(LeaveRequestStatus status, string? filter) => filter switch
    {
        null => true,
        "pending" => status == LeaveRequestStatus.Submitted,
        "approved" => status is LeaveRequestStatus.Approved or LeaveRequestStatus.CancellationRequested,
        "declined" => status == LeaveRequestStatus.Declined,
        _ => status == LeaveRequestStatus.Cancelled,
    };

    public static string StatusText(LeaveRequestStatus status) => status switch
    {
        LeaveRequestStatus.Submitted => "Pending approval",
        LeaveRequestStatus.Approved => "Approved",
        LeaveRequestStatus.Declined => "Declined",
        LeaveRequestStatus.Cancelled => "Cancelled",
        LeaveRequestStatus.CancellationRequested => "Cancellation requested",
        _ => "Draft",
    };

    /// <summary>"Name (Approved)", "Position (Pending)", or blank when the level does not exist.</summary>
    public static string? LevelText(ReportApprovalLevel? level) => level switch
    {
        null => null,
        { Approver: null } => level.Status,
        _ => $"{level.Approver} ({level.Status})",
    };

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DateTime Utc(DateOnly localDate, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified), zone);

    private static List<RegisterCriterion> Criteria(LeaveReportQuery query, LeaveRegisterFilters filters)
    {
        static string Name<T>(IEnumerable<T> options, int? id, Func<T, int> key, Func<T, string> name) =>
            id is int value ? options.Where(o => key(o) == value).Select(name).FirstOrDefault() ?? $"#{value}" : "All";

        static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        var result = new List<RegisterCriterion>();
        if (query.Kind == LeaveReportKind.LeaveBalance)
        {
            result.Add(new("As at", Date(query.To)));
        }
        else
        {
            var basis = query.Kind == LeaveReportKind.CapturedTransactions ? "Captured " : string.Empty;
            result.Add(new($"{basis}From", Date(query.From)));
            result.Add(new($"{basis}To", Date(query.To)));
        }

        result.AddRange(
        [
            new("Employee", string.IsNullOrWhiteSpace(query.Search) ? "All" : query.Search.Trim()),
            new("Department", Name(filters.Departments, query.DepartmentId, o => o.Id, o => o.Name)),
            new("Division", Name(filters.Divisions, query.DivisionId, o => o.Id, o => o.Name)),
            new("Cycle", Name(filters.Cycles, query.CycleId, o => o.Id, o => o.Name)),
            new("Leave Scheme", Name(filters.LeaveSchemes, query.LeaveSchemeId, o => o.Id, o => o.Name)),
            new("Leave Type", Name(filters.LeaveTypes, query.LeaveTypeId, o => o.Id, o => o.Name)),
        ]);
        if (query.Kind is LeaveReportKind.CapturedTransactions or LeaveReportKind.TransactionStatus)
        {
            result.Add(new("Status", query.Status is null ? "All" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(query.Status)));
        }

        return result;
    }

    private sealed record Built(
        IReadOnlyList<string> Notes,
        IReadOnlyList<ReportColumn> Columns,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
        string? TotalsLabel,
        IReadOnlyList<ReportTotal> Totals);

    /// <summary>The query with the employees, assignments and Leave Types it is filtered and described with.</summary>
    private sealed class Context(
        LeaveReportQuery query,
        Dictionary<int, ReportEmployee> employees,
        ILookup<int, ReportAssignment> assignments,
        Dictionary<int, RegisterLeaveTypeFacts> leaveTypes)
    {
        private readonly Dictionary<int, bool> included = [];

        public LeaveReportQuery Query { get; } = query;

        public Dictionary<int, ReportEmployee> Employees { get; } = employees;

        public Dictionary<int, RegisterLeaveTypeFacts> LeaveTypes { get; } = leaveTypes;

        /// <summary>The employee exists and matches the employee filters (the scheme: at any time in the range).</summary>
        public bool Includes(int employeeId)
        {
            if (included.TryGetValue(employeeId, out var known))
            {
                return known;
            }

            var result = Employees.TryGetValue(employeeId, out var employee) && Matches(employee);
            included[employeeId] = result;
            return result;
        }

        /// <summary>The Leave Scheme (or "Not entitled") on <paramref name="date"/>, else the nearest assignment before it, else after it.</summary>
        public string? SchemeOn(int employeeId, DateOnly date)
        {
            var held = assignments[employeeId].ToList();
            var assignment = held.FirstOrDefault(a => a.StartDate <= date && date <= a.EndDate)
                ?? held.Where(a => a.EndDate < date).OrderByDescending(a => a.EndDate).FirstOrDefault()
                ?? held.OrderBy(a => a.StartDate).FirstOrDefault();
            return assignment switch
            {
                null => null,
                { LeaveSchemeId: null } => "Not entitled",
                _ => assignment.LeaveScheme,
            };
        }

        private bool Matches(ReportEmployee employee)
        {
            if ((Query.DepartmentId is int department && employee.DepartmentId != department)
                || (Query.DivisionId is int division && employee.DivisionId != division)
                || (Query.CycleId is int cycle && employee.CycleId != cycle))
            {
                return false;
            }

            if (Query.LeaveSchemeId is int scheme
                && !assignments[employee.Id].Any(a => a.LeaveSchemeId == scheme && a.StartDate <= Query.To && a.EndDate >= Query.From))
            {
                return false;
            }

            var text = Query.Search?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }

            return $"{employee.FirstNames} {employee.Surname}".Contains(text, StringComparison.OrdinalIgnoreCase)
                || $"{employee.Surname}, {employee.FirstNames}".Contains(text, StringComparison.OrdinalIgnoreCase)
                || (employee.EmpCode?.Equals(text, StringComparison.OrdinalIgnoreCase) ?? false)
                || (employee.EmpCode?.TrimStart('0').Equals(text.TrimStart('0'), StringComparison.OrdinalIgnoreCase) ?? false)
                || employee.Id.ToString(CultureInfo.InvariantCulture) == text;
        }
    }

    /// <summary>By employee number as the Leave Register (numeric codes in numeric order), then surname.</summary>
    private sealed class EmployeeOrder : IComparer<ReportEmployee>
    {
        public static readonly EmployeeOrder Instance = new();

        public int Compare(ReportEmployee? x, ReportEmployee? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null || y is null)
            {
                return x is null ? 1 : -1;
            }

            var byMissing = (x.EmpCode is null).CompareTo(y.EmpCode is null);
            if (byMissing != 0)
            {
                return byMissing;
            }

            var byLength = (x.EmpCode?.Length ?? 0).CompareTo(y.EmpCode?.Length ?? 0);
            if (byLength != 0)
            {
                return byLength;
            }

            var byCode = StringComparer.OrdinalIgnoreCase.Compare(x.EmpCode, y.EmpCode);
            if (byCode != 0)
            {
                return byCode;
            }

            var bySurname = StringComparer.OrdinalIgnoreCase.Compare(x.Surname, y.Surname);
            return bySurname != 0 ? bySurname : x.Id.CompareTo(y.Id);
        }
    }
}
