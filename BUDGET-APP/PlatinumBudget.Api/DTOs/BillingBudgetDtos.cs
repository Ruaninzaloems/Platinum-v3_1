namespace PlatinumBudget.Api.DTOs;

// ── Service Categories ───────────────────────────────────────────────────────
public record ServiceCategoryDto(int Id, string Code, string Name, string Type, string MeasurementUnit, bool IsActive, int TariffCount);
public record CreateServiceCategoryDto(string Code, string Name, string Type, string MeasurementUnit);

// ── Tariffs ──────────────────────────────────────────────────────────────────
public record TariffDto(int Id, int ServiceCategoryId, string ServiceCategoryName, string Name, string PropertyCategory, string TariffType, decimal BasicCharge, decimal UnitRate, decimal? BlockStart, decimal? BlockEnd, DateTime EffectiveFrom, DateTime? EffectiveTo, bool IsApproved, int FinancialYearId);
public record CreateTariffDto(int ServiceCategoryId, string Name, string PropertyCategory, string TariffType, decimal BasicCharge, decimal UnitRate, decimal? BlockStart, decimal? BlockEnd, DateTime EffectiveFrom, DateTime? EffectiveTo, int FinancialYearId);
public record UpdateTariffDto(string? Name, string? PropertyCategory, string? TariffType, decimal? BasicCharge, decimal? UnitRate, decimal? BlockStart, decimal? BlockEnd, DateTime? EffectiveFrom, DateTime? EffectiveTo, bool? IsApproved);

// ── Tariff Scenarios ─────────────────────────────────────────────────────────
public record TariffScenarioDto(int Id, string Name, string? Description, int FinancialYearId, string FinancialYear, string Status, decimal BaseIncreasePercentage, string? Justification, string CreatedBy, DateTime CreatedOn, string? ApprovedBy, DateTime? ApprovedOn, List<TariffScenarioLineDto> Lines, List<ServiceTypeIncreaseDto> ServiceIncreases);
public record TariffScenarioSummaryDto(int Id, string Name, string Status, decimal BaseIncreasePercentage, decimal TotalCurrentRevenue, decimal TotalProjectedRevenue, decimal TotalVariance, int LineCount, DateTime CreatedOn, bool IsArchived);
public record ServiceTypeIncreaseDto(string ServiceType, string ConsumerType, decimal IncreasePercentage);
public record CreateTariffScenarioDto(string Name, string? Description, int FinancialYearId, decimal BaseIncreasePercentage, string? Justification, List<int>? ServiceCategoryIds, List<ServiceTypeIncreaseDto>? ServiceIncreases, string? ActedBy);
public record UpdateTariffScenarioDto(string? Name, string? Description, decimal? BaseIncreasePercentage, string? Justification, List<ServiceTypeIncreaseDto>? ServiceIncreases);
public record UpdateScenarioLineDto(int Id, decimal ProjectedUnitRate, decimal ProjectedBasicCharge);

public record TariffScenarioLineDto(int Id, int ServiceCategoryId, string ServiceCategoryName, string ServiceType, int? BaseTariffId, decimal CurrentUnitRate, decimal CurrentBasicCharge, decimal ProjectedUnitRate, decimal ProjectedBasicCharge, decimal IncreasePercent, decimal CurrentRevenue, decimal ProjectedRevenue, decimal VarianceAmount, decimal VariancePercent, bool IsMaterialShift);

public record ScenarioComparisonDto(List<ScenarioComparisonEntry> Scenarios, List<ServiceComparisonRow> ServiceComparisons);
public record ScenarioComparisonEntry(int Id, string Name, decimal BaseIncreasePercentage, decimal TotalCurrentRevenue, decimal TotalProjectedRevenue, decimal TotalVariance, decimal TotalVariancePercent);
public record ServiceComparisonRow(int ServiceCategoryId, string ServiceCategoryName, decimal CurrentRevenue, List<ScenarioRevenueEntry> ScenarioRevenues);
public record ScenarioRevenueEntry(int ScenarioId, string ScenarioName, decimal ProjectedRevenue, decimal Variance, decimal VariancePercent);

