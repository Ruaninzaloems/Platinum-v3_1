using System.ComponentModel.DataAnnotations.Schema;

namespace PlatinumBudget.Api.Models;

// ─────────────────────────────────────────────────────────────────────────────
// COST-REFLECTIVE TARIFF MODEL (BILB12) — NT Tariff Tool methodology
// One record per ServiceCategory + FinancialYear, holding the bottom-up
// fixed-cost-per-customer + variable-cost-per-unit cost-of-service build-up.
// ─────────────────────────────────────────────────────────────────────────────
public class CostReflectiveTariffModel
{
    public int Id { get; set; }
    public int ServiceCategoryId { get; set; }
    public int FinancialYearId { get; set; }

    // Customer data
    public int BaseYearCustomers { get; set; }
    public int NewYearCustomers { get; set; }
    public decimal BaseYearVolume { get; set; }   // kl / kWh / properties as applicable
    public decimal NewYearVolume { get; set; }

    // Service-specific fields
    public decimal? ReturnFlowPercent { get; set; }         // Sanitation only
    public decimal? WastewaterTreatedVolume { get; set; }   // Sanitation only
    public decimal? NetworkDemandKva { get; set; }          // Electricity only

    // Cost build-up (populated from expenditure submodule)
    public decimal ExpenditureRequired { get; set; }
    public decimal GrantAllocated { get; set; }
    public decimal NetRevenueRequired { get; set; }  // ExpenditureRequired - GrantAllocated

    // Derived
    public decimal FixedCostPerCustomer { get; set; }
    public decimal VariableCostPerUnit { get; set; }
    public decimal TariffRevenueRequired { get; set; }
    public decimal RevenueGap { get; set; }          // TariffRevenueRequired - projected revenue

    // Affordability assessment
    public bool IsAffordable { get; set; } = true;
    public string? AffordabilityNote { get; set; }

    public BillingApprovalStatus Status { get; set; } = BillingApprovalStatus.Draft;
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public string? ModifiedBy { get; set; }
    public DateTime? ModifiedOn { get; set; }

    public ServiceCategory ServiceCategory { get; set; } = null!;
    public FinancialYear FinancialYear { get; set; } = null!;
    public ICollection<TariffImplementationPlan> ImplementationPlans { get; set; } = new List<TariffImplementationPlan>();
}

// ─────────────────────────────────────────────────────────────────────────────
// TARIFF IMPLEMENTATION PLAN (BILB9/BILB12) — Phased rollout when unaffordable
// Guardrail D.15: required before an unaffordable tariff can be Approved.
// ─────────────────────────────────────────────────────────────────────────────
public class TariffImplementationPlan
{
    public int Id { get; set; }
    public int CostReflectiveTariffModelId { get; set; }
    public int PhaseNumber { get; set; }
    public int PhaseYear { get; set; }       // Calendar year
    public decimal InterimTariff { get; set; }
    public decimal TargetTariff { get; set; }
    public string AffordabilityJustification { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;

    public CostReflectiveTariffModel CostReflectiveTariffModel { get; set; } = null!;
}

// ─────────────────────────────────────────────────────────────────────────────
// PROPERTY RATES PROJECTION (BILB2) — GRAP 23 non-exchange revenue
// Separate from the GRAP 9 service-charge RevenueProjection.
// Projected as: NumberOfProperties × AvgRatableValue × TariffRate (per R1000)
// Revenue recognised when the right to receive arises (MPRA), not as consumed.
// ─────────────────────────────────────────────────────────────────────────────
public class PropertyRatesProjection
{
    public int Id { get; set; }
    public int FinancialYearId { get; set; }
    public int? BudgetVersionId { get; set; }
    public int ServiceCategoryId { get; set; }
    public PropertyCategory PropertyCategory { get; set; }

    // Valuation-roll inputs (MPRA)
    public int NumberOfProperties { get; set; }
    public decimal AvgRatableValue { get; set; }   // Rand
    public decimal TariffRatePerThousand { get; set; }  // Rate per R1 000 of market value

    // MPRA rebates / exemptions
    public decimal Exemptions { get; set; }
    public decimal Rebates { get; set; }

    // Revenue
    public decimal GrossRevenue { get; set; }        // Properties × AvgRV × Rate/1000
    public decimal NetRevenue { get; set; }          // GrossRevenue − Exemptions − Rebates
    public decimal Year1Amount { get; set; }
    public decimal Year2Amount { get; set; }
    public decimal Year3Amount { get; set; }

