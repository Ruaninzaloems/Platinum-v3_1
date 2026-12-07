using System.Globalization;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Domain.Accruals;

// dbo.Leave_AccrualRunLine codes (docs/database/18-leave-accruals.sql).

public enum AccrualOutcome : byte
{
    Posted = 1,

    /// <summary>The balance is already at Max Accumulation: nothing posted.</summary>
    Capped = 2,
    Skipped = 3,
    Failed = 4,
}

public enum AccrualSkipReason : byte
{
    NoJoiningDate = 1,
    NotEmployed = 2,
    NoEntitlement = 3,
    NoCycle = 4,

    /// <summary>Phase 1 only (before Days and Hours Worked accrual was built); kept for lines stored then.</summary>
    WorkedBasedNotSupported = 5,
    Failed = 6,

    /// <summary>Days and Hours Worked: the employee is not paid Rate Per Hour or Rate Per Day (C1).</summary>
    NotRateBased = 7,

    /// <summary>Days and Hours Worked: days and hours need converting, but the scheduled daily hours are unknown (C3).</summary>
    NoDailyHours = 8,

    /// <summary>Days and Hours Worked: the final run paid no units on the rule's salary heads.</summary>
    NoUnitsWorked = 9,

    /// <summary>Days and Hours Worked: the rule has no salary heads counted as worked (C2).</summary>
    NoSalaryHeads = 10,
}

/// <summary>EMS Payroll_Employee.SalaryBasedOn: what the Unit of a wage transaction holds (accrual design B9).</summary>
public enum SalaryBasis : byte
{
    RatePerHour = 1,
    RatePerDay = 2,
    CapturedValue = 3,
}

/// <summary>The pay period of an EMS final run; every accrual of the run is dated at its end (V3 §A1).</summary>
public sealed record AccrualPeriod(DateOnly Start, DateOnly End);

/// <param name="SalaryBasis">Null for a salaried employee.</param>
public sealed record AccrualEmployee(int EmployeeId, DateOnly? JoiningDate, DateOnly? EndDate, int GenderId, SalaryBasis? SalaryBasis = null);

/// <summary>
/// What the run's final payroll paid the employee per salary head: the summed wage units (hours for Rate Per Hour,
/// days for Rate Per Day). <see cref="DailyHours"/> are the employee's scheduled hours per working day in the pay
/// period, for converting days and hours (C3); null with <see cref="DailyHoursProblem"/> when they are unknown.
/// </summary>
public sealed record WorkedUnits(IReadOnlyDictionary<int, decimal> UnitsBySalaryHead, decimal? DailyHours, string? DailyHoursProblem = null)
{
    public static WorkedUnits None { get; } = new(new Dictionary<int, decimal>(), null);
}

/// <summary>What a rule has accrued once, whichever run posted it: the rule, the interval and the key date.</summary>
public sealed record AccrualKey(int LeaveTypeRuleId, AccrualInterval Kind, DateOnly KeyDate);

/// <param name="LeaveStartDate">The V2 start (take-on) date: opening balances cover everything before it (B1).</param>
/// <param name="Balances">Each rule's ledger balance dated on or before the period end (for Max Accumulation).</param>
/// <param name="Accrued">Keys already Posted or Capped for the employee.</param>
/// <param name="Worked">The final run's wage units, for Days and Hours Worked rules; null means none were paid.</param>
/// <param name="CycleStartDates">The employee's cycle start dates per Leave Type id (employment change design §6); a
/// type without any uses the joining date.</param>
public sealed record AccrualInput(
    AccrualPeriod Period,
    DateOnly LeaveStartDate,
    AccrualEmployee Employee,
    IReadOnlyList<EntitlementPeriod> Entitlement,
    IReadOnlyDictionary<int, LeaveType> LeaveTypes,
    IReadOnlyDictionary<int, decimal> Balances,
    IReadOnlySet<AccrualKey> Accrued,
    WorkedUnits? Worked = null,
    IReadOnlyDictionary<int, IReadOnlyList<DateOnly>>? CycleStartDates = null);