// ── Scenario Comparison Snapshot ─────────────────────────────────────────────
public record ScenarioComparisonSnapshotDto(
    int Id, int TariffScenarioId, DateTime SnapshotOn, string SnapshotBy,
    decimal BaseIncreasePercentage,
    decimal TotalCurrentRevenue, decimal TotalProjectedRevenue,
    decimal TotalVariance, decimal TotalVariancePercent,
    int MaterialShiftCount,
    List<ScenarioComparisonSnapshotLineDto> Lines,
    bool IsArchived = false,
    DateTime? ArchivedOn = null);

public record ScenarioComparisonSnapshotLineDto(
    int ServiceCategoryId, string ServiceCategoryName,
    decimal CurrentUnitRate, decimal CurrentBasicCharge,
    decimal ProjectedUnitRate, decimal ProjectedBasicCharge,
    decimal CurrentRevenue, decimal ProjectedRevenue,
    decimal VarianceAmount, decimal VariancePercent,
    bool IsMaterialShift);



// ── Revenue Projections (GRAP 9) ─────────────────────────────────────────────
public record RevenueProjectionDto(int Id, int FinancialYearId, int? BudgetVersionId, int ServiceCategoryId, string ServiceCategoryName, string ServiceType, int? ConsumerCategoryId, string? ConsumerCategoryName, int? TariffScenarioId, int ConsumerCount, decimal AvgConsumption, decimal TariffRate, decimal GrossRevenue, decimal RebateAmount, decimal NetRevenue, decimal Year1Amount, decimal Year2Amount, decimal Year3Amount, decimal Month01, decimal Month02, decimal Month03, decimal Month04, decimal Month05, decimal Month06, decimal Month07, decimal Month08, decimal Month09, decimal Month10, decimal Month11, decimal Month12, string Status, string? ScoaItemCode, string? ScoaFundCode, string? ScoaFunctionCode, string? ScoaRegionCode, string? ScoaCostingCode);
public record RevenueProjectionSummaryDto(decimal TotalGrossRevenue, decimal TotalRebateAmount, decimal TotalNetRevenue, decimal Year1Total, decimal Year2Total, decimal Year3Total, List<RevenueByServiceDto> ByService);
public record RevenueByServiceDto(int ServiceCategoryId, string ServiceCategoryName, string ServiceType, decimal GrossRevenue, decimal RebateAmount, decimal NetRevenue, decimal Year1Amount, decimal Year2Amount, decimal Year3Amount);
public record CalculateRevenueDto(int FinancialYearId, int? TariffScenarioId, decimal GrowthRateY2, decimal GrowthRateY3, string? ActedBy);

// ── Property Rates Projections (GRAP 23) ─────────────────────────────────────
public record PropertyRatesProjectionDto(
    int Id, int FinancialYearId, int ServiceCategoryId, string ServiceCategoryName,
    string PropertyCategory, int NumberOfProperties, decimal AvgRatableValue,
    decimal TariffRatePerThousand, decimal Exemptions, decimal Rebates,
    decimal GrossRevenue, decimal NetRevenue,
    decimal Year1Amount, decimal Year2Amount, decimal Year3Amount,
    decimal GrowthRateY2, decimal GrowthRateY3,
    string Status,
    string? ScoaItemCode, string? ScoaFundCode, string? ScoaFunctionCode,
    int? ScoaItemId, int? ScoaFundId, int? ScoaFunctionId,
    int? ScoaRegionId, int? ScoaCostingId, int? ScoaProjectId, int? ScoaMscId,
    string? ScoaItemDescription, string? ScoaFundDescription, string? ScoaFunctionDescription,
    string? ScoaRegionCode, string? ScoaRegionDescription,
    string? ScoaCostingCode, string? ScoaCostingDescription,
    string? ScoaProjectCode, string? ScoaProjectDescription,
    string? ScoaMscCode, string? ScoaMscDescription,
    IReadOnlyList<int> BudgetPpids,
    decimal Month01, decimal Month02, decimal Month03, decimal Month04,
    decimal Month05, decimal Month06, decimal Month07, decimal Month08,
    decimal Month09, decimal Month10, decimal Month11, decimal Month12);

public record CreatePropertyRatesProjectionDto(
    int FinancialYearId, int ServiceCategoryId, string PropertyCategory,
    int NumberOfProperties, decimal AvgRatableValue, decimal TariffRatePerThousand,
    decimal Exemptions, decimal Rebates, decimal GrowthRateY2, decimal GrowthRateY3,
    int? ScoaItemId, int? ScoaFundId, int? ScoaFunctionId, int? ScoaRegionId,
    int? ScoaCostingId, int? ScoaProjectId, int? ScoaMscId, string? ActedBy);