    // Monthly (uniform 1/12 for GRAP 23 — right arises annually, spread evenly)
    [Column("M1")]  public decimal Month01 { get; set; }
    [Column("M2")]  public decimal Month02 { get; set; }
    [Column("M3")]  public decimal Month03 { get; set; }
    [Column("M4")]  public decimal Month04 { get; set; }
    [Column("M5")]  public decimal Month05 { get; set; }
    [Column("M6")]  public decimal Month06 { get; set; }
    [Column("M7")]  public decimal Month07 { get; set; }
    [Column("M8")]  public decimal Month08 { get; set; }
    [Column("M9")]  public decimal Month09 { get; set; }
    [Column("M10")] public decimal Month10 { get; set; }
    [Column("M11")] public decimal Month11 { get; set; }
    [Column("M12")] public decimal Month12 { get; set; }

    // mSCOA (7 segments — all required before approval)
    public int? ScoaItemId { get; set; }
    public int? ScoaFundId { get; set; }
    public int? ScoaFunctionId { get; set; }
    public int? ScoaRegionId { get; set; }
    public int? ScoaCostingId { get; set; }
    public int? ScoaProjectId { get; set; }
    public int? ScoaMscId { get; set; }

    public BillingApprovalStatus Status { get; set; } = BillingApprovalStatus.Draft;
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedOn { get; set; }
    // BILB4-G: recorded when the projection transitions to ReturnedForCorrection so the
    // batch approval guard can distinguish returns that occurred after generation from those
    // that predated generation (which could never have been source projections for the batch).
    public DateTime? ReturnedForCorrectionOn { get; set; }
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public string? ModifiedBy { get; set; }
    public DateTime? ModifiedOn { get; set; }

    public FinancialYear FinancialYear { get; set; } = null!;
    public BudgetVersion? BudgetVersion { get; set; }
    public ServiceCategory ServiceCategory { get; set; } = null!;
    public ScoaItem? ScoaItem { get; set; }
    public ScoaFund? ScoaFund { get; set; }
    public ScoaFunction? ScoaFunction { get; set; }
    public ScoaRegion? ScoaRegion { get; set; }
    public ScoaCosting? ScoaCosting { get; set; }
}

// ─────────────────────────────────────────────────────────────────────────────
// BILLING BUDGET STRING BATCH (BILB4) — Approval gate for generated strings
// When GenerateBudgetStrings runs, a batch record is created (Draft).
// Must be Submitted → Approved before strings are treated as final.
// ─────────────────────────────────────────────────────────────────────────────
public class BillingBudgetStringBatch
{
    public int Id { get; set; }
    public int BudgetVersionId { get; set; }
    public int FinancialYearId { get; set; }
    public int StringsGenerated { get; set; }
    public int StringsUpdated { get; set; }
    public List<string> Warnings { get; set; } = new();
    public BillingApprovalStatus Status { get; set; } = BillingApprovalStatus.Draft;
    public string GeneratedBy { get; set; } = "system";
    public DateTime GeneratedOn { get; set; } = DateTime.UtcNow;
    public string? SubmittedBy { get; set; }
    public DateTime? SubmittedOn { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedOn { get; set; }
    public string? RejectedBy { get; set; }
    public DateTime? RejectedOn { get; set; }
    public string? Comment { get; set; }

    public BudgetVersion BudgetVersion { get; set; } = null!;
    public FinancialYear FinancialYear { get; set; } = null!;
}


public class ServiceCategory
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public ServiceType Type { get; set; }
    public string MeasurementUnit { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;

    public ICollection<Tariff> Tariffs { get; set; } = new List<Tariff>();
    public ICollection<RebateType> RebateTypes { get; set; } = new List<RebateType>();
    public ICollection<ConsumerCategoryService> ConsumerServices { get; set; } = new List<ConsumerCategoryService>();
}

public class Tariff
{
    public int Id { get; set; }
    public int ServiceCategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public PropertyCategory PropertyCategory { get; set; }
    public TariffType TariffType { get; set; }
    public decimal BasicCharge { get; set; }
    public decimal UnitRate { get; set; }
    public decimal? BlockStart { get; set; }
    public decimal? BlockEnd { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public bool IsApproved { get; set; }
    public int FinancialYearId { get; set; }
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public string? ModifiedBy { get; set; }
    public DateTime? ModifiedOn { get; set; }

    public ServiceCategory ServiceCategory { get; set; } = null!;
    public FinancialYear FinancialYear { get; set; } = null!;
}

public class TariffScenario
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int FinancialYearId { get; set; }
    public BillingApprovalStatus Status { get; set; } = BillingApprovalStatus.Draft;
    public decimal BaseIncreasePercentage { get; set; }
    public string? Justification { get; set; }
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedOn { get; set; }
    public bool IsArchived { get; set; } = false;

