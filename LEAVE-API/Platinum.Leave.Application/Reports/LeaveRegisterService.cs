using System.Globalization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Ledger;

namespace Platinum.Leave.Application.Reports;

/// <summary>
/// One line of a rule's register: a ledger movement, or the movements of one document. <see cref="StartDate"/> and
/// <see cref="EndDate"/> are the first and last day inside the register range: leave from 20 Dec to 15 Jan on a
/// register to 31 Dec shows 20–31 Dec with only those days.
/// </summary>
/// <param name="Kind">opening, accrued, taken, adjustment, carriedForward, forfeited or encashed.</param>
/// <param name="Balance">The rule's balance after this line.</param>
public sealed record RegisterLine(
    string Kind,
    string Description,
    DateOnly StartDate,
    DateOnly EndDate,
    string? DocumentNumber,
    string? Details,
    DateOnly? CaptureDate,
    decimal Units,
    decimal Balance);

/// <summary>Movements by kind. <see cref="OpeningLoaded"/> is opening balances dated inside the range.</summary>
public sealed record RegisterTotals(
    decimal BroughtForward,
    decimal OpeningLoaded,
    decimal Accrued,
    decimal Taken,
    decimal Adjusted,
    decimal CarriedForward,
    decimal Forfeited,
    decimal Encashed,
    decimal Closing)
{
    public static readonly RegisterTotals Zero = new(0, 0, 0, 0, 0, 0, 0, 0, 0);

    public RegisterTotals Add(RegisterTotals other) => new(
        BroughtForward + other.BroughtForward,
        OpeningLoaded + other.OpeningLoaded,
        Accrued + other.Accrued,
        Taken + other.Taken,
        Adjusted + other.Adjusted,
        CarriedForward + other.CarriedForward,
        Forfeited + other.Forfeited,
        Encashed + other.Encashed,
        Closing + other.Closing);
}

/// <summary>A Leave Type rule (deduction priority): its balance brought forward, its lines and its closing balance.</summary>
public sealed record RegisterRule(int RuleId, int DeductionPriority, string Description, IReadOnlyList<RegisterLine> Lines, RegisterTotals Totals);

/// <param name="Unit">days or hours.</param>
public sealed record RegisterLeaveType(int LeaveTypeId, string Description, string Unit, IReadOnlyList<RegisterRule> Rules, RegisterTotals Totals);

public sealed record RegisterEmployee(RegisterEmployeeFacts Employee, IReadOnlyList<RegisterLeaveType> LeaveTypes);

/// <summary>A Leave Type over every employee in the register.</summary>
public sealed record RegisterTypeSummary(int LeaveTypeId, string Description, string Unit, int Employees, RegisterTotals Totals);

public sealed record RegisterCriterion(string Label, string Value);

/// <param name="EmployeesWithoutLeave">Employees in scope with no balance and no movement on the selected Leave Types.</param>
/// <param name="GeneratedAt">Local time on the server.</param>
public sealed record LeaveRegisterReport(
    DateOnly From,
    DateOnly To,
    string? OrganisationName,
    DateTime GeneratedAt,
    IReadOnlyList<RegisterCriterion> Criteria,
    int EmployeesInScope,
    int EmployeesWithoutLeave,
    IReadOnlyList<RegisterTypeSummary> Summary,
    IReadOnlyList<RegisterEmployee> Employees);

/// <summary>
/// Reports › Leave Register (permission 3314): per employee and Leave Type, the balance brought forward to the From date,
/// every APPROVED movement dated in the range (the posted ledger) and the closing balance at the To date. The ledger
/// holds one row per leave day, so leave crossing either end of the range counts only its days inside it; days before
/// From are in the balance brought forward. Cancelled leave (posted and reversed) is left out.
/// </summary>
public sealed class LeaveRegisterService(ILeaveRegisterReader reader, TimeProvider timeProvider)
{
    /// <summary>Longest range one register may cover.</summary>
    public const int MaxDays = 1096;