// ── Property Rates Import (Valuation Roll CSV/XLSX) ──────────────────────────
public record ImportPropertyRatesRowDto(
    int RowNumber,
    string PropertyCategory,
    int NumberOfProperties,
    decimal AvgRatableValue,
    decimal TariffRatePerThousand,
    decimal Exemptions,
    decimal Rebates,
    bool IsValid,
    string? Error);

public record PropertyRatesImportPreviewDto(
    string FileName,
    int TotalRows,
    int ValidRows,
    int InvalidRows,
    List<ImportPropertyRatesRowDto> Rows);

public record ConfirmPropertyRatesImportDto(
    int FinancialYearId,
    int ServiceCategoryId,
    string FileName,
    string? ActedBy,
    List<ImportPropertyRatesRowDto> Rows);

public record PropertyRatesImportResultDto(int Imported, int Updated, int Skipped);

// ── Rebates ──────────────────────────────────────────────────────────────────
public record RebateTypeDto(int Id, string Name, string Category, int? ServiceCategoryId, string? ServiceCategoryName, decimal RebatePercent, decimal? FixedAmount, bool IsActive);
public record CreateRebateTypeDto(string Name, string Category, int? ServiceCategoryId, decimal RebatePercent, decimal? FixedAmount);

public record RebateProjectionDto(int Id, int FinancialYearId, int RebateTypeId, string RebateTypeName, string RebateCategory, int? ServiceCategoryId, string? ServiceCategoryName, int EligibleCount, decimal ProjectedUptakePercent, decimal TotalRebateAmount, decimal Year1Amount, decimal Year2Amount, decimal Year3Amount, string Status);
// BILB5/6: Indigent vs Other separate approval flows
public record RebateApprovalDto(string? Comment, string? ActedBy);
public record CalculateRebateDto(int FinancialYearId, decimal GrowthRateY2, decimal GrowthRateY3, string? ActedBy);

// ── mSCOA Validation Report (BILB28/29) ─────────────────────────────────────
public record MscoaValidationReportDto(
    int FinancialYearId,
    bool IsValid,
    List<MscoaValidationIssueDto> SegmentIssues,
    List<string> MonthlyTotalIssues,
    List<string> MtrefIssues,
    int TotalGrap9Projections,
    int TotalPropertyRatesProjections);

public record MscoaValidationIssueDto(
    string EntityType,
    int EntityId,
    string ServiceName,
    string Status,
    List<string> MissingSegments,
    decimal Year1Amount);

// ── Budget String Generation & Approval (BILB4) ──────────────────────────────
public record GenerateBudgetStringsDto(int BudgetVersionId, int FinancialYearId, string? ActedBy);
public record GenerateBudgetStringsResultDto(int StringsGenerated, int StringsUpdated, List<string> Warnings);

public record BudgetStringBatchDto(
    int Id, int BudgetVersionId, int FinancialYearId,
    int StringsGenerated, int StringsUpdated, List<string> Warnings,
    string Status, string GeneratedBy, DateTime GeneratedOn,
    string? SubmittedBy, DateTime? SubmittedOn,
    string? ApprovedBy, DateTime? ApprovedOn,
    string? Comment);

public record ApproveBatchDto(string? Comment, string? ActedBy);

public record BillingIntegrationStatusDto(
    string Status,
    int ProjectionsApproved, int ProjectionsPending,
    int RebatesApproved, int RebatesPending,
    int BudgetStringsGenerated, DateTime? LastSyncOn,
    // Extended fields for the enhanced dashboard
    int PropertyRatesApproved, int PropertyRatesPending,
    int BatchesPendingApproval, bool HasValidationErrors);

// ── Cost-Reflective Tariff Model (BILB12) ────────────────────────────────────
public record CostReflectiveTariffModelDto(
    int Id, int ServiceCategoryId, string ServiceCategoryName,
    int FinancialYearId, string FinancialYear,
    int BaseYearCustomers, int NewYearCustomers,
    decimal BaseYearVolume, decimal NewYearVolume,
    decimal? ReturnFlowPercent, decimal? WastewaterTreatedVolume, decimal? NetworkDemandKva,
    decimal ExpenditureRequired, decimal GrantAllocated, decimal NetRevenueRequired,
    decimal FixedCostPerCustomer, decimal VariableCostPerUnit,
    decimal TariffRevenueRequired, decimal RevenueGap,
    bool IsAffordable, string? AffordabilityNote,
    string Status, List<TariffImplementationPlanDto> ImplementationPlans);

