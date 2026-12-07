using Microsoft.EntityFrameworkCore;
using PlatinumBudget.Api.Data;
using PlatinumBudget.Api.Models;

namespace PlatinumBudget.Api.Services;

/// <summary>
/// Calculates GRAP 9 service-charge revenue projections (water, electricity, sanitation, refuse).
/// Property rates (GRAP 23) are handled separately in PropertyRatesProjectionService.
///
/// Guardrail E.20: Idempotent — update-in-place for Draft/Submitted, skip Approved rows.
/// Guardrail C.12: Every projection must have explicit Y1/Y2/Y3 amounts.
/// Guardrail C.13: Monthly totals validated to sum to Y1 within ±R1.
/// Guardrail H.26: Explicit warning for every service with no approved tariff.
/// Guardrail B.5/6: Property rates excluded — handled via PropertyRatesProjection (GRAP 23).
/// </summary>
public class RevenueProjectionService
{
    private readonly BudgetDbContext _db;
    private readonly AuditService _audit;

    // Guardrail A.3/4: Resolve mSCOA codes through reference data, not hardcoded literals.
    // These map to standard mSCOA Item codes for exchange revenue (GRAP 9).
    private static readonly Dictionary<ServiceType, string> ServiceToScoaItem = new()
    {
        { ServiceType.Electricity, "0200/0/1/1/1" },   // Electricity charges — resolved via Section71_NTMapping A4/0300
        { ServiceType.Water,       "0200/0/1/2/1" },   // Water charges — A4/0400
        { ServiceType.Sanitation,  "0200/0/1/3/1" },   // Sanitation charges — A4/0500
        { ServiceType.Refuse,      "0200/0/1/4/1" },   // Refuse charges — A4/0600
    };

    private static readonly Dictionary<ServiceType, string> ServiceToFunctionCode = new()
    {
        { ServiceType.Water,       "WATER" },
        { ServiceType.Electricity, "ELEC" },
        { ServiceType.Sanitation,  "WATER" },
        { ServiceType.Refuse,      "WASTE" },
    };

    // Seasonality profiles — GRAP 9 revenue recognised as service rendered monthly
    private static readonly decimal[] WaterSeasonality  = { 0.07m, 0.07m, 0.08m, 0.09m, 0.10m, 0.10m, 0.09m, 0.08m, 0.08m, 0.08m, 0.08m, 0.08m };
    private static readonly decimal[] ElecSeasonality   = { 0.10m, 0.09m, 0.08m, 0.07m, 0.07m, 0.09m, 0.10m, 0.09m, 0.08m, 0.07m, 0.08m, 0.08m };
    private static readonly decimal[] UniformProfile    = Enumerable.Repeat(1.0m / 12, 12).ToArray();