    public FinancialYear FinancialYear { get; set; } = null!;
    public ICollection<TariffScenarioLine> Lines { get; set; } = new List<TariffScenarioLine>();
    public ICollection<TariffScenarioServiceIncrease> ServiceIncreases { get; set; } = new List<TariffScenarioServiceIncrease>();
}

public class TariffScenarioServiceIncrease
{
    public int Id { get; set; }
    public int TariffScenarioId { get; set; }
    public string ServiceType { get; set; } = string.Empty;
    public string ConsumerType { get; set; } = string.Empty;
    public decimal IncreasePercentage { get; set; }
    public TariffScenario Scenario { get; set; } = null!;
}

public class TariffScenarioLine
{
    public int Id { get; set; }
    public int TariffScenarioId { get; set; }
    public int ServiceCategoryId { get; set; }
    public int? BaseTariffId { get; set; }
    public decimal CurrentUnitRate { get; set; }
    public decimal CurrentBasicCharge { get; set; }
    public decimal ProjectedUnitRate { get; set; }
    public decimal ProjectedBasicCharge { get; set; }
    public decimal IncreasePercent { get; set; }
    public decimal CurrentRevenue { get; set; }
    public decimal ProjectedRevenue { get; set; }
    public decimal VarianceAmount { get; set; }
    public decimal VariancePercent { get; set; }
    public bool IsMaterialShift { get; set; }

    public TariffScenario Scenario { get; set; } = null!;
    public ServiceCategory ServiceCategory { get; set; } = null!;
    public Tariff? BaseTariff { get; set; }
}

/// <summary>
/// Persisted snapshot of the comparison report captured at push-to-draft time.
/// Satisfies MFMA §17 auditability: budget officers can prove which scenario was
/// evaluated, its per-service variance, and which lines crossed the material-shift
/// threshold.
/// When a scenario is pushed to draft a second time, the previous snapshot is
/// archived (IsArchived = true) rather than deleted, so the full history is
/// preserved for governance purposes.
/// </summary>
public class ScenarioComparisonSnapshot
{
    public int Id { get; set; }
    public int TariffScenarioId { get; set; }
    public DateTime SnapshotOn { get; set; } = DateTime.UtcNow;
    public string SnapshotBy { get; set; } = "system";
    public decimal BaseIncreasePercentage { get; set; }
    public decimal TotalCurrentRevenue { get; set; }
    public decimal TotalProjectedRevenue { get; set; }
    public decimal TotalVariance { get; set; }
    public decimal TotalVariancePercent { get; set; }
    public int MaterialShiftCount { get; set; }

    /// <summary>
    /// True when a subsequent push-to-draft superseded this snapshot.
    /// Archived snapshots are hidden from the default GET but visible via ?history=true.
    /// </summary>
    public bool IsArchived { get; set; } = false;

    /// <summary>When this snapshot was superseded; null for the active snapshot.</summary>
    public DateTime? ArchivedOn { get; set; }

    public TariffScenario Scenario { get; set; } = null!;
    public ICollection<ScenarioComparisonSnapshotLine> Lines { get; set; } = new List<ScenarioComparisonSnapshotLine>();
}

/// <summary>
/// One line in a ScenarioComparisonSnapshot — one service category.
/// </summary>
public class ScenarioComparisonSnapshotLine
{
    public int Id { get; set; }
    public int ScenarioComparisonSnapshotId { get; set; }
    public int ServiceCategoryId { get; set; }
    public string ServiceCategoryName { get; set; } = string.Empty;
    public decimal CurrentUnitRate { get; set; }
    public decimal CurrentBasicCharge { get; set; }
    public decimal ProjectedUnitRate { get; set; }
    public decimal ProjectedBasicCharge { get; set; }
    public decimal CurrentRevenue { get; set; }
    public decimal ProjectedRevenue { get; set; }
    public decimal VarianceAmount { get; set; }
    public decimal VariancePercent { get; set; }
    public bool IsMaterialShift { get; set; }

    public ScenarioComparisonSnapshot Snapshot { get; set; } = null!;
}

public class ConsumerCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public ConsumerType Type { get; set; }
    public int ConsumerCount { get; set; }
    public decimal AvgMonthlyConsumption { get; set; }
    public decimal? PropertyValueMin { get; set; }
    public decimal? PropertyValueMax { get; set; }
    public string? GeographicArea { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsFlagged { get; set; }
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;

    public ICollection<ConsumerCategoryService> ConsumerServices { get; set; } = new List<ConsumerCategoryService>();
}

public class ConsumerCategoryService
{
    public int Id { get; set; }
    public int ConsumerCategoryId { get; set; }
    public int ServiceCategoryId { get; set; }
    public decimal AvgConsumption { get; set; }
    public int ConsumerCount { get; set; }

