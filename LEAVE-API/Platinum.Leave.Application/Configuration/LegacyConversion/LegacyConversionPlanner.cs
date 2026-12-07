using System.Globalization;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Application.Configuration.LegacyConversion;

/// <summary>What the conversion would create from the legacy configuration; nothing is saved.</summary>
public sealed record ConversionPlan(
    DateOnly StartDate,
    IReadOnlyList<PlannedLeaveType> LeaveTypes,
    IReadOnlyList<PlannedScheme> Schemes)
{
    public PlannedLeaveType? LeaveType(int absenceTypeId) => LeaveTypes.FirstOrDefault(type => type.AbsenceTypeId == absenceTypeId);

    public PlannedScheme? Scheme(int legacySchemeId) => Schemes.FirstOrDefault(scheme => scheme.LegacySchemeId == legacySchemeId);
}

/// <summary>
/// One legacy Absence Type. <see cref="CanConvert"/> is false when <see cref="Reasons"/> explain why it cannot become
/// a V2 Leave Type; <see cref="Warnings"/> are things to check after converting.
/// </summary>
public sealed record PlannedLeaveType(
    int AbsenceTypeId,
    string LegacyName,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Warnings,
    LeaveTypeDetails? Details,
    IReadOnlyList<PlannedRule> Rules,
    IReadOnlyList<SkippedRule> SkippedRules)
{
    public bool CanConvert => Reasons.Count == 0 && Details is not null && Rules.Count > 0;
}

/// <summary>A legacy Leave Type (with its detail) that becomes a deduction-priority rule, in deduction order.</summary>
public sealed record PlannedRule(int LegacyLeaveTypeId, LeaveTypeRuleDetails Details, IReadOnlyList<string> Warnings);

/// <summary>A legacy deduction priority that cannot become a rule.</summary>
public sealed record SkippedRule(int? LegacyLeaveTypeId, string Name, string Reason);

/// <summary>One legacy Leave Scheme; its links are converted only for Leave Types that are converted too.</summary>
public sealed record PlannedScheme(
    int LegacySchemeId,
    string LegacyName,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Warnings,
    LeaveSchemeDetails? Details,
    string? ConditionOfService,
    IReadOnlyList<PlannedSchemeLink> Links)
{
    public bool CanConvert => Reasons.Count == 0 && Details is not null;
}

/// <param name="LeaveTypeCanConvert">False when the linked Absence Type cannot be converted, so the link is always dropped.</param>
public sealed record PlannedSchemeLink(int AbsenceTypeId, string Name, bool LeaveTypeCanConvert);

/// <summary>
/// Maps the legacy EMS leave configuration onto V2 Leave Types, rules and Leave Schemes, using the agreed defaults
/// (2026-11-09): every record starts on the Leave Start Date; Working Days when the legacy base is not set; Yes for
/// Yes/No settings that have no legacy value (pro-rata accrual, pro-rata on termination, encash on termination,
/// forfeit, commitment), except Document Required (No) and Include Public Holidays (only allowed for Calendar Days);
/// the legacy payment type is copied and flagged when it is not Full Pay. Items that cannot be converted say why.
/// </summary>
public static class LegacyConversionPlanner
{
    /// <summary>Shown once with the preview: the defaults every converted record gets.</summary>
    public static readonly IReadOnlyList<string> GeneralNotes =
    [
        "Every converted Leave Type, deduction priority and Leave Scheme starts on the Leave Start Date.",
        "Leave Base Type is Working Days unless the legacy Absence Type says Calendar Days; balances are kept in days.",
        "Settings with no legacy value are set to Yes: Pro-rata Accrual and Pro-rata on Termination on every deduction priority. Document Required is No.",
        "Leave Types apply to all genders. Legacy Employee Type and Employee Subtype on schemes are not converted.",
        "Legacy payment types are copied as they are; check every deduction priority marked Half Pay or No Pay.",
    ];

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static ConversionPlan Plan(
        LegacyLeaveConfiguration legacy,
        DateOnly startDate,
        IReadOnlyList<LookupItem> classifications,
        IReadOnlyList<ConditionOfServiceItem> conditionsOfService)
    {
        ArgumentNullException.ThrowIfNull(legacy);
        ArgumentNullException.ThrowIfNull(classifications);
        ArgumentNullException.ThrowIfNull(conditionsOfService);

        var types = new List<PlannedLeaveType>();
        var typeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var absence in legacy.AbsenceTypes.OrderBy(absence => absence.Id))
        {
            var planned = PlanLeaveType(legacy, absence, startDate, classifications);
            if (planned.CanConvert && !typeNames.Add(planned.Details!.Description!))
            {
                planned = planned with { Reasons = [$"Another legacy Absence Type is also called \"{planned.Details.Description}\"; only the first one is converted."] };
            }

            types.Add(planned);
        }