public record TariffImplementationPlanDto(
    int Id, int PhaseNumber, int PhaseYear,
    decimal InterimTariff, decimal TargetTariff, string AffordabilityJustification);

public record CreateCostReflectiveTariffDto(
    int ServiceCategoryId, int FinancialYearId,
    int BaseYearCustomers, int NewYearCustomers,
    decimal BaseYearVolume, decimal NewYearVolume,
    decimal? ReturnFlowPercent, decimal? WastewaterTreatedVolume, decimal? NetworkDemandKva,
    decimal ExpenditureRequired, decimal GrantAllocated,
    string? AffordabilityNote, string? ActedBy);

public record CreateTariffImplementationPlanDto(
    int CostReflectiveTariffModelId,
    int PhaseNumber, int PhaseYear,
    decimal InterimTariff, decimal TargetTariff,
    string AffordabilityJustification, string? ActedBy);

// ── Draft Revenue Budget ─────────────────────────────────────────────────────
public record DraftRevenueBudgetDto(decimal TotalGrossRevenue, decimal TotalRebates, decimal TotalNetRevenue, decimal Year1Total, decimal Year2Total, decimal Year3Total, List<DraftRevenueLineDto> Lines, int BudgetStringsGenerated);
public record DraftRevenueLineDto(int ServiceCategoryId, string ServiceCategoryName, string ServiceType, string? ScoaItemCode, string? ScoaItemDescription, string? ScoaFundCode, string? ScoaFunctionCode, decimal GrossRevenue, decimal Rebates, decimal NetRevenue, decimal Year1Amount, decimal Year2Amount, decimal Year3Amount);

// ── Approve DTO ──────────────────────────────────────────────────────────────
public record ApproveDto(string? Comment, string? ActedBy);
public record RejectDto(string? Comment, string? ActedBy);

// ── Project Budget DTOs (unchanged) ─────────────────────────────────────────
public record WaterProjectBudgetDto(string FinancialYear, string ScoaVersion, int MatchedScoaCodes, int MatchedProjectItems, decimal Year1, decimal Year2, decimal Year3, List<WaterProjectBudgetItemDto> Items);
public record WaterProjectBudgetItemDto(string ProjectName, string ScoaCode, string ScoaDesc, decimal Year1, decimal Year2, decimal Year3);

public record ElectricityProjectBudgetDto(string FinancialYear, string ScoaVersion, int MatchedScoaCodes, int MatchedProjectItems, decimal Year1, decimal Year2, decimal Year3, List<ElectricityProjectBudgetItemDto> Items);
public record ElectricityProjectBudgetItemDto(string ProjectName, string ScoaCode, string ScoaDesc, decimal Year1, decimal Year2, decimal Year3);

public record SanitationProjectBudgetDto(string FinancialYear, string ScoaVersion, int MatchedScoaCodes, int MatchedProjectItems, decimal Year1, decimal Year2, decimal Year3, List<SanitationProjectBudgetItemDto> Items);
public record SanitationProjectBudgetItemDto(string ProjectName, string ScoaCode, string ScoaDesc, decimal Year1, decimal Year2, decimal Year3);

public record RefuseProjectBudgetDto(string FinancialYear, string ScoaVersion, int MatchedScoaCodes, int MatchedProjectItems, decimal Year1, decimal Year2, decimal Year3, List<RefuseProjectBudgetItemDto> Items);
public record RefuseProjectBudgetItemDto(string ProjectName, string ScoaCode, string ScoaDesc, decimal Year1, decimal Year2, decimal Year3);

public record PropertyRatesProjectBudgetDto(string FinancialYear, string ScoaVersion, int MatchedScoaCodes, int MatchedProjectItems, decimal Year1, decimal Year2, decimal Year3, List<PropertyRatesProjectBudgetItemDto> Items);
public record PropertyRatesProjectBudgetItemDto(string ProjectName, string ScoaCode, string ScoaDesc, decimal Year1, decimal Year2, decimal Year3);