    public Task<LeaveRegisterFilters> GetFiltersAsync(CancellationToken cancellationToken) => reader.GetFiltersAsync(cancellationToken);

    public DateTime Now => TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), timeProvider.LocalTimeZone).DateTime;

    public async Task<OperationResult<LeaveRegisterReport>> RunAsync(LeaveRegisterQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.To < query.From)
        {
            return OperationResult.Invalid<LeaveRegisterReport>("to", "The To Date must be on or after the From Date.");
        }

        if (query.To.DayNumber - query.From.DayNumber + 1 > MaxDays)
        {
            return OperationResult.Invalid<LeaveRegisterReport>("to", "A register can cover at most three years. Choose a shorter range.");
        }

        var filters = await reader.GetFiltersAsync(cancellationToken);
        var employees = await reader.GetEmployeesAsync(query, cancellationToken);
        var ledger = await reader.GetLedgerAsync([.. employees.Select(e => e.Id)], query.From, query.To, query.LeaveTypeId, cancellationToken);
        var built = LeaveRegisterBuilder.Build(employees, ledger, timeProvider.LocalTimeZone);

        return OperationResult.Succeeded(new LeaveRegisterReport(
            query.From,
            query.To,
            filters.OrganisationName,
            Now,
            Criteria(query, filters),
            employees.Count,
            employees.Count - built.Count,
            LeaveRegisterBuilder.Summarise(built),
            built));
    }

    private static List<RegisterCriterion> Criteria(LeaveRegisterQuery query, LeaveRegisterFilters filters)
    {
        static string Name<T>(IEnumerable<T> options, int? id, Func<T, int> key, Func<T, string> name) =>
            id is int value ? options.Where(o => key(o) == value).Select(name).FirstOrDefault() ?? $"#{value}" : "All";

        return
        [
            new("From Date", query.From.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)),
            new("To Date", query.To.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)),
            new("Employee", string.IsNullOrWhiteSpace(query.Search) ? "All" : query.Search.Trim()),
            new("Department", Name(filters.Departments, query.DepartmentId, o => o.Id, o => o.Name)),
            new("Division", Name(filters.Divisions, query.DivisionId, o => o.Id, o => o.Name)),
            new("Cycle", Name(filters.Cycles, query.CycleId, o => o.Id, o => o.Name)),
            new("Leave Scheme", Name(filters.LeaveSchemes, query.LeaveSchemeId, o => o.Id, o => o.Name)),
            new("Leave Type", Name(filters.LeaveTypes, query.LeaveTypeId, o => o.Id, o => o.Name)),
        ];
    }
}

