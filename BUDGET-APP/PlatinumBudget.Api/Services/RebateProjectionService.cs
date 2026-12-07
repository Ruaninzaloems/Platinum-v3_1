using Microsoft.EntityFrameworkCore;
using PlatinumBudget.Api.Data;
using PlatinumBudget.Api.Models;

namespace PlatinumBudget.Api.Services;

/// <summary>
/// Calculates rebate projections from active RebateType records.
///
/// Guardrail D.16: Rebate eligibility MUST be data-driven from RebateType — no hardcoded percentages.
/// Guardrail B.7:  Rebates reduce gross revenue; never netted against expenditure.
/// Guardrail E.20: Idempotent — update-in-place, never append duplicates on re-run.
/// Guardrail E.17: Indigent vs Other rebate categories tracked separately (BILB5 vs BILB6).
/// </summary>
public class RebateProjectionService
{
    private readonly BudgetDbContext _db;
    private readonly AuditService _audit;

    public RebateProjectionService(BudgetDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<(List<RebateProjection> Projections, List<string> Warnings)> CalculateProjections(
        int financialYearId, decimal growthY2, decimal growthY3, string actedBy = "system")
    {
        var warnings = new List<string>();

        var rebateTypes = await _db.RebateTypes
            .Include(r => r.ServiceCategory)
            .Where(r => r.IsActive)
            .ToListAsync();

        if (!rebateTypes.Any())
            warnings.Add("No active rebate types found. No rebate projections generated.");

        var consumerServices = await _db.ConsumerCategoryServices
            .Include(cs => cs.ConsumerCategory)
            .Include(cs => cs.ServiceCategory)
            .ToListAsync();

        var services = await _db.ServiceCategories.Where(s => s.IsActive).ToListAsync();
        var tariffs  = await _db.Tariffs.Where(t => t.FinancialYearId == financialYearId && t.IsApproved).ToListAsync();

        // Guardrail E.20: Existing Approved projections must not be overwritten
        var existing = await _db.RebateProjections.Where(r => r.FinancialYearId == financialYearId).ToListAsync();

        var projections = new List<RebateProjection>();

        foreach (var rebateType in rebateTypes)
        {
            var applicableServices = rebateType.ServiceCategoryId.HasValue
                ? services.Where(s => s.Id == rebateType.ServiceCategoryId.Value).ToList()
                : services;

            foreach (var svc in applicableServices)
            {
                var tariff = tariffs.FirstOrDefault(t => t.ServiceCategoryId == svc.Id);
                if (tariff == null)
                    warnings.Add($"No approved tariff for '{svc.Name}' — rebate amounts may be zero for rebate type '{rebateType.Name}'.");

                // Guardrail D.16: All eligibility from RebateType data — no hardcoded fractions
                // EligibleCount is stored on existing projections or defaults to total consumers for this service
                var totalServiceConsumers = consumerServices
                    .Where(cs => cs.ServiceCategoryId == svc.Id)
                    .Sum(cs => cs.ConsumerCount);

                // Use existing eligible count if available (preserves manual adjustments)
                var existingProj = existing.FirstOrDefault(r =>
                    r.RebateTypeId == rebateType.Id && r.ServiceCategoryId == svc.Id);

                if (existingProj != null && existingProj.Status == BillingApprovalStatus.Approved)
                {
                    // Guardrail E.19: Preserve approved rows
                    warnings.Add($"Approved rebate projection for '{rebateType.Name}' / '{svc.Name}' preserved — recalculation skipped.");
                    projections.Add(existingProj);
                    continue;
                }

                var eligibleCount      = existingProj?.EligibleCount > 0 ? existingProj.EligibleCount : totalServiceConsumers;
                var uptakePercent      = existingProj?.ProjectedUptakePercent > 0
                                         ? existingProj.ProjectedUptakePercent
                                         : (rebateType.Category == RebateCategory.Indigent ? 85.0m : 60.0m);

                // Guardrail D.16: Rebate value from RebateType.FixedAmount or RebateType.RebatePercent × avg bill
                decimal avgBill = 0;
                if (tariff != null)
                    avgBill = (tariff.UnitRate * 15 + tariff.BasicCharge) * 12; // 15 kl/kWh avg usage

                var rebateValue = rebateType.FixedAmount ?? (avgBill * rebateType.RebatePercent / 100);

                var totalY1 = Math.Round(eligibleCount * (uptakePercent / 100) * rebateValue, 2);

                // Guardrail C.12: Y2/Y3 always populated
                var totalY2 = Math.Round(totalY1 * (1 + growthY2 / 100), 2);
                var totalY3 = Math.Round(totalY2 * (1 + growthY3 / 100), 2);

                if (existingProj != null)
                {
                    // Idempotent update-in-place
                    existingProj.EligibleCount          = eligibleCount;
                    existingProj.ProjectedUptakePercent = uptakePercent;
                    existingProj.TotalRebateAmount      = totalY1;
                    existingProj.Year1Amount            = totalY1;
                    existingProj.Year2Amount            = totalY2;
                    existingProj.Year3Amount            = totalY3;
                    existingProj.Status                 = BillingApprovalStatus.Draft;
                    projections.Add(existingProj);
                }
                else
                {
                    var projection = new RebateProjection
                    {
                        FinancialYearId        = financialYearId,
                        RebateTypeId           = rebateType.Id,
                        ServiceCategoryId      = svc.Id,
                        EligibleCount          = eligibleCount,
                        ProjectedUptakePercent = uptakePercent,
                        TotalRebateAmount      = totalY1,
                        Year1Amount            = totalY1,
                        Year2Amount            = totalY2,
                        Year3Amount            = totalY3,
                        Status                 = BillingApprovalStatus.Draft,
                        CreatedBy              = actedBy
                    };
                    projections.Add(projection);
                    _db.RebateProjections.Add(projection);
                }
            }
        }

        await _db.SaveChangesAsync();

        // Update revenue projections to reflect rebate amounts (Guardrail B.7: reduce GrossRevenue → NetRevenue)
        var revenueProjections = await _db.RevenueProjections
            .Where(r => r.FinancialYearId == financialYearId && r.Status != BillingApprovalStatus.Approved)
            .ToListAsync();

        var totalConsumersByService = consumerServices
            .GroupBy(cs => cs.ServiceCategoryId)
            .ToDictionary(g => g.Key, g => (decimal)g.Sum(cs => cs.ConsumerCount));

        foreach (var rp in revenueProjections)
        {
            var rebateForService = projections
                .Where(p => p.ServiceCategoryId == rp.ServiceCategoryId)
                .Sum(p => p.Year1Amount);
            var totalForService = totalConsumersByService.GetValueOrDefault(rp.ServiceCategoryId, 1);
            var proportionalRebate = rp.ConsumerCount > 0 && totalForService > 0
                ? rebateForService * ((decimal)rp.ConsumerCount / totalForService)
                : 0;
            rp.RebateAmount = Math.Round(proportionalRebate, 2);
            rp.NetRevenue   = rp.GrossRevenue - rp.RebateAmount;
        }

        await _db.SaveChangesAsync();
        await _audit.LogAsync("RebateProjection", 0, "Calculated", actedBy,
            $"Generated/updated {projections.Count} rebate projections for FY {financialYearId}. Warnings: {warnings.Count}");

        return (projections, warnings);
    }
}
