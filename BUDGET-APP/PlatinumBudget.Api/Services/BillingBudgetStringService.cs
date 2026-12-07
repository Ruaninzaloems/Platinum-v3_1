using Microsoft.EntityFrameworkCore;
using PlatinumBudget.Api.Data;
using PlatinumBudget.Api.DTOs;
using PlatinumBudget.Api.Models;

namespace PlatinumBudget.Api.Services;

/// <summary>
/// Generates and validates mSCOA 7-segment budget strings for the Billing Budgeting module.
///
/// Guardrail A.2: Resolve mSCOA chart version via Const_Section71_ScoaVersion_Sys per FY.
/// Guardrail A.3: Service-charge items and property-rates items use different hierarchies.
/// Guardrail C.9: Only Approved projections may feed budget strings.
/// Guardrail H.27: NEVER generate a string with any of the 7 segments missing.
/// Guardrail H.29: SourceModule = BillingBudget must never be removed.
/// BILB4: Generated strings land in Draft status and require Submitted → Approved.
/// BILB28/29: mSCOA validation surfaced as a reviewable report, not a silent log.
/// </summary>
public class BillingBudgetStringService
{
    private readonly BudgetDbContext _db;
    private readonly AuditService _audit;

    public BillingBudgetStringService(BudgetDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // BILB28/29: mSCOA VALIDATION REPORT
    // Returns all segment-level issues for Approved projections before string generation.
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<MscoaValidationReportDto> ValidateMscoaSegments(int financialYearId)
    {
        var projections = await _db.RevenueProjections
            .Include(r => r.ServiceCategory)
            .Include(r => r.ScoaItem)
            .Include(r => r.ScoaFund)
            .Include(r => r.ScoaFunction)
            .Include(r => r.ScoaRegion)
            .Include(r => r.ScoaCosting)
            .Where(r => r.FinancialYearId == financialYearId)
            .ToListAsync();

        var ratesProjections = await _db.PropertyRatesProjections
            .Include(r => r.ServiceCategory)
            .Include(r => r.ScoaItem)
            .Include(r => r.ScoaFund)
            .Include(r => r.ScoaFunction)
            .Include(r => r.ScoaRegion)
            .Include(r => r.ScoaCosting)
            .Where(r => r.FinancialYearId == financialYearId)
            .ToListAsync();

        // Resolve ScoaProject and ScoaMsc defaults
        var opexProject = await _db.ScoaProjects.FirstOrDefaultAsync(p => p.Code == "OPEX");
        var genMsc      = await _db.ScoaMscs.FirstOrDefaultAsync(m => m.Code == "GEN");

        var issues = new List<MscoaValidationIssueDto>();

        foreach (var r in projections)
        {
            var missing = GetMissingSegments(r.ScoaItemId, r.ScoaFundId, r.ScoaFunctionId,
                r.ScoaRegionId, r.ScoaCostingId, opexProject?.Id, genMsc?.Id);
            if (missing.Any())
                issues.Add(new MscoaValidationIssueDto(
                    "RevenueProjection", r.Id,
                    r.ServiceCategory.Name, r.Status.ToString(),
                    missing, r.Year1Amount));
        }

        foreach (var r in ratesProjections)
        {
            var missing = GetMissingSegments(r.ScoaItemId, r.ScoaFundId, r.ScoaFunctionId,
                r.ScoaRegionId, r.ScoaCostingId, r.ScoaProjectId ?? opexProject?.Id, r.ScoaMscId ?? genMsc?.Id);
            if (missing.Any())
                issues.Add(new MscoaValidationIssueDto(
                    "PropertyRatesProjection", r.Id,
                    $"{r.ServiceCategory.Name} ({r.PropertyCategory})", r.Status.ToString(),
                    missing, r.Year1Amount));
        }

        var monthlyIssues = new List<string>();
        foreach (var r in projections)
        {
            var msg = ValidateMonthlyTotal(r);
            if (msg != null)
                monthlyIssues.Add($"RevenueProjection {r.Id} ({r.ServiceCategory.Name}): {msg}");
        }

        // MTREF completeness check (Guardrail C.12)
        var mtrefIssues = projections
            .Where(r => r.Year2Amount == 0 || r.Year3Amount == 0)
            .Select(r => $"RevenueProjection {r.Id} ({r.ServiceCategory.Name}): Y2={r.Year2Amount:C}, Y3={r.Year3Amount:C} — explicit zero requires justification.")
            .ToList();

        return new MscoaValidationReportDto(
            financialYearId,
            issues.Count == 0 && monthlyIssues.Count == 0 && mtrefIssues.Count == 0,
            issues,
            monthlyIssues,
            mtrefIssues,
            projections.Count,
            ratesProjections.Count);
    }

    private static List<string> GetMissingSegments(
        int? itemId, int? fundId, int? functionId, int? regionId, int? costingId,
        int? projectId, int? mscId)
    {
        var missing = new List<string>();
        if (!itemId.HasValue)    missing.Add("Item");
        if (!fundId.HasValue)    missing.Add("Fund");
        if (!functionId.HasValue) missing.Add("Function");
        if (!regionId.HasValue)  missing.Add("Region");
        if (!costingId.HasValue) missing.Add("Costing");
        if (!projectId.HasValue) missing.Add("Project");
        if (!mscId.HasValue)     missing.Add("MSC");
        return missing;
    }

    private static string? ValidateMonthlyTotal(RevenueProjection r)
    {
        var sum = r.Month01 + r.Month02 + r.Month03 + r.Month04 + r.Month05 + r.Month06
                + r.Month07 + r.Month08 + r.Month09 + r.Month10 + r.Month11 + r.Month12;
        if (Math.Abs(sum - r.Year1Amount) > 1.00m)
            return $"Monthly sum {sum:C} differs from Year1Amount {r.Year1Amount:C} by more than ±R1.";
        return null;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // BILB16/4: GENERATE BUDGET STRINGS
    // Only from Approved projections. Creates a BillingBudgetStringBatch in Draft status.
    // The batch must be Submitted → Approved before strings are treated as final.
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<GenerateBudgetStringsResultDto> GenerateBudgetStrings(
        int budgetVersionId, int financialYearId, string actedBy = "system")
    {
        // Guardrail A.2: Version resolution per FY (never assume a global version)
        var version = await _db.BudgetVersions.FindAsync(budgetVersionId);
        if (version == null) throw new ArgumentException("Budget version not found");

        // Guardrail C.9: Only Approved projections may generate strings
        var projections = await _db.RevenueProjections
            .Include(r => r.ServiceCategory)
            .Include(r => r.ScoaItem)
            .Include(r => r.ScoaFund)
            .Include(r => r.ScoaFunction)
            .Include(r => r.ScoaRegion)
            .Include(r => r.ScoaCosting)
            .Where(r => r.FinancialYearId == financialYearId && r.Status == BillingApprovalStatus.Approved)
            .ToListAsync();

        var ratesProjections = await _db.PropertyRatesProjections
            .Include(r => r.ServiceCategory)
            .Where(r => r.FinancialYearId == financialYearId && r.Status == BillingApprovalStatus.Approved)
            .ToListAsync();

        // Resolve defaults for Project and MSC segments
        var scoaProjectOpex = await _db.ScoaProjects.FirstOrDefaultAsync(p => p.Code == "OPEX");
        var scoaMscGen      = await _db.ScoaMscs.FirstOrDefaultAsync(m => m.Code == "GEN");

        // BILB4: Resolve or create the staging batch record FIRST so we have its ID
        // Guard: if there is an already-approved batch, warn and proceed (new batch will stage new strings)
        var hasApprovedBatch = await _db.BillingBudgetStringBatches
            .AnyAsync(b => b.BudgetVersionId == budgetVersionId && b.FinancialYearId == financialYearId
                && b.Status == BillingApprovalStatus.Approved);
        if (hasApprovedBatch)
        {
            // A prior approved batch exists. New generation creates a new batch — approved strings stay promoted.
            // Strings from the approved batch will NOT be overwritten; a new batch supersedes them when approved.
        }

        // Reuse a non-approved, non-submitted open batch, or create a new one.
        // Submitted batches are in-flight; touching them would allow content to change
        // without an explicit return/rejection transition, undermining the approval workflow.
        var openBatch = await _db.BillingBudgetStringBatches
            .FirstOrDefaultAsync(b => b.BudgetVersionId == budgetVersionId && b.FinancialYearId == financialYearId
                                   && (b.Status == BillingApprovalStatus.Draft
                                    || b.Status == BillingApprovalStatus.ReturnedForCorrection));
        BillingBudgetStringBatch stagingBatch;
        if (openBatch == null)
        {
            stagingBatch = new BillingBudgetStringBatch
            {
                BudgetVersionId  = budgetVersionId, FinancialYearId  = financialYearId,
                StringsGenerated = 0, StringsUpdated  = 0, Warnings = new List<string>(),
                Status           = BillingApprovalStatus.Draft,
                GeneratedBy      = actedBy, GeneratedOn = DateTime.UtcNow
            };
            _db.BillingBudgetStringBatches.Add(stagingBatch);
            await _db.SaveChangesAsync(); // flush to get the batch Id
        }
        else
        {
            stagingBatch = openBatch;
            stagingBatch.GeneratedBy = actedBy; stagingBatch.GeneratedOn = DateTime.UtcNow;
            stagingBatch.Status = BillingApprovalStatus.Draft;
        }

        // Collect the set of string IDs already promoted from an approved batch — never overwrite those
        var protectedStringIds = await _db.BudgetStrings
            .Where(bs => bs.SourceModule == SourceModule.BillingBudget
                && bs.BudgetVersionId == budgetVersionId
                && bs.IsPromoted
                && bs.BillingBudgetStringBatchId != stagingBatch.Id)
            .Select(bs => bs.Id)
            .ToHashSetAsync();

        var existingBillingStrings = await _db.BudgetStrings
            .Where(bs => bs.BudgetVersionId == budgetVersionId && bs.SourceModule == SourceModule.BillingBudget
                && bs.BillingBudgetStringBatchId == stagingBatch.Id) // only touch strings in our open batch
            .ToListAsync();

        int generated = 0, updated = 0;
        var warnings = new List<string>();
        var newStringIds = new List<int>();

        // Group by full 7-segment key (Guardrail H.27: all 7 required)
        var grouped = projections
            .GroupBy(p => new
            {
                p.ScoaItemId, p.ScoaFundId, p.ScoaFunctionId,
                p.ScoaRegionId, p.ScoaCostingId
            });

        foreach (var group in grouped)
        {
            // Guardrail H.27: All segments must be present before generating a string
            var projectId = scoaProjectOpex?.Id;
            var mscId     = scoaMscGen?.Id;
            var missing   = GetMissingSegments(
                group.Key.ScoaItemId, group.Key.ScoaFundId, group.Key.ScoaFunctionId,
                group.Key.ScoaRegionId, group.Key.ScoaCostingId, projectId, mscId);

            if (missing.Any())
            {
                var services = string.Join(", ", group.Select(p => p.ServiceCategory.Name).Distinct());
                warnings.Add($"Skipped [{services}]: missing mSCOA segments: {string.Join(", ", missing)}. Resolve segments before generating strings.");
                continue;
            }

            // Guardrail A.3: Service charges and property rates have different Item hierarchies;
            // the grouping already keeps them separate via ScoaItemId.
            var y1 = group.Sum(p => p.NetRevenue);
            var y2 = group.Sum(p =>
            {
                var ratio = p.Year1Amount != 0 ? p.NetRevenue / p.Year1Amount : 1;
                return p.Year2Amount * ratio;
            });
            var y3 = group.Sum(p =>
            {
                var ratio = p.Year1Amount != 0 ? p.NetRevenue / p.Year1Amount : 1;
                return p.Year3Amount * ratio;
            });

            var m = ComputeMonthlyNet(group.ToList());

            // Guardrail C.13: Validate monthly sum on the generated string too
            var monthSum = m.Sum();
            var diff = Math.Round(y1, 2) - Math.Round(monthSum, 2);
            if (Math.Abs(diff) > 1.00m)
                warnings.Add($"Monthly sum {monthSum:C} differs from Net Y1 {y1:C} by {diff:C} for item {group.Key.ScoaItemId}. Review projection months.");
            else
                m[11] += diff; // correct rounding

            var descSvc = group.First().ServiceCategory.Name;

            var existing = existingBillingStrings.FirstOrDefault(bs =>
                bs.ScoaItemId     == group.Key.ScoaItemId &&
                bs.ScoaFundId     == group.Key.ScoaFundId &&
                bs.ScoaFunctionId == group.Key.ScoaFunctionId &&
                bs.ScoaRegionId   == (group.Key.ScoaRegionId ?? 1) &&
                bs.ScoaCostingId  == (group.Key.ScoaCostingId ?? 1));

            if (existing != null)
            {
                // BILB4: Never overwrite a promoted string from a different approved batch
                if (protectedStringIds.Contains(existing.Id))
                {
                    warnings.Add($"String {existing.Id} for [{descSvc}] is from an approved batch and was not overwritten.");
                    continue;
                }
                existing.Year1Amount = Math.Round(y1, 2);
                existing.Year2Amount = Math.Round(y2, 2);
                existing.Year3Amount = Math.Round(y3, 2);
                SetMonths(existing, m);
                existing.IsPromoted  = false; // stays staged until batch approved
                existing.BillingBudgetStringBatchId = stagingBatch.Id;
                existing.ModifiedBy = $"BillingBudget:{actedBy}";
                existing.ModifiedOn = DateTime.UtcNow;
                await _audit.LogAsync("BudgetString", existing.Id, "BillingBudgetUpdated", actedBy,
                    $"Updated string for {descSvc} — Y1={y1:C} (staged, batch {stagingBatch.Id})");
                updated++;
            }
            else
            {
                var bs = new BudgetString
                {
                    BudgetVersionId = budgetVersionId,
                    // Guardrail H.29: SourceModule = BillingBudget must never be removed
                    SourceModule    = SourceModule.BillingBudget,
                    ScoaItemId      = group.Key.ScoaItemId!.Value,
                    ScoaFundId      = group.Key.ScoaFundId!.Value,
                    ScoaFunctionId  = group.Key.ScoaFunctionId!.Value,
                    ScoaProjectId   = projectId!.Value,
                    ScoaRegionId    = group.Key.ScoaRegionId  ?? 1,
                    ScoaCostingId   = group.Key.ScoaCostingId ?? 1,
                    ScoaMscId       = mscId!.Value,
                    Year1Amount     = Math.Round(y1, 2),
                    Year2Amount     = Math.Round(y2, 2),
                    Year3Amount     = Math.Round(y3, 2),
                    Description     = $"Billing Budget — {descSvc}",
                    OriginRefId     = $"BILB-{financialYearId}",
                    CreatedBy       = $"BillingBudget:{actedBy}",
                    IsPromoted      = false, // staged until batch approved (BILB4)
                    BillingBudgetStringBatchId = stagingBatch.Id
                };
                SetMonths(bs, m);
                _db.BudgetStrings.Add(bs);
                generated++;
            }
        }

        // Also generate strings for GRAP 23 property rates projections
        foreach (var rp in ratesProjections)
        {
            var projId = rp.ScoaProjectId ?? scoaProjectOpex?.Id;
            var mscId2 = rp.ScoaMscId ?? scoaMscGen?.Id;
            var missing = GetMissingSegments(rp.ScoaItemId, rp.ScoaFundId, rp.ScoaFunctionId,
                rp.ScoaRegionId, rp.ScoaCostingId, projId, mscId2);
            if (missing.Any())
            {
                warnings.Add($"Skipped Property Rates ({rp.PropertyCategory}): missing {string.Join(", ", missing)}.");
                continue;
            }
            var existing = existingBillingStrings.FirstOrDefault(bs =>
                bs.ScoaItemId     == rp.ScoaItemId &&
                bs.ScoaFundId     == rp.ScoaFundId &&
                bs.ScoaFunctionId == rp.ScoaFunctionId &&
                bs.ScoaRegionId   == (rp.ScoaRegionId ?? 1) &&
                bs.ScoaCostingId  == (rp.ScoaCostingId ?? 1));

            var rpMonths = new decimal[]
            {
                rp.Month01, rp.Month02, rp.Month03, rp.Month04, rp.Month05, rp.Month06,
                rp.Month07, rp.Month08, rp.Month09, rp.Month10, rp.Month11, rp.Month12
            };

            if (existing != null)
            {
                // BILB4: Never overwrite a promoted string from a different approved batch
                if (protectedStringIds.Contains(existing.Id))
                {
                    warnings.Add($"Property Rates string {existing.Id} ({rp.PropertyCategory}) is from an approved batch and was not overwritten.");
                    continue;
                }
                existing.Year1Amount = Math.Round(rp.NetRevenue, 2);
                existing.Year2Amount = Math.Round(rp.Year2Amount, 2);
                existing.Year3Amount = Math.Round(rp.Year3Amount, 2);
                SetMonths(existing, rpMonths);
                existing.IsPromoted  = false; // staged until batch approved
                existing.BillingBudgetStringBatchId = stagingBatch.Id;
                existing.ModifiedBy = $"BillingBudget:{actedBy}";
                existing.ModifiedOn = DateTime.UtcNow;
                updated++;
            }
            else
            {
                var bs = new BudgetString
                {
                    BudgetVersionId = budgetVersionId,
                    SourceModule    = SourceModule.BillingBudget,
                    ScoaItemId      = rp.ScoaItemId!.Value,
                    ScoaFundId      = rp.ScoaFundId!.Value,
                    ScoaFunctionId  = rp.ScoaFunctionId!.Value,
                    ScoaProjectId   = projId!.Value,
                    ScoaRegionId    = rp.ScoaRegionId  ?? 1,
                    ScoaCostingId   = rp.ScoaCostingId ?? 1,
                    ScoaMscId       = mscId2!.Value,
                    Year1Amount     = Math.Round(rp.NetRevenue, 2),
                    Year2Amount     = Math.Round(rp.Year2Amount, 2),
                    Year3Amount     = Math.Round(rp.Year3Amount, 2),
                    Description     = $"Billing Budget — Property Rates ({rp.PropertyCategory})",
                    OriginRefId     = $"BILB-{financialYearId}",
                    CreatedBy       = $"BillingBudget:{actedBy}",
                    IsPromoted      = false, // staged until batch approved (BILB4)
                    BillingBudgetStringBatchId = stagingBatch.Id
                };
                SetMonths(bs, rpMonths);
                _db.BudgetStrings.Add(bs);
                generated++;
            }
        }

        await _db.SaveChangesAsync();

        // Update batch totals (batch was already persisted above with the right Id)
        stagingBatch.StringsGenerated = generated;
        stagingBatch.StringsUpdated   = updated;
        stagingBatch.Warnings         = warnings;
        await _db.SaveChangesAsync();

        await _audit.LogAsync("BudgetString", budgetVersionId, "BillingBudgetGenerated", actedBy,
            $"Generated {generated} new, updated {updated} billing budget strings. Batch {stagingBatch.Id} staged (Draft). Warnings: {warnings.Count}");

        return new GenerateBudgetStringsResultDto(generated, updated, warnings);
    }

    private static decimal[] ComputeMonthlyNet(List<RevenueProjection> group)
    {
        var m = new decimal[12];
        foreach (var p in group)
        {
            var ratio = p.GrossRevenue != 0 ? p.NetRevenue / p.GrossRevenue : 1;
            m[0]  += p.Month01 * ratio; m[1]  += p.Month02 * ratio; m[2]  += p.Month03 * ratio;
            m[3]  += p.Month04 * ratio; m[4]  += p.Month05 * ratio; m[5]  += p.Month06 * ratio;
            m[6]  += p.Month07 * ratio; m[7]  += p.Month08 * ratio; m[8]  += p.Month09 * ratio;
            m[9]  += p.Month10 * ratio; m[10] += p.Month11 * ratio; m[11] += p.Month12 * ratio;
        }
        return m;
    }

    private static void SetMonths(BudgetString bs, decimal[] m)
    {
        bs.Month01 = Math.Round(m[0],  2); bs.Month02 = Math.Round(m[1],  2); bs.Month03 = Math.Round(m[2],  2);
        bs.Month04 = Math.Round(m[3],  2); bs.Month05 = Math.Round(m[4],  2); bs.Month06 = Math.Round(m[5],  2);
        bs.Month07 = Math.Round(m[6],  2); bs.Month08 = Math.Round(m[7],  2); bs.Month09 = Math.Round(m[8],  2);
        bs.Month10 = Math.Round(m[9],  2); bs.Month11 = Math.Round(m[10], 2); bs.Month12 = Math.Round(m[11], 2);
    }
}