/// <summary>
/// One result of a run for an employee: a grant (Posted or Capped) or a reason the employee, a Leave Type or a rule was
/// skipped. The calculation values are a snapshot of the rule in force when the run processed (B12).
/// </summary>
public sealed record AccrualLine(
    int EmployeeId,
    int? LeaveTypeId,
    int? LeaveTypeRuleId,
    AccrualInterval? Kind,
    DateOnly? KeyDate,
    DateOnly? EffectiveDate,
    DateOnly? CycleStartDate,
    AccrualOutcome Outcome,
    AccrualSkipReason? SkipReason,
    string Message,
    ServiceUnit? ServiceUnit = null,
    int? ServiceCompleted = null,
    decimal? AccrualAmount = null,
    decimal? AccrualPerUnitsWorked = null,
    decimal? ProRataFactor = null,
    decimal? MaxAccumulation = null,
    decimal? BalanceBefore = null,
    decimal? CalculatedUnits = null,
    decimal? PostedUnits = null,
    decimal? UnitsWorked = null)
{
    public AccrualKey? Key => LeaveTypeRuleId is int rule && Kind is AccrualInterval kind && KeyDate is DateOnly key
        && Outcome is AccrualOutcome.Posted or AccrualOutcome.Capped
            ? new AccrualKey(rule, kind, key)
            : null;
}