/// <summary>Builds the register from the employees and their ledger (pure; no data access).</summary>
public static class LeaveRegisterBuilder
{
    public static IReadOnlyList<RegisterEmployee> Build(
        IReadOnlyList<RegisterEmployeeFacts> employees,
        RegisterLedger ledger,
        TimeZoneInfo localZone)
    {
        ArgumentNullException.ThrowIfNull(employees);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(localZone);

        var types = ledger.LeaveTypes.ToDictionary(t => t.Id);
        var rules = ledger.Rules.ToDictionary(r => r.Id);
        var broughtForward = ledger.BroughtForward
            .GroupBy(b => b.EmployeeId)
            .ToDictionary(g => g.Key, g => g.GroupBy(b => b.LeaveTypeRuleId).ToDictionary(r => r.Key, r => r.Sum(b => b.Units)));
        var entries = ledger.Entries.GroupBy(e => e.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<RegisterEmployee>();
        foreach (var employee in employees)
        {
            var opening = broughtForward.GetValueOrDefault(employee.Id) ?? [];
            var moves = entries.GetValueOrDefault(employee.Id) ?? [];
            var ruleIds = opening.Keys.Concat(moves.Select(m => m.LeaveTypeRuleId)).Distinct();

            var leaveTypes = new List<RegisterLeaveType>();
            foreach (var typeGroup in ruleIds.GroupBy(id => TypeOf(id, rules, moves)))
            {
                var type = types.GetValueOrDefault(typeGroup.Key);
                var typeRules = new List<RegisterRule>();
                foreach (var ruleId in typeGroup.OrderBy(id => rules.GetValueOrDefault(id)?.DeductionPriority ?? int.MaxValue).ThenBy(id => id))
                {
                    var rule = rules.GetValueOrDefault(ruleId);
                    var start = opening.GetValueOrDefault(ruleId);
                    var lines = Lines(moves.Where(m => m.LeaveTypeRuleId == ruleId), start, ledger, localZone);
                    if (start == 0m && lines.Count == 0)
                    {
                        continue;
                    }

                    typeRules.Add(new RegisterRule(
                        ruleId,
                        rule?.DeductionPriority ?? 0,
                        rule?.Description ?? $"Rule {ruleId.ToString(CultureInfo.InvariantCulture)}",
                        lines,
                        Totals(start, lines)));
                }

                if (typeRules.Count > 0)
                {
                    leaveTypes.Add(new RegisterLeaveType(
                        typeGroup.Key,
                        type?.Description ?? $"Leave Type {typeGroup.Key.ToString(CultureInfo.InvariantCulture)}",
                        Unit(type?.Unit ?? BalanceUnit.Days),
                        typeRules,
                        typeRules.Aggregate(RegisterTotals.Zero, (sum, r) => sum.Add(r.Totals))));
                }
            }

            if (leaveTypes.Count > 0)
            {
                result.Add(new RegisterEmployee(employee, [.. leaveTypes.OrderBy(t => t.Description, StringComparer.OrdinalIgnoreCase)]));
            }
        }

        return result;
    }

    public static IReadOnlyList<RegisterTypeSummary> Summarise(IReadOnlyList<RegisterEmployee> employees)
    {
        ArgumentNullException.ThrowIfNull(employees);
        return [.. employees
            .SelectMany(e => e.LeaveTypes)
            .GroupBy(t => t.LeaveTypeId)
            .Select(g => new RegisterTypeSummary(
                g.Key,
                g.First().Description,
                g.First().Unit,
                g.Count(),
                g.Aggregate(RegisterTotals.Zero, (sum, t) => sum.Add(t.Totals))))
            .OrderBy(s => s.Description, StringComparer.OrdinalIgnoreCase)];
    }

    private static int TypeOf(int ruleId, Dictionary<int, RegisterRuleFacts> rules, List<RegisterEntry> moves) =>
        rules.TryGetValue(ruleId, out var rule)
            ? rule.LeaveTypeId
            : moves.FirstOrDefault(m => m.LeaveTypeRuleId == ruleId)?.LeaveTypeId ?? 0;

    private static string Unit(BalanceUnit unit) => unit == BalanceUnit.Hours ? "hours" : "days";

    /// <summary>
    /// One line per document (a leave request is one line however many days it has) or per other movement and date.
    /// Reversed rows cancel their originals; a document whose rows all cancel out is left out.
    /// </summary>
    private static List<RegisterLine> Lines(IEnumerable<RegisterEntry> entries, decimal broughtForward, RegisterLedger ledger, TimeZoneInfo zone)
    {
        var groups = entries.GroupBy(e => (
            e.SourceKind,
            e.SourceId,
            e.EntryType,
            Date: e.SourceKind == LedgerSourceKind.LeaveRequest ? DateOnly.MinValue : e.EffectiveDate));

        var unordered = new List<(int Order, RegisterLine Line)>();
        foreach (var group in groups)
        {
            var days = group.GroupBy(e => e.EffectiveDate).Where(d => d.Sum(e => e.Units) != 0m).Select(d => d.Key).ToList();
            var units = group.Sum(e => e.Units);
            if (days.Count == 0 || units == 0m)
            {
                continue;
            }

            var (kind, description, order) = Describe(group.Key.EntryType);
            string? document = null;
            var details = new List<string>();
            DateTime captured = group.Min(e => e.PostedAt);
            switch (group.Key.SourceKind)
            {
                case LedgerSourceKind.LeaveRequest when group.Key.SourceId is int requestId:
                    document = $"LR-{requestId.ToString(CultureInfo.InvariantCulture)}";
                    if (ledger.Requests.TryGetValue(requestId, out var request))
                    {
                        AddDetails(details, request);
                        captured = request.CreatedDate;
                    }

                    break;
                case LedgerSourceKind.LeaveAdjustment when group.Key.SourceId is int adjustmentId:
                    document = $"LA-{adjustmentId.ToString(CultureInfo.InvariantCulture)}";
                    if (ledger.Adjustments.TryGetValue(adjustmentId, out var adjustment))
                    {
                        AddDetails(details, adjustment);
                        captured = adjustment.CreatedDate;
                    }

                    break;
                case LedgerSourceKind.AccrualRun:
                    details.Add("Payroll accrual");
                    break;
                case LedgerSourceKind.CycleEnd:
                    details.Add("Leave cycle end");
                    break;
                case LedgerSourceKind.Termination:
                    details.Add("Termination");
                    break;
                case LedgerSourceKind.SchemeChange:
                    details.Add("Scheme change");
                    break;
            }

            unordered.Add((order, new RegisterLine(
                kind,
                description,
                days.Min(),
                days.Max(),
                document,
                details.Count > 0 ? string.Join(" · ", details) : null,
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(captured, DateTimeKind.Utc), zone)),
                units,
                0m)));
        }

