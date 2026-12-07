using Microsoft.EntityFrameworkCore;
using PlatinumBudget.Api.Data;
using PlatinumBudget.Api.Models;

namespace PlatinumBudget.Api.Services;

/// <summary>
/// Handles the NT Cost-Reflective Tariff methodology (BILB12).
/// Implements the bottom-up fixed-cost-per-customer + variable-cost-per-unit build-up.
///
/// Guardrail D.15: Where a tariff is unaffordable, a TariffImplementationPlan is required
/// before the model can be Approved.
/// </summary>
public class CostReflectiveTariffService
{
    private readonly BudgetDbContext _db;
    private readonly AuditService _audit;

    public CostReflectiveTariffService(BudgetDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    /// <summary>
    /// Calculates derived cost-reflective values from the input fields on the model.
    /// Fixed-cost-per-customer and variable-cost-per-unit are derived from expenditure
    /// required minus grant allocation, split by customer count and volume.
    /// </summary>
    public void Calculate(CostReflectiveTariffModel model)
    {
        // Net revenue required after grants
        model.NetRevenueRequired = Math.Max(0, model.ExpenditureRequired - model.GrantAllocated);

        // Split: 40% fixed (customer-related), 60% variable (volume-related) — NT Tariff Tool default
        // Municipalities may adjust this ratio; captured via AffordabilityNote
        var fixedPortion    = model.NetRevenueRequired * 0.40m;
        var variablePortion = model.NetRevenueRequired * 0.60m;

        model.FixedCostPerCustomer = model.NewYearCustomers > 0
            ? Math.Round(fixedPortion / model.NewYearCustomers / 12, 4)   // monthly per customer
            : 0;

        model.VariableCostPerUnit = model.NewYearVolume > 0
            ? Math.Round(variablePortion / model.NewYearVolume, 4)
            : 0;

        // Cost-reflective tariff revenue required per unit sold
        model.TariffRevenueRequired = model.NetRevenueRequired;

        // Affordability: compare required revenue against what would be collected at current tariff volumes
        // RevenueGap is positive when required > projected at current consumption
        // This is informational; the preparer sets IsAffordable based on the gap
        var projectedAtCost = (model.FixedCostPerCustomer * model.NewYearCustomers * 12)
                            + (model.VariableCostPerUnit * model.NewYearVolume);
        model.RevenueGap = Math.Round(model.TariffRevenueRequired - projectedAtCost, 2);

        // Auto-set affordability flag if gap > 20% of requirement
        if (model.TariffRevenueRequired > 0)
        {
            var gapRatio = Math.Abs(model.RevenueGap) / model.TariffRevenueRequired;
            if (gapRatio > 0.20m) model.IsAffordable = false;
        }
    }

    /// <summary>
    /// Validates that an unaffordable tariff model has a complete phased implementation plan
    /// before it can be submitted for approval (Guardrail D.15).
    /// </summary>
    public async Task<List<string>> ValidateBeforeSubmit(int modelId)
    {
        var errors = new List<string>();
        var model = await _db.CostReflectiveTariffModels
            .Include(m => m.ImplementationPlans)
            .FirstOrDefaultAsync(m => m.Id == modelId);
        if (model == null) { errors.Add("Model not found."); return errors; }

        if (!model.IsAffordable && !model.ImplementationPlans.Any())
            errors.Add("This tariff is assessed as unaffordable but has no phased implementation plan. " +
                       "Add at least one TariffImplementationPlan before submitting.");

        if (!model.IsAffordable && model.ImplementationPlans.Any())
        {
            var hasJustification = model.ImplementationPlans.All(p => !string.IsNullOrWhiteSpace(p.AffordabilityJustification));
            if (!hasJustification)
                errors.Add("All phases in the implementation plan must have an AffordabilityJustification.");
        }

        if (model.ExpenditureRequired <= 0)
            errors.Add("ExpenditureRequired must be > 0. Populate from the expenditure submodule.");

        return errors;
    }

    public async Task<CostReflectiveTariffModel> CreateOrUpdateModel(
        int serviceCategoryId, int financialYearId, CostReflectiveTariffModel input, string actedBy = "system")
    {
        // Idempotent: one model per service/FY
        var existing = await _db.CostReflectiveTariffModels
            .Include(m => m.ImplementationPlans)
            .FirstOrDefaultAsync(m => m.ServiceCategoryId == serviceCategoryId && m.FinancialYearId == financialYearId);

        if (existing != null && existing.Status == BillingApprovalStatus.Approved)
            throw new InvalidOperationException("Cannot overwrite an Approved cost-reflective tariff model. Create a new version.");

        if (existing != null)
        {
            existing.BaseYearCustomers         = input.BaseYearCustomers;
            existing.NewYearCustomers          = input.NewYearCustomers;
            existing.BaseYearVolume            = input.BaseYearVolume;
            existing.NewYearVolume             = input.NewYearVolume;
            existing.ReturnFlowPercent         = input.ReturnFlowPercent;
            existing.WastewaterTreatedVolume   = input.WastewaterTreatedVolume;
            existing.NetworkDemandKva          = input.NetworkDemandKva;
            existing.ExpenditureRequired       = input.ExpenditureRequired;
            existing.GrantAllocated            = input.GrantAllocated;
            existing.AffordabilityNote         = input.AffordabilityNote;
            existing.ModifiedBy                = actedBy;
            existing.ModifiedOn                = DateTime.UtcNow;
            Calculate(existing);
            await _db.SaveChangesAsync();
            await _audit.LogAsync("CostReflectiveTariffModel", existing.Id, "Updated", actedBy,
                $"Model for service {serviceCategoryId} / FY {financialYearId} updated. RevenueGap={existing.RevenueGap:C}");
            return existing;
        }
        else
        {
            var model = new CostReflectiveTariffModel
            {
                ServiceCategoryId        = serviceCategoryId,
                FinancialYearId          = financialYearId,
                BaseYearCustomers        = input.BaseYearCustomers,
                NewYearCustomers         = input.NewYearCustomers,
                BaseYearVolume           = input.BaseYearVolume,
                NewYearVolume            = input.NewYearVolume,
                ReturnFlowPercent        = input.ReturnFlowPercent,
                WastewaterTreatedVolume  = input.WastewaterTreatedVolume,
                NetworkDemandKva         = input.NetworkDemandKva,
                ExpenditureRequired      = input.ExpenditureRequired,
                GrantAllocated           = input.GrantAllocated,
                AffordabilityNote        = input.AffordabilityNote,
                Status                   = BillingApprovalStatus.Draft,
                CreatedBy                = actedBy
            };
            Calculate(model);
            _db.CostReflectiveTariffModels.Add(model);
            await _db.SaveChangesAsync();
            await _audit.LogAsync("CostReflectiveTariffModel", model.Id, "Created", actedBy,
                $"Cost-reflective model for service {serviceCategoryId} / FY {financialYearId}. RevenueGap={model.RevenueGap:C}, Affordable={model.IsAffordable}");
            return model;
        }
    }
}