/// <summary>
/// The accruals of one employee for one EMS final run (accrual design §4, decisions B1–B12). Pure: the caller loads
/// the inputs and stores the lines.
/// <list type="bullet">
/// <item>Monthly: each calendar month whose last day falls in the pay period. The employee must be employed and
/// entitled on that day; pro-rata (if on) counts the days employed and entitled in the month.</item>
/// <item>Yearly / Once Off: the full amount for the cycle year / cycle that contains the period end, once; pro-rata (if
/// on) counts the days left from the employee's eligibility start.</item>
/// <item>Take-on (B1): opening balances cover everything before the V2 start date, so a month ending before it, or a
/// cycle (year) that started before it, accrues nothing, unless the employee only became eligible after that date.</item>
/// <item>Service bands (B4): completed months or years from the joining date, measured on the month end (Monthly) or
/// at the cycle (year) start or later eligibility (Once Off, Yearly). Every matching rule accrues.</item>
/// <item>Max Accumulation (B5): the Leave Type value, when set, caps the type's total; otherwise the rule's own value
/// caps the rule. 0 or blank is no limit. An accrual crossing the cap is cut to the gap.</item>
/// <item>Days and Hours Worked (B9, C1–C3): once per final run, keyed by the period end, from the wage units the run
/// paid on the rule's salary heads. Only Rate Per Hour (units are hours) and Rate Per Day (units are days) employees
/// accrue; days and hours are converted with the scheduled daily hours. Amount × worked ÷ "per X worked", with
/// fractions and no remainder carried. The employee must be entitled and employed at the period end, like Monthly
/// without pro-rata, and service is measured then.</item>
/// <item>Termination (§6e): an employee whose EMS end date falls in the pay period accrues as at that date, and every
/// line is dated then. The month employment ends in accrues only on a Monthly rule with Pro-rata on Termination: the
/// days employed ÷ the days in the month. Yearly and Once Off grants are not pro-rated on termination.</item>
/// <item>End of entitlement (employment change design E4, Q1): a Leave Type the employee stops being entitled to during
/// the pay period (a scheme change, an ended additional Leave Type, Not Entitled) still accrues its Monthly rules for
/// the month it ends in, pro-rata: the days entitled ÷ the days in the month, whatever the pro-rata settings. The line
/// is dated the last day entitled. Yearly, Once Off and worked-based rules accrue only while entitled at the period end.</item>
/// <item>Cycles: an employee start date cycle runs from the joining date unless the employee has cycle start dates for
/// the Leave Type (<see cref="LeaveCycle"/>). Service is always measured from the joining date.</item>
/// <item>Rounding (A6): pro-rated amounts round to 2 decimals; stored units keep 4.</item>
/// </list>
/// </summary>
public static class AccrualCalculator
{
    public static IReadOnlyList<AccrualLine> Calculate(AccrualInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var employee = input.Employee;
        var end = input.Period.End;
        var lines = new List<AccrualLine>();

        if (employee.JoiningDate is not DateOnly joining)
        {
            return [Skip(employee.EmployeeId, AccrualSkipReason.NoJoiningDate, "The employee has no joining date, so service and cycles cannot be worked out.")];
        }

        if (joining > end || employee.EndDate < input.Period.Start)
        {
            var why = joining > end
                ? $"The employee joins on {Date(joining)}, after the period end."
                : $"The employee's employment ended on {Date(employee.EndDate!.Value)}, before this pay period.";
            return [Skip(employee.EmployeeId, AccrualSkipReason.NotEmployed, why)];
        }

        // An employee who leaves during the period accrues as at the last day employed (§6e): entitlement, rules and
        // cycles are taken then, and every line is dated then, so the termination balance includes it.
        var asAt = employee.EndDate is DateOnly left && left < end ? left : end;
        var periodStart = input.Period.Start;

        // Each Leave Type is taken as at the period end (or the last day employed), or, for a type whose entitlement
        // ended during the period (E4), as at its last day entitled.
        var typeDates = input.Entitlement
            .Where(p => p.StartDate <= asAt && p.EndDate >= periodStart)
            .GroupBy(p => p.LeaveTypeId)
            .Select(g => (TypeId: g.Key, AsAt: IsEntitled(input.Entitlement, g.Key, asAt) ? asAt : g.Max(p => p.EndDate)))
            .OrderBy(t => t.TypeId)
            .ToList();
        var noEntitlement = Skip(employee.EmployeeId, AccrualSkipReason.NoEntitlement, $"The employee is not entitled to any Leave Type on {Date(asAt)}.");
        if (typeDates.Count == 0)
        {
            return [noEntitlement];
        }

        var balances = new Dictionary<int, decimal>(input.Balances);
        foreach (var (typeId, typeAsAt) in typeDates)
        {
            var ended = typeAsAt < asAt;
            if (!input.LeaveTypes.TryGetValue(typeId, out var type)
                || type.StartDate > typeAsAt || type.EndDate < typeAsAt
                || (type.ApplicableGenderId is int gender && gender != employee.GenderId))
            {
                continue;
            }

            if (LeaveCycle.For(type, joining, input.CycleStartDates?.GetValueOrDefault(typeId)) is not { } cycle)
            {
                lines.Add(Skip(employee.EmployeeId, AccrualSkipReason.NoCycle, $"The leave cycle of {type.Description} cannot be worked out.") with { LeaveTypeId = type.Id });
                continue;
            }

            var eligibleFrom = Later(joining, EntitledSince(input.Entitlement, typeId, typeAsAt));
            foreach (var rule in type.Rules.Where(r => r.StartDate <= typeAsAt && typeAsAt <= r.EndDate).OrderBy(r => r.DeductionPriority))
            {
                // A type that is no longer entitled at the period end accrues only its Monthly part-month (E4).
                if (ended && rule.AccrualInterval != AccrualInterval.Monthly)
                {
                    continue;
                }

                var context = new RuleContext(input, type, rule, cycle, joining, eligibleFrom, balances, typeAsAt);
                switch (rule.AccrualInterval)
                {
                    case AccrualInterval.Monthly:
                        lines.AddRange(Monthly(context));
                        break;

                    // Yearly and Once Off grants are not pro-rated on termination (decided 2026-11-06).
                    case AccrualInterval.Yearly:
                        lines.AddRange(Grant(context, cycle.YearContaining(asAt), "Yearly"));
                        break;
                    case AccrualInterval.OnceOff:
                        lines.AddRange(Grant(context, cycle.Containing(asAt), "Once Off"));
                        break;
                    case AccrualInterval.DaysWorked or AccrualInterval.HoursWorked:
                        lines.AddRange(Worked(context));
                        break;
                }
            }
        }

        // Only part-months of ended types and nothing else: still say why nothing else accrued.
        return lines.Count == 0 && !typeDates.Any(t => t.AsAt == asAt) ? [noEntitlement] : lines;
    }

    /// <summary>Completed whole months from <paramref name="from"/> to <paramref name="to"/> (0 when not yet a month).</summary>
    public static int CompletedMonths(DateOnly from, DateOnly to)
    {
        if (to < from)
        {
            return 0;
        }

        var months = ((to.Year - from.Year) * 12) + to.Month - from.Month;
        return from.AddMonths(months) > to ? months - 1 : months;
    }