    public ConsumerCategory ConsumerCategory { get; set; } = null!;
    public ServiceCategory ServiceCategory { get; set; } = null!;
}

public class RevenueProjection
{
    public int Id { get; set; }
    public int FinancialYearId { get; set; }
    public int? BudgetVersionId { get; set; }
    public int ServiceCategoryId { get; set; }
    public int? ConsumerCategoryId { get; set; }
    public int? TariffScenarioId { get; set; }
    public int ConsumerCount { get; set; }
    public decimal AvgConsumption { get; set; }
    public decimal TariffRate { get; set; }
    public decimal GrossRevenue { get; set; }
    public decimal RebateAmount { get; set; }
    public decimal NetRevenue { get; set; }
    public decimal Year1Amount { get; set; }
    public decimal Year2Amount { get; set; }
    public decimal Year3Amount { get; set; }
    [Column("M1")]  public decimal Month01 { get; set; }
    [Column("M2")]  public decimal Month02 { get; set; }
    [Column("M3")]  public decimal Month03 { get; set; }
    [Column("M4")]  public decimal Month04 { get; set; }
    [Column("M5")]  public decimal Month05 { get; set; }
    [Column("M6")]  public decimal Month06 { get; set; }
    [Column("M7")]  public decimal Month07 { get; set; }
    [Column("M8")]  public decimal Month08 { get; set; }
    [Column("M9")]  public decimal Month09 { get; set; }
    [Column("M10")] public decimal Month10 { get; set; }
    [Column("M11")] public decimal Month11 { get; set; }
    [Column("M12")] public decimal Month12 { get; set; }
    public BillingApprovalStatus Status { get; set; } = BillingApprovalStatus.Draft;
    public int? ScoaItemId { get; set; }
    public int? ScoaFundId { get; set; }
    public int? ScoaFunctionId { get; set; }
    public int? ScoaRegionId { get; set; }
    public int? ScoaCostingId { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedOn { get; set; }
    // BILB4-G: recorded when the projection transitions to ReturnedForCorrection so the
    // batch approval guard can distinguish returns that occurred after generation from those
    // that predated generation (which could never have been source projections for the batch).
    public DateTime? ReturnedForCorrectionOn { get; set; }
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
    public string? ModifiedBy { get; set; }
    public DateTime? ModifiedOn { get; set; }

    public FinancialYear FinancialYear { get; set; } = null!;
    public BudgetVersion? BudgetVersion { get; set; }
    public ServiceCategory ServiceCategory { get; set; } = null!;
    public ConsumerCategory? ConsumerCategory { get; set; }
    public TariffScenario? TariffScenario { get; set; }
    public ScoaItem? ScoaItem { get; set; }
    public ScoaFund? ScoaFund { get; set; }
    public ScoaFunction? ScoaFunction { get; set; }
    public ScoaRegion? ScoaRegion { get; set; }
    public ScoaCosting? ScoaCosting { get; set; }
}

public class RebateType
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public RebateCategory Category { get; set; }
    public int? ServiceCategoryId { get; set; }
    public decimal RebatePercent { get; set; }
    public decimal? FixedAmount { get; set; }
    public bool IsActive { get; set; } = true;
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;

    public ServiceCategory? ServiceCategory { get; set; }
    public ICollection<RebateProjection> Projections { get; set; } = new List<RebateProjection>();
}

public class RebateProjection
{
    public int Id { get; set; }
    public int FinancialYearId { get; set; }
    public int RebateTypeId { get; set; }
    public int? ServiceCategoryId { get; set; }
    public int EligibleCount { get; set; }
    public decimal ProjectedUptakePercent { get; set; }
    public decimal TotalRebateAmount { get; set; }
    public decimal Year1Amount { get; set; }
    public decimal Year2Amount { get; set; }
    public decimal Year3Amount { get; set; }
    public BillingApprovalStatus Status { get; set; } = BillingApprovalStatus.Draft;
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedOn { get; set; }
    public string CreatedBy { get; set; } = "system";
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;

    public FinancialYear FinancialYear { get; set; } = null!;
    public RebateType RebateType { get; set; } = null!;
    public ServiceCategory? ServiceCategory { get; set; }
}

public class BillingBudgetApproval
{
    public int Id { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public int EntityId { get; set; }
    public BillingApprovalType ApprovalType { get; set; }
    public int Stage { get; set; } = 1;
    public ApprovalDecision Decision { get; set; }
    public string? Comment { get; set; }
    public string DecidedBy { get; set; } = string.Empty;
    public DateTime DecidedOn { get; set; } = DateTime.UtcNow;
}
