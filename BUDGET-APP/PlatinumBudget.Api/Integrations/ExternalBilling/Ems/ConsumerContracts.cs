namespace PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

// Wire contract for consumer-data-categories-external-api-spec.md.
// Serialised camelCase. Money/consumption are decimal strings; null means unavailable, never zero.

public sealed record ListMeta(string SnapshotId, string AsOf, int PageSize, string? NextCursor, int TotalCount);
public sealed record ListEnvelope<T>(IReadOnlyList<T> Data, ListMeta Meta);

public sealed record FinancialYearDto(string FinancialYear, string StartDate, string EndDate, bool HasBillingPeriods);

public sealed record ConsumerCategoryDto(
    string ConsumerCategoryId,
    string Code,
    string Name,
    string? Type,
    int ConsumerCount,
    string CountingUnit,
    string MembershipPolicy,
    string? PropertyValueMin,
    string? PropertyValueMax,
    string? PropertyValueBasis,
    string? GeographicAreaCode,
    string? GeographicArea,
    bool IsActive,
    bool IsFlagged,
    string? FlagReason,
    int ServiceCount,
    string? AvgMonthlyConsumption,
    string? ConsumptionServiceCategoryId,
    string? ConsumptionUnit,
    string UpdatedAt,
    string RecordVersion);

public sealed record CategoryClassificationDto(
    string Basis,
    string SourceTable,
    string? SourceId,
    string? SourceDescription,
    bool SourceEnabled,
    string ConsumerTypeMapping);

public sealed record ConsumerCategoryDetailDto(
    ConsumerCategoryDto Category,
    CategoryClassificationDto Classification,
    string SnapshotId,
    string SourceUpdatedAt);

public sealed record ConsumerServiceDto(
    string ConsumerServiceId,
    string ConsumerCategoryId,
    string ServiceCategoryId,
    string ServiceCode,
    string ServiceCategoryName,
    int ConsumerCount,
    string CountingUnit,
    bool IsActive,
    string? AvgConsumption,
    string? MeasurementUnit,
    string ConsumptionPeriod,
    string? ReferencePeriodStart,
    string? ReferencePeriodEnd,
    string? TotalConsumption,
    int ObservationCount,
    string AverageDenominator,
    string DataQuality,
    string EffectiveFrom,
    string? EffectiveTo,
    string UpdatedAt,
    string RecordVersion);

public sealed record ConsumptionSummaryDto(
    string ServiceCategoryId,
    string ServiceCode,
    string ServiceCategoryName,
    string MeasurementUnit,
    string ConsumptionPeriod,
    int ObservationCount,
    string TotalConsumption,
    string WeightedAvgConsumption,
    string AverageDenominator);

public sealed record ConsumerSummaryDto(
    int CategoryCount,
    int ActiveCategoryCount,
    int FlaggedCategoryCount,
    int? DistinctConsumerCount,
    string? DistinctConsumerCountReason,
    string CountingUnit,
    string MembershipPolicy,
    IReadOnlyList<ConsumptionSummaryDto> ConsumptionSummaries,
    string SnapshotId,
    string AsOf,
    string? ReferencePeriodStart,
    string? ReferencePeriodEnd,
    IReadOnlyDictionary<string, string> AppliedFilters);

public sealed record SourceVersionsDto(string SourceSystem, string SourceDatabase, string CategoryBasis, string CalculationVersion);

public sealed record ConsumerSnapshotDto(
    string SnapshotId,
    string MunicipalityCode,
    string FinancialYear,
    string AsOf,
    string ExpiresAt,
    string? ReferencePeriodStart,
    string? ReferencePeriodEnd,
    int BillingPeriodCount,
    SourceVersionsDto SourceVersions);

public sealed record CodeNameDto(string Code, string Name);
public sealed record ServiceReferenceDto(string ServiceCategoryId, string ServiceCode, string ServiceCategoryName, string? MeasurementUnit, bool Metered);

public sealed record ConsumerReferenceDataDto(
    IReadOnlyList<string> ConsumerTypes,
    IReadOnlyList<string> CountingUnits,
    IReadOnlyList<CodeNameDto> GeographicAreas,
    IReadOnlyList<string> PropertyValueBases,
    IReadOnlyList<ServiceReferenceDto> Services,
    IReadOnlyList<string> DataQualityValues,
    ConsumerCapabilitiesDto Capabilities);

public sealed record ConsumerCapabilitiesDto(
    bool CanCreateCategory,
    bool CanEditCategory,
    bool CanSetFlags,
    bool CanEditAssumptions,
    bool CanEditServiceMemberships,
    bool CanCalculateBills,
    string Reason);