    private static IEnumerable<AccrualLine> Monthly(RuleContext c)
    {
        var period = c.Input.Period;
        for (var monthEnd = MonthEnd(period.Start); monthEnd <= period.End; monthEnd = MonthEnd(monthEnd.AddDays(1)))
        {
            var monthStart = new DateOnly(monthEnd.Year, monthEnd.Month, 1);
            var key = new AccrualKey(c.Rule.Id, AccrualInterval.Monthly, monthEnd);

            // The month employment ends in accrues only with Pro-rata on Termination: the days employed (§6e).
            var leaving = c.Input.Employee.EndDate < monthEnd;
            var to = leaving ? c.Input.Employee.EndDate!.Value : monthEnd;

            // The month the entitlement ends in (before employment ends) accrues the days entitled, always (E4).
            var lastEntitled = LastEntitled(c.Input.Entitlement, c.Type.Id, monthStart, to);
            var ended = lastEntitled is DateOnly last && last < to;
            if (ended)
            {
                to = lastEntitled!.Value;
                leaving = false;
            }

            if (monthEnd < c.Input.LeaveStartDate || c.Input.Accrued.Contains(key)
                || to < c.Rule.StartDate || to > c.Rule.EndDate
                || lastEntitled is null
                || (leaving && (!c.Rule.ProRataOnTermination || to < monthStart)))
            {
                continue;
            }

            var service = Service(c.Rule.ServiceUnit, c.Joining, to);
            if (!InBand(c.Rule, service))
            {
                continue;
            }

            var from = c.Rule.ProRataAccrual ? Later(Later(monthStart, c.EligibleFrom), c.Input.LeaveStartDate) : monthStart;
            var days = monthEnd.Day;
            var counted = ended
                ? EntitledDays(c.Input.Entitlement, c.Type.Id, Later(Later(monthStart, c.EligibleFrom), c.Input.LeaveStartDate), to)
                : to.DayNumber - from.DayNumber + 1;
            decimal? factor = from > monthStart || leaving || ended ? (decimal)counted / days : null;
            var reason = $"Monthly accrual for {monthEnd.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}"
                + (factor is null ? string.Empty : $", pro-rata {counted} of {days} days")
                + (leaving ? $" (employment ended {Date(to)}, pro-rata on termination)" : string.Empty)
                + (ended ? $" (entitlement ended {Date(to)})" : string.Empty);
            yield return Accrue(c, key, c.Cycle.Containing(ended ? to : monthEnd).Start, service, factor, ProRated(c.Rule, factor), reason);
        }
    }

    /// <summary>A Yearly or Once Off grant for <paramref name="window"/> (a cycle year or a cycle).</summary>
    private static IEnumerable<AccrualLine> Grant(RuleContext c, CycleWindow window, string label)
    {
        var key = new AccrualKey(c.Rule.Id, c.Rule.AccrualInterval, window.Start);
        var takenOn = window.Start < c.Input.LeaveStartDate && c.EligibleFrom <= c.Input.LeaveStartDate;
        if (takenOn || c.Input.Accrued.Contains(key))
        {
            yield break;
        }

        var measured = Later(window.Start, c.EligibleFrom);
        var service = Service(c.Rule.ServiceUnit, c.Joining, measured);
        if (!InBand(c.Rule, service))
        {
            yield break;
        }

        decimal? factor = c.Rule.ProRataAccrual && measured > window.Start ? (decimal)(window.End.DayNumber - measured.DayNumber + 1) / window.Days : null;
        var reason = $"{label} grant for {Date(window.Start)} to {Date(window.End)}"
            + (factor is null ? string.Empty : $", pro-rata {window.End.DayNumber - measured.DayNumber + 1} of {window.Days} days");
        yield return Accrue(c, key, c.Cycle.Containing(window.Start).Start, service, factor, ProRated(c.Rule, factor), reason);
    }