        var balance = broughtForward;
        var lines = new List<RegisterLine>();
        foreach (var (_, line) in unordered.OrderBy(l => l.Line.StartDate).ThenBy(l => l.Order).ThenBy(l => l.Line.EndDate).ThenBy(l => l.Line.DocumentNumber, StringComparer.Ordinal))
        {
            balance += line.Units;
            lines.Add(line with { Balance = balance });
        }

        return lines;
    }

    private static void AddDetails(List<string> details, RegisterDocumentFacts document)
    {
        if (!string.IsNullOrWhiteSpace(document.Reason))
        {
            details.Add(document.Reason.Trim());
        }

        if (!string.IsNullOrWhiteSpace(document.ManualDocumentNumber))
        {
            details.Add($"Ref {document.ManualDocumentNumber.Trim()}");
        }
    }

    private static (string Kind, string Description, int Order) Describe(LedgerEntryType type) => type switch
    {
        LedgerEntryType.Opening => ("opening", "Opening balance", 0),
        LedgerEntryType.CarryForward => ("carriedForward", "Carried forward", 1),
        LedgerEntryType.Accrual => ("accrued", "Accrued", 2),
        LedgerEntryType.Adjustment => ("adjustment", "Adjustment", 3),
        LedgerEntryType.Taken => ("taken", "Taken", 4),
        LedgerEntryType.Encashed => ("encashed", "Encashed", 5),
        LedgerEntryType.Forfeit => ("forfeited", "Forfeited", 6),

        // A scheme change moving a balance between Leave Types: counted with the adjustments in the totals.
        LedgerEntryType.Transfer => ("adjustment", "Transferred", 3),
        _ => ("adjustment", "Movement", 7),
    };

    private static RegisterTotals Totals(decimal broughtForward, List<RegisterLine> lines)
    {
        decimal Sum(string kind) => lines.Where(l => l.Kind == kind).Sum(l => l.Units);
        return new RegisterTotals(
            broughtForward,
            Sum("opening"),
            Sum("accrued"),
            Sum("taken"),
            Sum("adjustment"),
            Sum("carriedForward"),
            Sum("forfeited"),
            Sum("encashed"),
            broughtForward + lines.Sum(l => l.Units));
    }
}