        var byAbsence = types.ToDictionary(type => type.AbsenceTypeId);
        var schemes = new List<PlannedScheme>();
        var schemeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scheme in legacy.Schemes.OrderBy(scheme => scheme.Id))
        {
            var planned = PlanScheme(legacy, scheme, startDate, conditionsOfService, byAbsence);
            if (planned.CanConvert && !schemeNames.Add(planned.Details!.Description!))
            {
                planned = planned with { Reasons = [$"Another legacy Leave Scheme is also called \"{planned.Details.Description}\"; only the first one is converted."] };
            }

            schemes.Add(planned);
        }

        return new ConversionPlan(startDate, types, schemes);
    }

    // ----- Leave Types ---------------------------------------------------------------------------------------------

    private static PlannedLeaveType PlanLeaveType(
        LegacyLeaveConfiguration legacy,
        LegacyAbsenceType absence,
        DateOnly startDate,
        IReadOnlyList<LookupItem> classifications)
    {
        var reasons = new List<string>();
        var warnings = new List<string>();

        var name = Normalize(absence.Name);
        var legacyName = name.Length > 0 ? name : $"Absence Type {absence.Id.ToString(Invariant)}";
        if (name.Length == 0)
        {
            reasons.Add("It has no description.");
        }
        else if (name.Length > ValueRules.DescriptionMaxLength)
        {
            name = name[..ValueRules.DescriptionMaxLength].TrimEnd();
            warnings.Add($"The description was shortened to {ValueRules.DescriptionMaxLength} characters.");
        }

        var typeStart = Later(startDate, absence.StartDate);
        var typeEnd = EndOrNull(absence.EndDate);
        if (typeEnd is DateOnly end && end < typeStart)
        {
            reasons.Add($"It ended on {Format(end)}, before the Leave Start Date ({Format(startDate)}).");
        }

        var classification = classifications.FirstOrDefault(item => item.Id == absence.LeaveClassificationId);
        if (classification is null)
        {
            reasons.Add(absence.LeaveClassificationId is int id
                ? $"Its leave classification ({id.ToString(Invariant)}) does not exist."
                : "It has no leave classification.");
        }
        else if (!classification.Enabled)
        {
            reasons.Add($"Its leave classification {classification.Name} is disabled.");
        }

        var priorities = legacy.Priorities
            .Where(priority => priority.AbsenceTypeId == absence.Id && !EndedBefore(priority.EndDate, typeStart))
            .OrderBy(priority => priority.DeductionOrder ?? int.MaxValue)
            .ThenBy(priority => priority.Id)
            .ToList();
        if (priorities.Count == 0 && reasons.Count == 0)
        {
            reasons.Add("It has no deduction priorities (legacy leave types) in the legacy system.");
        }

        if (reasons.Count > 0)
        {
            return new PlannedLeaveType(absence.Id, legacyName, reasons, warnings, null, [], []);
        }

        var candidates = new List<(LegacyLeaveType Header, LeaveTypeRuleDetails Details, List<string> Warnings)>();
        var skipped = new List<SkippedRule>();
        foreach (var priority in priorities)
        {
            PlanRule(legacy, priority, typeStart, typeEnd, candidates, skipped);
        }

        if (candidates.Count == 0)
        {
            return new PlannedLeaveType(absence.Id, legacyName,
                ["None of its deduction priorities can be converted."], warnings, null, [], skipped);
        }

        var details = TypeDetails(absence, name, classification!.Id, typeStart, typeEnd, [.. candidates.Select(c => c.Header)], warnings, reasons);
        if (reasons.Count > 0)
        {
            return new PlannedLeaveType(absence.Id, legacyName, reasons, warnings, null, [], skipped);
        }

        var headerErrors = details.Validate();
        if (headerErrors.Count > 0)
        {
            return new PlannedLeaveType(absence.Id, legacyName, [.. headerErrors.Select(error => error.Message)], warnings, null, [], skipped);
        }

        // Check every rule against the Leave Type exactly as the Leave Type page would, adding them in deduction order.
        var probe = LeaveType.Create(details, userId: 1, DateTime.UnixEpoch);
        var rules = new List<PlannedRule>();
        foreach (var (header, ruleDetails, ruleWarnings) in candidates)
        {
            var unique = UniqueRuleDescription(ruleDetails, probe);
            if (unique != ruleDetails.Description)
            {
                ruleWarnings.Add($"Renamed to \"{unique}\" because another deduction priority has the same description.");
            }

            var candidate = ruleDetails with { Description = unique };
            var errors = candidate.Validate().Concat(probe.ValidateRule(candidate, existing: null)).ToList();
            if (errors.Count > 0)
            {
                skipped.Add(new SkippedRule(header.Id, RuleName(header), string.Join(" ", errors.Select(error => error.Message))));
                continue;
            }

            probe.AddRule(candidate, userId: 1, DateTime.UnixEpoch);
            rules.Add(new PlannedRule(header.Id, candidate, ruleWarnings));
        }

        if (rules.Count == 0)
        {
            return new PlannedLeaveType(absence.Id, legacyName,
                ["None of its deduction priorities can be converted."], warnings, null, [], skipped);
        }

        foreach (var rule in skipped)
        {
            warnings.Add($"Deduction priority \"{rule.Name}\" is not converted: {rule.Reason}");
        }

        return new PlannedLeaveType(absence.Id, legacyName, [], warnings, details, rules, skipped);
    }

    private static LeaveTypeDetails TypeDetails(
        LegacyAbsenceType absence,
        string name,
        int classificationId,
        DateOnly typeStart,
        DateOnly? typeEnd,
        IReadOnlyList<LegacyLeaveType> headers,
        List<string> warnings,
        List<string> reasons)
    {
        var first = headers[0];

        var baseType = absence.LeaveBase == (int)LeaveBaseType.CalendarDays ? LeaveBaseType.CalendarDays : LeaveBaseType.WorkingDays;

        CycleStartBasis basis;
        if (first.CycleStartBasis is int code && Enum.IsDefined((CycleStartBasis)code))
        {
            basis = (CycleStartBasis)code;
        }
        else
        {
            basis = CycleStartBasis.EmployeeStartDate;
            warnings.Add("The legacy cycle start is not set; Employee Start Date is used.");
        }

        DateOnly? cycleStartDate = null;
        if (basis == CycleStartBasis.FixedDate)
        {
            if (first.CycleStartDate is DateOnly fixedDate)
            {
                cycleStartDate = fixedDate;
            }
            else
            {
                reasons.Add("Its legacy cycle starts on a fixed date, but no cycle start date is set.");
            }
        }

        var length = first.CycleLengthMonths is > 0 and <= short.MaxValue ? first.CycleLengthMonths.Value : 12;
        if (length != first.CycleLengthMonths)
        {
            warnings.Add("The legacy cycle length is not set; 12 months is used.");
        }

        if (basis == CycleStartBasis.CalendarYear && length != 12)
        {
            warnings.Add($"A calendar-year cycle is 12 months; the legacy cycle length of {length.ToString(Invariant)} months is not used.");
            length = 12;
        }

        if (headers.Any(header => header.CycleStartBasis != first.CycleStartBasis || header.CycleLengthMonths != first.CycleLengthMonths))
        {
            warnings.Add($"Its legacy deduction priorities have different leave cycles; the cycle of \"{RuleName(first)}\" is used.");
        }

        var allowNegative = headers.Any(header => header.NegativeBalanceAllowed == true);
        decimal? negativeLimit = allowNegative && headers.Max(header => header.NegativeBalanceLimit ?? 0) is > 0 and var limit ? limit : null;

        var encashing = headers.FirstOrDefault(header => header.AllowEncashment == true);
        decimal? minEncashment = encashing?.MinEncashment is > 0 ? encashing.MinEncashment : null;
        decimal? maxEncashment = encashing?.MaxEncashment is > 0 ? encashing.MaxEncashment : null;
        if (minEncashment is decimal min && maxEncashment is decimal max && min > max)
        {
            warnings.Add("The legacy minimum encashment is more than the maximum; both limits are left blank.");
            minEncashment = maxEncashment = null;
        }

        if (encashing is null && headers.Any(header => header.MinEncashment is > 0 || header.MaxEncashment is > 0))
        {
            warnings.Add("Legacy encashment limits are not converted because encashment is not allowed.");
        }

        bool encashOnTermination;
        if (headers.All(header => header.EncashOnTermination is null))
        {
            encashOnTermination = true;
            warnings.Add("Encash on Termination has no legacy value; it is set to Yes.");
        }
        else
        {
            encashOnTermination = headers.Any(header => header.EncashOnTermination == true);
        }

        var payslip = headers.Any(header => header.BalanceOnPayslip == true);
        if (payslip && !LeaveClassifications.IsAnnualLeave(classificationId))
        {
            payslip = false;
            warnings.Add("Display Balance on Payslip is only available for Annual Leave, so it is not converted.");
        }

        return new LeaveTypeDetails(
            Description: name,
            LeaveClassificationId: classificationId,
            LeaveBaseType: baseType,
            IncludePublicHolidays: baseType == LeaveBaseType.CalendarDays,
            BalanceUnit: BalanceUnit.Days,
            ApplicableGenderId: null,
            CycleStartBasis: basis,
            CycleStartDate: cycleStartDate,
            CycleLengthMonths: length,
            MaxAccumulation: null,
            DisplayBalanceOnPayslip: payslip,
            DocumentRequired: false,
            DocumentRequiredAfterDays: null,
            DocumentRequiredAfterOccurrences: null,
            DocumentOccurrencePeriodWeeks: null,
            AllowNegativeBalance: allowNegative,
            NegativeBalanceLimit: negativeLimit,
            AllowEncashment: encashing is not null,
            MinEncashment: minEncashment,
            MaxEncashment: maxEncashment,
            EncashOnTermination: encashOnTermination,
            StartDate: typeStart,
            EndDate: typeEnd);
    }

    // ----- Rules ---------------------------------------------------------------------------------------------------

    private static void PlanRule(
        LegacyLeaveConfiguration legacy,
        LegacyAbsencePriority priority,
        DateOnly typeStart,
        DateOnly? typeEnd,
        List<(LegacyLeaveType Header, LeaveTypeRuleDetails Details, List<string> Warnings)> candidates,
        List<SkippedRule> skipped)
    {
        var header = legacy.LeaveTypes.FirstOrDefault(type => type.Id == priority.LeaveTypeId);
        if (header is null)
        {
            var id = priority.LeaveTypeId ?? 0;
            skipped.Add(new SkippedRule(priority.LeaveTypeId, $"Legacy leave type {id.ToString(Invariant)}",
                $"It points to legacy leave type {id.ToString(Invariant)}, which does not exist."));
            return;
        }

        var name = RuleName(header);
        if (header.Enabled == false)
        {
            skipped.Add(new SkippedRule(header.Id, name, "It is disabled in the legacy system."));
            return;
        }

        if (EndedBefore(header.EndDate, typeStart))
        {
            skipped.Add(new SkippedRule(header.Id, name, $"It ended on {Format(header.EndDate!.Value)}."));
            return;
        }

        var details = legacy.Details
            .Where(detail => detail.LeaveTypeId == header.Id && detail.Enabled != false && !EndedBefore(detail.EndDate, typeStart))
            .ToList();
        if (details.Count == 0)
        {
            skipped.Add(new SkippedRule(header.Id, name, "It has no accrual details in the legacy system."));
            return;
        }

        var warnings = new List<string>();
        // The detail in force on the start date, otherwise the first one that starts later.
        var detail = details
            .OrderBy(item => (item.StartDate ?? DateOnly.MinValue) <= typeStart ? 0 : 1)
            .ThenByDescending(item => (item.StartDate ?? DateOnly.MinValue) <= typeStart ? item.StartDate ?? DateOnly.MinValue : DateOnly.MinValue)
            .ThenBy(item => item.StartDate ?? DateOnly.MinValue)
            .ThenBy(item => item.SequenceNo ?? int.MaxValue)
            .First();
        if (details.Count > 1)
        {
            warnings.Add("It has several legacy accrual details; the one in force on the Leave Start Date is used.");
        }

        AccrualInterval interval;
        switch (detail.AccrualInterval)
        {
            case 1: interval = AccrualInterval.OnceOff; break;
            case 2: interval = AccrualInterval.Yearly; break;
            case 3: interval = AccrualInterval.Monthly; break;
            case 4:
                skipped.Add(new SkippedRule(header.Id, name,
                    "It accrues per days worked, which needs the salary heads counted as worked. Add this deduction priority on the Leave Type page."));
                return;
            default:
                skipped.Add(new SkippedRule(header.Id, name, "It has no accrual interval in the legacy system."));
                return;
        }

        if (detail.AccrualDays is not decimal accrual)
        {
            skipped.Add(new SkippedRule(header.Id, name, "It has no accrual amount in the legacy system."));
            return;
        }

        ServiceUnit unit;
        if (detail.PeriodIndicator is 1 or 2)
        {
            unit = (ServiceUnit)detail.PeriodIndicator.Value;
        }
        else
        {
            unit = ServiceUnit.Months;
            warnings.Add("The legacy service period unit is not set; months are used.");
        }

        var serviceFrom = Math.Clamp(detail.PeriodStart ?? 0, 0, short.MaxValue);
        int? serviceTo = detail.PeriodEnd is int periodEnd and < 999 ? periodEnd : null; // 999 and 9999 mean "no end"
        if (serviceTo < serviceFrom)
        {
            warnings.Add("The legacy service period ends before it starts; the end is left open.");
            serviceTo = null;
        }

        var forfeit = detail.Forfeit ?? true;
        bool? allowCarryForward = false;
        int? carryForwardDays = null;
        if (detail.ExtensionDays is > 0 and var extension)
        {
            if (forfeit)
            {
                allowCarryForward = true;
                carryForwardDays = Math.Min(extension, short.MaxValue);
            }
            else
            {
                warnings.Add($"The legacy extension of {extension.ToString(Invariant)} days is not converted because unused leave is not forfeited.");
            }
        }

        PaymentType payment;
        if (detail.LeavePayout is int payout && Enum.IsDefined((PaymentType)payout))
        {
            payment = (PaymentType)payout;
            if (payment != PaymentType.FullPay)
            {
                warnings.Add($"The legacy payment type is {(payment == PaymentType.HalfPay ? "Half Pay" : "No Pay")}; check it.");
            }
        }
        else
        {
            payment = PaymentType.FullPay;
            warnings.Add("The legacy payment type is not set; Full Pay is used.");
        }

        if (detail.CompulsoryDays is > 0 and var compulsory)
        {
            warnings.Add($"Legacy compulsory days ({compulsory.ToString(Invariant)}) are not used in Platinum Leave and are not converted.");
        }

        if (detail.AdditionalLeave is > 0 and var additional)
        {
            var balance = detail.BalanceForAdditionalLeave ?? 0;
            warnings.Add($"The legacy extra leave ({additional.ToString(Invariant)} days when the balance is {balance.ToString(Invariant)} days at the cycle end) is not supported and is not converted.");
        }

        var ruleStart = Later(Later(Later(typeStart, priority.StartDate), header.StartDate), detail.StartDate);
        var ruleEnd = Earliest(typeEnd, EndOrNull(priority.EndDate), EndOrNull(header.EndDate), EndOrNull(detail.EndDate));
        if (ruleEnd is DateOnly end && end < ruleStart)
        {
            skipped.Add(new SkippedRule(header.Id, name, $"It ends on {Format(end)}, before it would start."));
            return;
        }

        var description = name.Length > ValueRules.DescriptionMaxLength ? name[..ValueRules.DescriptionMaxLength].TrimEnd() : name;
        candidates.Add((header, new LeaveTypeRuleDetails(
            Description: description,
            ServiceFrom: serviceFrom,
            ServiceTo: serviceTo,
            ServiceUnit: unit,
            AccrualInterval: interval,
            AccrualAmount: accrual,
            AccrualPerUnitsWorked: null,
            MaxAccumulation: detail.MaxAccumulation is > 0 ? detail.MaxAccumulation : null,
            ProRataAccrual: true,
            ProRataOnTermination: true,
            AllowCarryForward: allowCarryForward,
            MaxCarryForward: null,
            CarryForwardExpiryDays: carryForwardDays,
            CarryForwardBalanceThreshold: null,
            ForfeitUnusedLeave: forfeit,
            PaymentType: payment,
            Commitment: detail.Commitment ?? true,
            StartDate: ruleStart,
            EndDate: ruleEnd), warnings));
    }

    private static string UniqueRuleDescription(LeaveTypeRuleDetails details, LeaveType probe)
    {
        var description = details.Description!;
        var taken = probe.Rules.Select(rule => rule.Description).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(description))
        {
            return description;
        }

        for (var number = 2; ; number++)
        {
            var suffix = $" ({number.ToString(Invariant)})";
            var candidate = description.Length + suffix.Length > ValueRules.DescriptionMaxLength
                ? description[..(ValueRules.DescriptionMaxLength - suffix.Length)].TrimEnd() + suffix
                : description + suffix;
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    // ----- Schemes -------------------------------------------------------------------------------------------------

    private static PlannedScheme PlanScheme(
        LegacyLeaveConfiguration legacy,
        LegacyLeaveScheme scheme,
        DateOnly startDate,
        IReadOnlyList<ConditionOfServiceItem> conditionsOfService,
        Dictionary<int, PlannedLeaveType> types)
    {
        var reasons = new List<string>();
        var warnings = new List<string>();

        var name = Normalize(scheme.Name);
        var legacyName = name.Length > 0 ? name : $"Leave Scheme {scheme.Id.ToString(Invariant)}";
        if (name.Length == 0)
        {
            reasons.Add("It has no description.");
        }
        else if (name.Length > LeaveSchemeDetails.DescriptionMaxLength)
        {
            name = name[..LeaveSchemeDetails.DescriptionMaxLength].TrimEnd();
            warnings.Add($"The description was shortened to {LeaveSchemeDetails.DescriptionMaxLength} characters.");
        }

        if (scheme.Enabled == false)
        {
            reasons.Add("It is disabled in the legacy system.");
        }

        var schemeStart = Later(startDate, scheme.StartDate);
        var schemeEnd = EndOrNull(scheme.EndDate);
        if (schemeEnd is DateOnly end && end < schemeStart)
        {
            reasons.Add($"It ended on {Format(end)}, before the Leave Start Date ({Format(startDate)}).");
        }

        var condition = conditionsOfService.FirstOrDefault(item => item.Id == scheme.ConditionOfServiceId);
        if (condition is null)
        {
            reasons.Add(scheme.ConditionOfServiceId is int id and > 0
                ? $"Its Condition of Service ({id.ToString(Invariant)}) does not exist."
                : "It has no Condition of Service.");
        }
        else if (!condition.Enabled)
        {
            reasons.Add($"Its Condition of Service {condition.Name} is disabled.");
        }

        var links = legacy.SchemeLinks
            .Where(link => link.SchemeId == scheme.Id && link.Enabled != false && link.AbsenceTypeId is not null)
            .Select(link => link.AbsenceTypeId!.Value)
            .Distinct()
            .Select(absenceId => types.TryGetValue(absenceId, out var type)
                ? new PlannedSchemeLink(absenceId, type.Details?.Description ?? type.LegacyName, type.CanConvert)
                : new PlannedSchemeLink(absenceId, $"Absence Type {absenceId.ToString(Invariant)}", false))
            .OrderBy(link => link.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (links.Count == 0)
        {
            warnings.Add("It has no enabled Leave Types in the legacy system.");
        }

        var details = reasons.Count == 0 ? new LeaveSchemeDetails(name, condition!.Id, schemeStart, schemeEnd) : null;
        if (details is not null)
        {
            var errors = details.Validate();
            if (errors.Count > 0)
            {
                reasons.AddRange(errors.Select(error => error.Message));
                details = null;
            }
        }

        return new PlannedScheme(scheme.Id, legacyName, reasons, warnings, details, condition?.Name, links);
    }

    // ----- Helpers -------------------------------------------------------------------------------------------------

    /// <summary>The V2 rule description a legacy Leave Type converts to (before shortening or de-duplication).</summary>
    public static string RuleName(LegacyLeaveType header)
    {
        var name = Normalize(header.Description);
        if (name.Length == 0)
        {
            name = Normalize(header.ShortName);
        }

        return name.Length > 0 ? name : $"Legacy leave type {header.Id.ToString(Invariant)}";
    }

    /// <summary>Trimmed, with runs of whitespace collapsed to one space ("Special Leave  Court" → "Special Leave Court").</summary>
    public static string Normalize(string? value) =>
        string.Join(' ', (value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>EMS stores open-ended dates as 9999-12-31; null also means open.</summary>
    private static DateOnly? EndOrNull(DateOnly? end) => end is DateOnly date && date.Year < 9999 ? date : null;

    private static bool EndedBefore(DateOnly? end, DateOnly date) => EndOrNull(end) is DateOnly value && value < date;

    private static DateOnly Later(DateOnly date, DateOnly? other) => other is DateOnly value && value > date ? value : date;

    private static DateOnly? Earliest(params DateOnly?[] dates)
    {
        var known = dates.Where(date => date is not null).Select(date => date!.Value).ToList();
        return known.Count == 0 ? null : known.Min();
    }

    private static string Format(DateOnly date) => date.ToString("dd/MM/yyyy", Invariant);
}