    /// <summary>A Days or Hours Worked accrual for the run's pay period (keyed by its end).</summary>
    private static IEnumerable<AccrualLine> Worked(RuleContext c)
    {
        var rule = c.Rule;
        var end = c.Input.Period.End;
        var key = new AccrualKey(rule.Id, rule.AccrualInterval, end);
        if (end < c.Input.LeaveStartDate || c.Input.Accrued.Contains(key))
        {
            yield break;
        }

        var service = Service(rule.ServiceUnit, c.Joining, c.AsAt);
        if (!InBand(rule, service))
        {
            yield break;
        }

        var hours = rule.AccrualInterval == AccrualInterval.HoursWorked;
        var wanted = hours ? "hours" : "days";
        AccrualLine Skipped(AccrualSkipReason reason, string message) =>
            Skip(c.Input.Employee.EmployeeId, reason, $"{rule.Description}: {message}") with
            { LeaveTypeId = c.Type.Id, LeaveTypeRuleId = rule.Id, Kind = rule.AccrualInterval, KeyDate = end };

        if (rule.SalaryHeads.Count == 0)
        {
            yield return Skipped(AccrualSkipReason.NoSalaryHeads, "the rule has no salary heads counted as worked. Select them on the Leave Type rule.");
            yield break;
        }

        var basis = c.Input.Employee.SalaryBasis;
        if (basis is not (SalaryBasis.RatePerHour or SalaryBasis.RatePerDay))
        {
            yield return Skipped(AccrualSkipReason.NotRateBased,
                $"the employee's salary is {(basis is null ? "not rate-based" : "Captured Value")}, not Rate Per Hour or Rate Per Day, so no {wanted} worked are known.");
            yield break;
        }

        var worked = c.Input.Worked ?? WorkedUnits.None;
        var paid = rule.SalaryHeadIds.Sum(id => worked.UnitsBySalaryHead.GetValueOrDefault(id));
        var paidIn = basis == SalaryBasis.RatePerHour ? "hours" : "days";
        if (paid <= 0m)
        {
            yield return Skipped(AccrualSkipReason.NoUnitsWorked, $"the final run paid no {paidIn} on the rule's salary heads.");
            yield break;
        }

        var units = paid;
        var conversion = string.Empty;
        if (paidIn != wanted)
        {
            if (worked.DailyHours is not > 0m)
            {
                yield return Skipped(AccrualSkipReason.NoDailyHours,
                    $"{Amount(paid)} {paidIn} were paid, but the scheduled hours per day are unknown, so they cannot be counted as {wanted}"
                    + (worked.DailyHoursProblem is null ? "." : $" ({worked.DailyHoursProblem.TrimEnd('.')})."));
                yield break;
            }

            var daily = worked.DailyHours.Value;
            units = Math.Round(hours ? paid * daily : paid / daily, 4, MidpointRounding.AwayFromZero);
            conversion = $" ({Amount(paid)} {paidIn} at {Amount(daily)} scheduled hours a day)";
        }

        // Fractions accrue; nothing below the divisor is carried to the next run (C3).
        var calculated = Math.Round(rule.AccrualAmount * units / rule.AccrualPerUnitsWorked!.Value, 4, MidpointRounding.AwayFromZero);
        var reason = $"{Amount(units)} {wanted} worked{conversion} in the period {Date(c.Input.Period.Start)} to {Date(end)}, "
            + $"{Amount(rule.AccrualAmount)} per {Amount(rule.AccrualPerUnitsWorked.Value)} {wanted}";
        yield return Accrue(c, key, c.Cycle.Containing(c.AsAt).Start, service, null, calculated, reason) with { UnitsWorked = units };
    }

    private static decimal ProRated(LeaveTypeRule rule, decimal? factor) =>
        factor is decimal f ? Math.Round(rule.AccrualAmount * f, 2, MidpointRounding.AwayFromZero) : rule.AccrualAmount;