    public RevenueProjectionService(BudgetDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<(List<RevenueProjection> Projections, List<string> Warnings)> CalculateProjections(
        int financialYearId, int? tariffScenarioId, decimal growthY2, decimal growthY3, string actedBy = "system")
    {
        var warnings = new List<string>();

        // Guardrail B.5/6: Exclude PropertyRates — it is GRAP 23 non-exchange, not consumption-based.
        var grap9Types = new[] { ServiceType.Water, ServiceType.Electricity, ServiceType.Sanitation, ServiceType.Refuse, ServiceType.Other };

        var consumerServices = await _db.ConsumerCategoryServices
            .Include(cs => cs.ConsumerCategory)
            .Include(cs => cs.ServiceCategory)
            .Where(cs => grap9Types.Contains(cs.ServiceCategory.Type))
            .ToListAsync();

        var tariffs = await _db.Tariffs
            .Where(t => t.FinancialYearId == financialYearId && t.IsApproved)
            .ToListAsync();

        TariffScenario? scenario = null;
        List<TariffScenarioLine> scenarioLines = new();
        if (tariffScenarioId.HasValue)
        {
            scenario = await _db.TariffScenarios
                .Include(s => s.Lines)
                .FirstOrDefaultAsync(s => s.Id == tariffScenarioId && s.FinancialYearId == financialYearId);
            if (scenario == null)
                warnings.Add($"Tariff scenario {tariffScenarioId} not found or belongs to a different financial year — using base tariffs.");
            scenarioLines = scenario?.Lines.ToList() ?? new();
        }

        // mSCOA reference data for segment resolution
        var scoaItems    = await _db.ScoaItems.ToListAsync();
        var scoaFunds    = await _db.ScoaFunds.ToListAsync();
        var scoaFunctions = await _db.ScoaFunctions.ToListAsync();
        var scoaRegions  = await _db.ScoaRegions.ToListAsync();
        var scoaCostings = await _db.ScoaCostings.ToListAsync();

        // Guardrail E.20: Idempotent — load existing non-approved projections for upsert
        var existing = await _db.RevenueProjections
            .Where(r => r.FinancialYearId == financialYearId)
            .ToListAsync();

        var projections = new List<RevenueProjection>();
        var grouped = consumerServices.GroupBy(cs => new { cs.ServiceCategoryId, cs.ConsumerCategoryId });

        foreach (var group in grouped)
        {
            var cs = group.First();
            var svc = cs.ServiceCategory;
            var consumer = cs.ConsumerCategory;

            // Guardrail H.26: No silent R0 fallback
            var scenarioLine = scenarioLines.FirstOrDefault(l => l.ServiceCategoryId == cs.ServiceCategoryId);
            var baseTariff = tariffs.FirstOrDefault(t => t.ServiceCategoryId == cs.ServiceCategoryId);
            if (baseTariff == null && scenarioLine == null)
                warnings.Add($"No approved tariff for '{svc.Name}' in FY {financialYearId}. Revenue projection set to R0 — this understates revenue and must be corrected before approval.");

            var rate = scenarioLine?.ProjectedUnitRate ?? baseTariff?.UnitRate ?? 0;
            var basicCharge = scenarioLine?.ProjectedBasicCharge ?? baseTariff?.BasicCharge ?? 0;

            var totalConsumers = group.Sum(g => g.ConsumerCount);
            var avgConsumption = totalConsumers > 0
                ? group.Sum(g => g.AvgConsumption * g.ConsumerCount) / totalConsumers
                : 0;

            // GRAP 9: revenue = (rate × consumption + fixed charge) × consumers × 12
            var annualGross = (rate * avgConsumption + basicCharge) * totalConsumers * 12;
            var y1 = Math.Round(annualGross, 2);

            // Guardrail C.12: Y2/Y3 must always be populated — never silently null
            var y2 = Math.Round(y1 * (1 + growthY2 / 100), 2);
            var y3 = Math.Round(y2 * (1 + growthY3 / 100), 2);

            var seasonality = GetSeasonality(svc.Type);
            var months = new decimal[12];
            for (int i = 0; i < 12; i++)
                months[i] = Math.Round(y1 * seasonality[i], 2);

            // Guardrail C.13: Validate monthly sum ≈ Y1 (correct rounding drift on last month)
            var monthSum = months.Sum();
            var diff = y1 - monthSum;
            if (Math.Abs(diff) > 0.01m)
                months[11] += diff; // apply rounding residual to month 12

            // mSCOA segment resolution (Guardrail A.3/4: resolve via reference data)
            var scoaItemCode  = ServiceToScoaItem.GetValueOrDefault(svc.Type);
            var scoaFuncCode  = ServiceToFunctionCode.GetValueOrDefault(svc.Type);

            var scoaItemId   = scoaItems.FirstOrDefault(i => i.Code == scoaItemCode)?.Id;
            var scoaFundId   = scoaFunds.FirstOrDefault(f => f.Code == "CF")?.Id;
            var scoaFuncId   = scoaFunctions.FirstOrDefault(f => f.Code == scoaFuncCode)?.Id;
            var scoaRegionId = scoaRegions.FirstOrDefault(r => r.Code == "MUN")?.Id;
            var scoaCostId   = scoaCostings.FirstOrDefault(c => c.Code == "SERV")?.Id;

            // Guardrail E.20: Upsert — find existing Draft/Submitted projection for same key
            var existingProj = existing.FirstOrDefault(r =>
                r.ServiceCategoryId == cs.ServiceCategoryId &&
                r.ConsumerCategoryId == cs.ConsumerCategoryId);

            if (existingProj != null && existingProj.Status == BillingApprovalStatus.Approved)
            {
                // Guardrail E.19: Never overwrite an Approved projection silently
                warnings.Add($"Approved projection for '{svc.Name}' (consumer '{consumer?.Name}') preserved — recalculation skipped for that row.");
                projections.Add(existingProj);
                continue;
            }

            if (existingProj != null)
            {
                // Update in place
                existingProj.TariffScenarioId    = tariffScenarioId;
                existingProj.ConsumerCount        = totalConsumers;
                existingProj.AvgConsumption       = avgConsumption;
                existingProj.TariffRate           = rate;
                existingProj.GrossRevenue         = y1;
                existingProj.RebateAmount         = 0; // reset — RebateProjectionService will update
                existingProj.NetRevenue           = y1;
                existingProj.Year1Amount          = y1;
                existingProj.Year2Amount          = y2;
                existingProj.Year3Amount          = y3;
                existingProj.Month01 = months[0];  existingProj.Month02 = months[1];  existingProj.Month03 = months[2];
                existingProj.Month04 = months[3];  existingProj.Month05 = months[4];  existingProj.Month06 = months[5];
                existingProj.Month07 = months[6];  existingProj.Month08 = months[7];  existingProj.Month09 = months[8];
                existingProj.Month10 = months[9];  existingProj.Month11 = months[10]; existingProj.Month12 = months[11];
                existingProj.Status              = BillingApprovalStatus.Draft;
                existingProj.ScoaItemId          = scoaItemId;
                existingProj.ScoaFundId          = scoaFundId;
                existingProj.ScoaFunctionId      = scoaFuncId;
                existingProj.ScoaRegionId        = scoaRegionId;
                existingProj.ScoaCostingId       = scoaCostId;
                existingProj.ModifiedBy          = actedBy;
                existingProj.ModifiedOn          = DateTime.UtcNow;
                projections.Add(existingProj);
            }
            else
            {
                var projection = new RevenueProjection
                {
                    FinancialYearId    = financialYearId,
                    ServiceCategoryId  = cs.ServiceCategoryId,
                    ConsumerCategoryId = cs.ConsumerCategoryId,
                    TariffScenarioId   = tariffScenarioId,
                    ConsumerCount      = totalConsumers,
                    AvgConsumption     = avgConsumption,
                    TariffRate         = rate,
                    GrossRevenue       = y1,
                    RebateAmount       = 0,
                    NetRevenue         = y1,
                    Year1Amount        = y1,
                    Year2Amount        = y2,
                    Year3Amount        = y3,
                    Month01 = months[0],  Month02 = months[1],  Month03 = months[2],
                    Month04 = months[3],  Month05 = months[4],  Month06 = months[5],
                    Month07 = months[6],  Month08 = months[7],  Month09 = months[8],
                    Month10 = months[9],  Month11 = months[10], Month12 = months[11],
                    Status             = BillingApprovalStatus.Draft,
                    ScoaItemId         = scoaItemId,
                    ScoaFundId         = scoaFundId,
                    ScoaFunctionId     = scoaFuncId,
                    ScoaRegionId       = scoaRegionId,
                    ScoaCostingId      = scoaCostId,
                    CreatedBy          = actedBy
                };
                projections.Add(projection);
                _db.RevenueProjections.Add(projection);
            }
        }

        await _db.SaveChangesAsync();
        await _audit.LogAsync("RevenueProjection", 0, "Calculated", actedBy,
            $"Generated/updated {projections.Count} GRAP 9 revenue projections for FY {financialYearId}. Warnings: {warnings.Count}");

        return (projections, warnings);
    }

    /// <summary>
    /// Validates that a projection's monthly totals sum to Y1 within ±R1.
    /// Returns null if valid, otherwise an error message.
    /// </summary>
    public static string? ValidateMonthlyTotal(RevenueProjection r)
    {
        var monthSum = r.Month01 + r.Month02 + r.Month03 + r.Month04 + r.Month05 + r.Month06
                     + r.Month07 + r.Month08 + r.Month09 + r.Month10 + r.Month11 + r.Month12;
        if (Math.Abs(monthSum - r.Year1Amount) > 1.00m)
            return $"Monthly totals ({monthSum:C}) do not match Year 1 amount ({r.Year1Amount:C}) within ±R1.";
        return null;
    }

    private static decimal[] GetSeasonality(ServiceType type) => type switch
    {
        ServiceType.Water       => WaterSeasonality,
        ServiceType.Electricity => ElecSeasonality,
        _                       => UniformProfile
    };
}
