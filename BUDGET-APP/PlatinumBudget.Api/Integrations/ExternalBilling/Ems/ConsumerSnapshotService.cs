using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

public sealed class CategoryEntry
{
    public required int SortKey { get; init; }
    public required ConsumerCategoryDto Dto { get; init; }
    public required CategoryClassificationDto Classification { get; init; }
    public required string SourceUpdatedAt { get; init; }
    public required IReadOnlyList<ServiceEntry> Services { get; init; }
}

public sealed class ServiceEntry
{
    public required int SortKey { get; init; }
    public required int ServiceTypeId { get; init; }
    public required ConsumerServiceDto Dto { get; init; }
    public decimal? Total { get; init; }
}

/// <summary>
/// An immutable, in-memory aggregate for one municipality/year/reference period. Pagination and summaries
/// read from the same snapshot so pages never mix data from different moments (spec §3).
/// Held in process memory only and discarded after the retention window; nothing is persisted.
/// </summary>
public sealed class ConsumerSnapshot
{
    public required string SnapshotId { get; init; }
    public required string MunicipalityCode { get; init; }
    public required string FinancialYear { get; init; }
    public required DateTimeOffset AsOf { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public required DateOnly? ReferenceStart { get; init; }
    public required DateOnly? ReferenceEnd { get; init; }
    public required int BillingPeriodCount { get; init; }
    public required IReadOnlyList<CategoryEntry> Categories { get; init; }
    public required int DistinctConsumerCount { get; init; }
    public required string ScopeKey { get; init; }
}

public sealed class ConsumerSnapshotService(
    EmsConsumerRepository repository,
    IOptions<ConsumerDataOptions> options,
    IOptions<Dictionary<string, MunicipalityOptions>> municipalities,
    TimeProvider clock,
    ILogger<ConsumerSnapshotService> logger)
{
    public const string CalculationVersion = "consumer-aggregates-1.0";
    public const string MembershipPolicy = "exclusive";
    public static readonly string[] ConsumerTypes = ["Household", "Business", "Industrial", "NGO"];

    private readonly ConcurrentDictionary<string, ConsumerSnapshot> Snapshots = new();
    private readonly ConcurrentDictionary<string, string> CurrentByScope = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> BuildLocks = new();

    private readonly ConsumerDataOptions _opt = options.Value;

    public async Task<ConsumerSnapshot> GetOrCreateCurrentAsync(string municipalityCode, string financialYear,
        DateOnly? refStart, DateOnly? refEnd, CancellationToken ct)
    {
        if (refStart is not null && refEnd is not null && refEnd <= refStart)
            throw ApiProblemException.BadRequest("INVALID_REFERENCE_PERIOD", "referencePeriodEnd must be after referencePeriodStart.");
        if ((refStart is null) != (refEnd is null))
            throw ApiProblemException.BadRequest("INVALID_REFERENCE_PERIOD", "Supply both referencePeriodStart and referencePeriodEnd, or neither.");

        var scope = $"{municipalityCode}|{financialYear}|{Fmt.Date(refStart)}|{Fmt.Date(refEnd)}";
        var now = clock.GetUtcNow();
        Purge(now);

        if (TryCurrent(scope, now, out var existing)) return existing;

        var gate = BuildLocks.GetOrAdd(scope, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (TryCurrent(scope, clock.GetUtcNow(), out existing)) return existing;
            var built = await BuildAsync(municipalityCode, financialYear, refStart, refEnd, scope, ct);
            Snapshots[built.SnapshotId] = built;
            CurrentByScope[scope] = built.SnapshotId;
            return built;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Resolves a snapshot supplied by the caller. Unknown or aged-out IDs return 410 so callers restart pagination.</summary>
    public ConsumerSnapshot Get(string? snapshotId, string municipalityCode, string financialYear)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
            throw ApiProblemException.BadRequest("SNAPSHOT_REQUIRED",
                "snapshotId is required. Obtain one from /consumer-snapshots/current.", new FieldError("snapshotId", "Required."));

        var now = clock.GetUtcNow();
        if (!Snapshots.TryGetValue(snapshotId, out var s) || s.ExpiresAt <= now)
            throw ApiProblemException.SnapshotExpired(snapshotId);

        if (!string.Equals(s.MunicipalityCode, municipalityCode, StringComparison.OrdinalIgnoreCase) || s.FinancialYear != financialYear)
            throw ApiProblemException.BadRequest("SNAPSHOT_SCOPE_MISMATCH",
                $"Snapshot '{snapshotId}' belongs to {s.MunicipalityCode} {s.FinancialYear}, not {municipalityCode} {financialYear}.");
        return s;
    }

    public SourceVersionsDto SourceVersions(string municipalityCode) =>
        new("Platinum EMS", municipalities.Value.TryGetValue(municipalityCode, out var m) ? m.Name : municipalityCode,
            "Const_NTPropertyCategory (unit partition, then unit)", CalculationVersion);

    public (string Code, string Name, string? Unit, bool Metered) DescribeService(int serviceTypeId, string? description)
    {
        _opt.ServiceMappings.TryGetValue(serviceTypeId.ToString(), out var map);
        return (map?.Code is { Length: > 0 } c ? c : $"ST-{serviceTypeId}",
                map?.Name ?? description?.Trim() ?? $"Service type {serviceTypeId}",
                map?.MeasurementUnit,
                map?.MeasurementUnit is not null);
    }

    private bool TryCurrent(string scope, DateTimeOffset now, out ConsumerSnapshot snapshot)
    {
        if (CurrentByScope.TryGetValue(scope, out var id) && Snapshots.TryGetValue(id, out var s)
            && now - s.AsOf < TimeSpan.FromMinutes(_opt.SnapshotRefreshMinutes) && s.ExpiresAt > now)
        {
            snapshot = s;
            return true;
        }
        snapshot = null!;
        return false;
    }

    private void Purge(DateTimeOffset now)
    {
        foreach (var (id, s) in Snapshots)
            if (s.ExpiresAt <= now) Snapshots.TryRemove(id, out _);
    }

    private async Task<ConsumerSnapshot> BuildAsync(string municipalityCode, string financialYear,
        DateOnly? refStart, DateOnly? refEnd, string scope, CancellationToken ct)
    {
        var startYear = Fmt.ParseFinancialYear(financialYear);
        var fyStart = new DateOnly(startYear, 7, 1);   // SA municipal financial year: 1 July - 30 June
        var fyEnd = fyStart.AddYears(1);

        var periods = await repository.GetPeriodsAsync(municipalityCode, startYear, ct);
        if (periods.Count == 0)
            throw ApiProblemException.NotFound("FINANCIAL_YEAR_NOT_FOUND",
                $"No billing periods exist for {financialYear} in {municipalityCode}.");

        if (refStart is not null && (refStart < fyStart || refEnd > fyEnd))
            throw ApiProblemException.BadRequest("REFERENCE_PERIOD_OUTSIDE_YEAR",
                $"The reference period must fall within {financialYear} ({Fmt.Date(fyStart)} to {Fmt.Date(fyEnd)}).");

        var dated = periods
            .Where(p => p.PeriodInFinancialYear is >= 1 and <= 12)
            .Select(p => (Row: p, Month: fyStart.AddMonths(p.PeriodInFinancialYear!.Value - 1)))
            .ToList();

        // Default reference period = every month-end-processed billing period of the year.
        var selected = refStart is null
            ? dated.Where(d => d.Row.MonthEndProcessed).ToList()
            : dated.Where(d => d.Month >= refStart && d.Month < refEnd).ToList();

        DateOnly? referenceStart = refStart ?? (selected.Count > 0 ? selected.Min(d => d.Month) : null);
        DateOnly? referenceEnd = refEnd ?? (selected.Count > 0 ? selected.Max(d => d.Month).AddMonths(1) : null);
        var membershipStart = referenceStart ?? fyStart;
        var membershipEnd = referenceEnd ?? fyEnd;

        var started = clock.GetTimestamp();
        var data = await repository.LoadSnapshotAsync(municipalityCode,
            selected.Select(d => d.Row.PeriodId).Distinct().ToList(), membershipStart, membershipEnd, ct);
        logger.LogInformation("Built consumer snapshot for {Municipality} {Year} in {Elapsed} ({Categories} categories)",
            municipalityCode, financialYear, clock.GetElapsedTime(started), data.Categories.Count);

        var asOf = clock.GetUtcNow();
        var asOfText = Fmt.Timestamp(asOf);
        var serviceNames = data.ServiceTypes.ToDictionary(s => s.ServiceTypeId, s => s.Description);
        var consumption = data.Consumption.ToDictionary(c => (c.NtpcId, c.ServiceTypeId));

        var categories = new List<CategoryEntry>();
        foreach (var row in data.Categories)
        {
            var services = data.Memberships
                .Where(m => m.NtpcId == row.NtpcId && m.ConsumerCount > 0)
                .OrderBy(m => m.ServiceTypeId)
                .Select(m => BuildService(row, m, consumption.GetValueOrDefault((row.NtpcId, m.ServiceTypeId)),
                    serviceNames.GetValueOrDefault(m.ServiceTypeId), referenceStart, referenceEnd, membershipStart, membershipEnd, asOfText))
                .ToList();
            categories.Add(BuildCategory(row, services, asOfText));
        }

        categories.Sort((a, b) => a.SortKey.CompareTo(b.SortKey));

        var snapshotId = $"{municipalityCode.ToLowerInvariant()}-{financialYear.Replace('/', '-')}-{asOf:yyyyMMddHHmmss}-{Fmt.ShortHash(scope + asOfText)}";
        return new ConsumerSnapshot
        {
            SnapshotId = snapshotId,
            MunicipalityCode = municipalityCode,
            FinancialYear = financialYear,
            AsOf = asOf,
            ExpiresAt = asOf.AddMinutes(_opt.SnapshotRetentionMinutes),
            ReferenceStart = referenceStart,
            ReferenceEnd = referenceEnd,
            BillingPeriodCount = selected.Count,
            Categories = categories,
            DistinctConsumerCount = data.DistinctConsumerCount,
            ScopeKey = scope,
        };
    }

    private ServiceEntry BuildService(CategoryRow cat, MembershipRow m, ConsumptionRow? c, string? serviceDesc,
        DateOnly? refStart, DateOnly? refEnd, DateOnly effectiveFrom, DateOnly effectiveTo, string asOf)
    {
        var categoryId = CategoryId(cat.NtpcId);
        var (code, name, unit, _) = DescribeService(m.ServiceTypeId, serviceDesc);
        var mapped = _opt.ServiceMappings.ContainsKey(m.ServiceTypeId.ToString());
        var observations = c?.Observations ?? 0;

        decimal? total = null, avg = null;
        string quality;
        if (!mapped)
            quality = "unitNotMapped";          // unit unknown: never present a number that could mix kL and kWh
        else if (unit is null)
            quality = "notApplicable";          // unmetered service (refuse, sundry, rates)
        else if (observations == 0)
            quality = "noObservations";         // missing observations are not measured zero
        else
        {
            total = c!.Total;
            avg = c.Total / observations;
            quality = _opt.EstimatedReadingStatusIds.Length == 0 ? "unclassified"
                : c.EstimatedObservations == 0 ? "measured"
                : c.EstimatedObservations == observations ? "estimated"
                : "mixed";
        }

        var dto = new ConsumerServiceDto(
            ConsumerServiceId: $"{categoryId}:{ServiceId(m.ServiceTypeId)}",
            ConsumerCategoryId: categoryId,
            ServiceCategoryId: ServiceId(m.ServiceTypeId),
            ServiceCode: code,
            ServiceCategoryName: name,
            ConsumerCount: m.ConsumerCount,
            CountingUnit: _opt.CountingUnit,
            IsActive: true,
            AvgConsumption: Fmt.Quantity(avg),
            MeasurementUnit: unit,
            ConsumptionPeriod: "monthly",
            ReferencePeriodStart: Fmt.Date(refStart),
            ReferencePeriodEnd: Fmt.Date(refEnd),
            TotalConsumption: Fmt.Quantity(total),
            ObservationCount: quality is "notApplicable" or "unitNotMapped" ? 0 : observations,
            AverageDenominator: "accountMonths",
            DataQuality: quality,
            EffectiveFrom: Fmt.Date(effectiveFrom)!,
            EffectiveTo: Fmt.Date(effectiveTo),
            UpdatedAt: asOf,
            RecordVersion: string.Empty);
        dto = dto with { RecordVersion = Version(dto with { UpdatedAt = string.Empty }) };
        return new ServiceEntry { SortKey = m.ServiceTypeId, ServiceTypeId = m.ServiceTypeId, Dto = dto, Total = total };
    }

    private CategoryEntry BuildCategory(CategoryRow row, IReadOnlyList<ServiceEntry> services, string asOf)
    {
        var key = row.NtpcId?.ToString() ?? "unclassified";
        _opt.CategoryOverrides.TryGetValue(key, out var ov);
        var description = row.Description?.Trim();
        var (type, mapping) = ResolveType(key, description, row.NtpcId is null);

        var flagReasons = new List<string>();
        if (row.NtpcId is null) flagReasons.Add("Accounts without a valid NT property category.");
        if (mapping == "inferred") flagReasons.Add($"Consumer type '{type}' was inferred from the description; confirm it in ConsumerTypeMap.");
        if (mapping == "unmapped") flagReasons.Add("No consumer type mapping configured for this NT property category.");

        // Category-level consumption only when exactly one metered service makes it meaningful (spec §5).
        var metered = services.Where(s => s.Dto.MeasurementUnit is not null && s.Dto.AvgConsumption is not null).ToList();
        var single = metered.Count == 1 ? metered[0] : null;

        var dto = new ConsumerCategoryDto(
            ConsumerCategoryId: CategoryId(row.NtpcId),
            Code: ov?.Code ?? (row.NtpcId is null ? "UNCLASSIFIED" : $"NTPC-{row.NtpcId}"),
            Name: ov?.Name ?? description ?? "Unclassified accounts",
            Type: type,
            ConsumerCount: row.ConsumerCount,
            CountingUnit: _opt.CountingUnit,
            MembershipPolicy: MembershipPolicy,
            PropertyValueMin: ov?.PropertyValueMin,
            PropertyValueMax: ov?.PropertyValueMax,
            PropertyValueBasis: ov?.PropertyValueBasis ?? (ov?.PropertyValueMin is not null || ov?.PropertyValueMax is not null ? "marketValue" : null),
            GeographicAreaCode: ov?.GeographicAreaCode ?? "MUNICIPALITY",
            GeographicArea: ov?.GeographicArea ?? "Municipality-wide",
            IsActive: row.Enabled,
            IsFlagged: flagReasons.Count > 0,
            FlagReason: flagReasons.Count > 0 ? string.Join(" ", flagReasons) : null,
            ServiceCount: services.Count,
            AvgMonthlyConsumption: single?.Dto.AvgConsumption,
            ConsumptionServiceCategoryId: single?.Dto.ServiceCategoryId,
            ConsumptionUnit: single?.Dto.MeasurementUnit,
            UpdatedAt: asOf,
            RecordVersion: string.Empty);
        dto = dto with { RecordVersion = Version(dto with { UpdatedAt = string.Empty }) };

        return new CategoryEntry
        {
            SortKey = row.NtpcId ?? int.MaxValue,
            Dto = dto,
            Classification = new CategoryClassificationDto("ntPropertyCategory", "dbo.Const_NTPropertyCategory",
                row.NtpcId?.ToString(), description, row.Enabled, mapping),
            // EMS stores SAST (UTC+2, no daylight saving) local times.
            SourceUpdatedAt = row.SourceModified is { } m ? Fmt.Timestamp(new DateTimeOffset(DateTime.SpecifyKind(m, DateTimeKind.Unspecified), TimeSpan.FromHours(2))) : asOf,
            Services = services,
        };
    }

    private (string? Type, string Mapping) ResolveType(string key, string? description, bool unclassified)
    {
        if (_opt.ConsumerTypeMap.TryGetValue(key, out var configured))
        {
            var match = ConsumerTypes.FirstOrDefault(t => t.Equals(configured, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                throw new InvalidOperationException($"ConsumerTypeMap['{key}'] = '{configured}' is not one of {string.Join(", ", ConsumerTypes)}.");
            return (match, "configured");
        }
        if (unclassified || string.IsNullOrWhiteSpace(description)) return (null, "unmapped");

        var d = description.ToLowerInvariant();
        string? inferred =
            d.Contains("resid") || d.Contains("household") || d.Contains("indigent") ? "Household" :
            d.Contains("industr") ? "Industrial" :
            d.Contains("business") || d.Contains("commerc") ? "Business" :
            d.Contains("public benefit") || d.Contains("pbo") || d.Contains("ngo") || d.Contains("worship") ? "NGO" :
            null;
        return inferred is null ? (null, "unmapped") : (inferred, "inferred");
    }

    public static string CategoryId(int? ntpcId) => ntpcId is null ? "ntpc-unclassified" : $"ntpc-{ntpcId}";
    public static string ServiceId(int serviceTypeId) => $"svc-{serviceTypeId}";

    public static bool TryParseServiceId(string? id, out int serviceTypeId)
    {
        serviceTypeId = 0;
        return id is not null && id.StartsWith("svc-", StringComparison.Ordinal) && int.TryParse(id.AsSpan(4), out serviceTypeId);
    }

    private static string Version<T>(T dto) => Fmt.ShortHash(JsonSerializer.Serialize(dto));
}