    private static AccrualLine Accrue(RuleContext c, AccrualKey key, DateOnly cycleStart, int service, decimal? factor, decimal calculated, string reason)
    {
        var rule = c.Rule;

        // B5: the Leave Type value replaces the rules' values and caps the type's total; 0 or blank is no limit.
        var typeCap = c.Type.MaxAccumulation is > 0m ? c.Type.MaxAccumulation : null;
        var cap = typeCap ?? (rule.MaxAccumulation is > 0m ? rule.MaxAccumulation : null);
        var before = typeCap is not null
            ? c.Type.Rules.Sum(r => c.Balances.GetValueOrDefault(r.Id))
            : c.Balances.GetValueOrDefault(rule.Id);
        var posted = cap is decimal limit ? Math.Max(0m, Math.Min(calculated, limit - before)) : calculated;
        posted = Math.Round(posted, 4, MidpointRounding.AwayFromZero);
        c.Balances[rule.Id] = c.Balances.GetValueOrDefault(rule.Id) + posted;

        var message = $"{rule.Description}: {reason}."
            + (posted < calculated ? $" Max Accumulation {Amount(cap!.Value)} (balance {Amount(before)}): {(posted == 0m ? "nothing posted" : $"cut to {Amount(posted)}")}." : string.Empty);
        return new AccrualLine(
            c.Input.Employee.EmployeeId, c.Type.Id, rule.Id, key.Kind, key.KeyDate, c.AsAt, cycleStart,
            posted > 0m ? AccrualOutcome.Posted : AccrualOutcome.Capped, null, message,
            rule.ServiceUnit, service, rule.AccrualAmount, rule.AccrualPerUnitsWorked,
            factor is decimal value ? Math.Round(value, 6, MidpointRounding.AwayFromZero) : null,
            cap, before, calculated, posted);
    }

    private static AccrualLine Skip(int employeeId, AccrualSkipReason reason, string message) =>
        new(employeeId, null, null, null, null, null, null, AccrualOutcome.Skipped, reason, message);

    private static int Service(ServiceUnit unit, DateOnly joining, DateOnly date)
    {
        var months = CompletedMonths(joining, date);
        return unit == ServiceUnit.Years ? months / 12 : months;
    }

    private static bool InBand(LeaveTypeRule rule, int service) =>
        service >= rule.ServiceFrom && (rule.ServiceTo is not int to || service <= to);

    private static bool IsEntitled(IReadOnlyList<EntitlementPeriod> periods, int typeId, DateOnly date) =>
        periods.Any(p => p.LeaveTypeId == typeId && p.StartDate <= date && date <= p.EndDate);

    /// <summary>The last day from <paramref name="from"/> to <paramref name="to"/> the employee is entitled to the Leave Type, or null.</summary>
    private static DateOnly? LastEntitled(IReadOnlyList<EntitlementPeriod> periods, int typeId, DateOnly from, DateOnly to) =>
        periods.Where(p => p.LeaveTypeId == typeId && p.StartDate <= to && p.EndDate >= from)
            .Select(p => (DateOnly?)(p.EndDate < to ? p.EndDate : to))
            .Max();

    /// <summary>The days from <paramref name="from"/> to <paramref name="to"/> the employee is entitled to the Leave Type.</summary>
    private static int EntitledDays(IReadOnlyList<EntitlementPeriod> periods, int typeId, DateOnly from, DateOnly to)
    {
        var days = 0;
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            if (IsEntitled(periods, typeId, day))
            {
                days++;
            }
        }

        return days;
    }

    /// <summary>The start of the unbroken entitlement to the Leave Type that covers <paramref name="date"/>.</summary>
    private static DateOnly EntitledSince(IReadOnlyList<EntitlementPeriod> periods, int typeId, DateOnly date)
    {
        var ofType = periods.Where(p => p.LeaveTypeId == typeId).ToList();
        var start = ofType.Where(p => p.StartDate <= date && date <= p.EndDate).Min(p => p.StartDate);
        while (ofType.Where(p => p.StartDate < start && p.EndDate >= start.AddDays(-1)).Select(p => (DateOnly?)p.StartDate).Min() is DateOnly earlier)
        {
            start = earlier;
        }

        return start;
    }

    private static DateOnly MonthEnd(DateOnly date) => new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Amount(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private sealed record RuleContext(
        AccrualInput Input,
        LeaveType Type,
        LeaveTypeRule Rule,
        LeaveCycle Cycle,
        DateOnly Joining,
        DateOnly EligibleFrom,
        Dictionary<int, decimal> Balances,
        DateOnly AsAt);
}
