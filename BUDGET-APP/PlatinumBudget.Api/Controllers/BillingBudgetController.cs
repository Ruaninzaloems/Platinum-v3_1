using CsvHelper;
using CsvHelper.Configuration;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PlatinumBudget.Api.Data;
using PlatinumBudget.Api.DTOs;
using PlatinumBudget.Api.Models;
using PlatinumBudget.Api.Services;
using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PlatinumBudget.Api.Controllers;

[ApiController]
[Route("api/billing")]
public class BillingBudgetController : BudgetControllerBase
{
    private readonly BudgetDbContext _db;
    private readonly TariffModellingService _tariffService;
    private readonly RevenueProjectionService _revenueService;
    private readonly RebateProjectionService _rebateService;
    private readonly BillingBudgetStringService _stringService;
    private readonly CostReflectiveTariffService _costReflectiveService;
    private readonly AuditService _audit;
    private readonly IActorProvider _actorProvider;

    public BillingBudgetController(
        BudgetDbContext db,
        TariffModellingService tariffService,
        RevenueProjectionService revenueService,
        RebateProjectionService rebateService,
        BillingBudgetStringService stringService,
        CostReflectiveTariffService costReflectiveService,
        AuditService audit,
        IActorProvider actorProvider)
        : base(actorProvider)
    {
        _db = db;
        _tariffService = tariffService;
        _revenueService = revenueService;
        _rebateService = rebateService;
        _stringService = stringService;
        _costReflectiveService = costReflectiveService;
        _audit = audit;
        _actorProvider = actorProvider;
    }

    // ═══════════════════════════════════════════════════════════════════════
    // SERVICE CATEGORIES
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("service-categories")]
    public async Task<IActionResult> GetServiceCategories()
    {
        var categories = await _db.ServiceCategories
            .Include(s => s.Tariffs)
            .OrderBy(s => s.Code)
            .Select(s => new ServiceCategoryDto(s.Id, s.Code, s.Name, s.Type.ToString(), s.MeasurementUnit, s.IsActive, s.Tariffs.Count))
            .ToListAsync();
        return Ok(categories);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // TARIFFS
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("tariffs")]
    public async Task<IActionResult> GetTariffs([FromQuery] int? serviceCategoryId, [FromQuery] string? propertyCategory, [FromQuery] int? financialYearId)
    {
        var query = _db.Tariffs.Include(t => t.ServiceCategory).AsQueryable();
        if (serviceCategoryId.HasValue) query = query.Where(t => t.ServiceCategoryId == serviceCategoryId);
        if (!string.IsNullOrEmpty(propertyCategory) && Enum.TryParse<PropertyCategory>(propertyCategory, true, out var pc)) query = query.Where(t => t.PropertyCategory == pc);
        if (financialYearId.HasValue) query = query.Where(t => t.FinancialYearId == financialYearId);

        var tariffs = await query.OrderBy(t => t.ServiceCategoryId).ThenBy(t => t.PropertyCategory)
            .Select(t => new TariffDto(t.Id, t.ServiceCategoryId, t.ServiceCategory.Name, t.Name, t.PropertyCategory.ToString(), t.TariffType.ToString(), t.BasicCharge, t.UnitRate, t.BlockStart, t.BlockEnd, t.EffectiveFrom, t.EffectiveTo, t.IsApproved, t.FinancialYearId))
            .ToListAsync();
        return Ok(tariffs);
    }

    [HttpPost("tariffs")]
    public async Task<IActionResult> CreateTariff([FromBody] CreateTariffDto dto)
    {
        if (!Enum.TryParse<PropertyCategory>(dto.PropertyCategory, true, out var pc)) return BadRequest("Invalid property category");
        if (!Enum.TryParse<TariffType>(dto.TariffType, true, out var tt)) return BadRequest("Invalid tariff type");

        var tariff = new Tariff
        {
            ServiceCategoryId = dto.ServiceCategoryId, Name = dto.Name,
            PropertyCategory = pc, TariffType = tt,
            BasicCharge = dto.BasicCharge, UnitRate = dto.UnitRate,
            BlockStart = dto.BlockStart, BlockEnd = dto.BlockEnd,
            EffectiveFrom = dto.EffectiveFrom, EffectiveTo = dto.EffectiveTo,
            FinancialYearId = dto.FinancialYearId, IsApproved = true
        };
        _db.Tariffs.Add(tariff);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("Tariff", tariff.Id, "Created", GetCurrentActor(), $"Tariff '{dto.Name}' created");
        return Ok(tariff.Id);
    }

    [HttpPut("tariffs/{id}")]
    public async Task<IActionResult> UpdateTariff(int id, [FromBody] UpdateTariffDto dto)
    {
        var tariff = await _db.Tariffs.FindAsync(id);
        if (tariff == null) return NotFound();
        if (dto.Name != null) tariff.Name = dto.Name;
        if (dto.BasicCharge.HasValue) tariff.BasicCharge = dto.BasicCharge.Value;
        if (dto.UnitRate.HasValue) tariff.UnitRate = dto.UnitRate.Value;
        if (dto.BlockStart.HasValue) tariff.BlockStart = dto.BlockStart;
        if (dto.BlockEnd.HasValue) tariff.BlockEnd = dto.BlockEnd;
        if (dto.EffectiveFrom.HasValue) tariff.EffectiveFrom = dto.EffectiveFrom.Value;
        if (dto.EffectiveTo.HasValue) tariff.EffectiveTo = dto.EffectiveTo;
        if (dto.IsApproved.HasValue) tariff.IsApproved = dto.IsApproved.Value;
        if (dto.PropertyCategory != null && Enum.TryParse<PropertyCategory>(dto.PropertyCategory, true, out var pc)) tariff.PropertyCategory = pc;
        if (dto.TariffType != null && Enum.TryParse<TariffType>(dto.TariffType, true, out var tt)) tariff.TariffType = tt;
        tariff.ModifiedBy = GetCurrentActor(); tariff.ModifiedOn = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("Tariff", id, "Updated", GetCurrentActor(), $"Tariff '{tariff.Name}' updated");
        return Ok();
    }

    // ═══════════════════════════════════════════════════════════════════════
    // TARIFF SCENARIOS
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("tariff-scenarios")]
    public async Task<IActionResult> GetTariffScenarios([FromQuery] int? financialYearId)
    {
        var query = _db.TariffScenarios.Include(s => s.Lines).Include(s => s.FinancialYear).AsQueryable();
        if (financialYearId.HasValue) query = query.Where(s => s.FinancialYearId == financialYearId);

        var rawScenarios = await query.OrderByDescending(s => s.CreatedOn).ToListAsync();

        var a4Codes = new[] { "0300", "0400", "0500", "0600", "1800" };
        var uniqueFyTexts = rawScenarios.Select(s => s.FinancialYear.YearCode).Distinct().ToList();
        var fyBudgetMap = new Dictionary<string, decimal>();

        foreach (var fyText in uniqueFyTexts)
        {
            var startYear = fyText.Split('/')[0].Trim();
            var versionRow = await _db.Const_Section71_ScoaVersion_Sys
                .Where(v => v.ScoaVersionEnabled && v.ScoaVersionYearStart == startYear).FirstOrDefaultAsync();
            if (versionRow == null) { fyBudgetMap[fyText] = 0; continue; }

            var scoaVersion = versionRow.ScoaVersionDesc!;
            var longCodes = await _db.Section71_NTMapping
                .Where(m => m.A1ScheduleSheet == "A4" && a4Codes.Contains(m.A1ScheduleCode) && m.ScoaVersion == scoaVersion)
                .Select(m => m.AccountNumberLongCode).Distinct().ToListAsync();
            if (!longCodes.Any()) { fyBudgetMap[fyText] = 0; continue; }

            var scoaIds = await _db.ConstScoaStructureConsolidated
                .Where(s => s.FinYearText == fyText && longCodes.Contains(s.ScoaCode))
                .Select(s => s.ScoaID).Distinct().ToListAsync();
            if (!scoaIds.Any()) { fyBudgetMap[fyText] = 0; continue; }

            var year1Total = await (
                from pi in _db.Plan_ProjectItem
                let effectiveId = _db.Plan_ProjectScoaItem
                    .Where(psi => psi.ProjectID == pi.ProjectID).Select(psi => (int?)psi.ScoaItemID).FirstOrDefault() ?? pi.SCOAItemID
                where scoaIds.Contains(effectiveId)
                select (decimal?)(pi.BudgetAmount ?? 0)
            ).SumAsync() ?? 0;

            fyBudgetMap[fyText] = Math.Abs(year1Total);
        }

        var scenarios = rawScenarios.Select(s =>
        {
            var currentRevenue = fyBudgetMap.GetValueOrDefault(s.FinancialYear.YearCode, 0);
            var projectedRevenue = currentRevenue * (1 + s.BaseIncreasePercentage / 100);
            var variance = projectedRevenue - currentRevenue;
            return new TariffScenarioSummaryDto(s.Id, s.Name, s.Status.ToString(), s.BaseIncreasePercentage,
                currentRevenue, projectedRevenue, variance, s.Lines.Count, s.CreatedOn, s.IsArchived);
        }).ToList();
        return Ok(scenarios);
    }

    [HttpPost("tariff-scenarios")]
    public async Task<IActionResult> CreateTariffScenario([FromBody] CreateTariffScenarioDto dto)
    {
        // Guardrail C.10: Justification required when not empty draft
        var actor = GetCurrentActor();
        var (scenario, warnings) = await _tariffService.CreateScenarioWithLines(
            dto.Name, dto.Description, dto.FinancialYearId, dto.BaseIncreasePercentage,
            dto.Justification, dto.ServiceCategoryIds, actor);

        if (dto.ServiceIncreases?.Any() == true)
        {
            foreach (var si in dto.ServiceIncreases)
                _db.TariffScenarioServiceIncreases.Add(new TariffScenarioServiceIncrease
                {
                    TariffScenarioId = scenario.Id,
                    ServiceType = si.ServiceType,
                    ConsumerType = si.ConsumerType,
                    IncreasePercentage = si.IncreasePercentage
                });
            await _db.SaveChangesAsync();
        }
        return Ok(new { id = scenario.Id, warnings });
    }

    [HttpGet("tariff-scenarios/{id}")]
    public async Task<IActionResult> GetTariffScenario(int id)
    {
        var s = await _db.TariffScenarios
            .Include(s => s.Lines).ThenInclude(l => l.ServiceCategory)
            .Include(s => s.FinancialYear)
            .Include(s => s.ServiceIncreases)
            .FirstOrDefaultAsync(s => s.Id == id);
        if (s == null) return NotFound();

        var dto = new TariffScenarioDto(s.Id, s.Name, s.Description, s.FinancialYearId, s.FinancialYear.YearCode,
            s.Status.ToString(), s.BaseIncreasePercentage, s.Justification, s.CreatedBy, s.CreatedOn, s.ApprovedBy, s.ApprovedOn,
            s.Lines.Select(l => new TariffScenarioLineDto(l.Id, l.ServiceCategoryId, l.ServiceCategory.Name, l.ServiceCategory.Type.ToString(), l.BaseTariffId, l.CurrentUnitRate, l.CurrentBasicCharge, l.ProjectedUnitRate, l.ProjectedBasicCharge, l.IncreasePercent, l.CurrentRevenue, l.ProjectedRevenue, l.VarianceAmount, l.VariancePercent, l.IsMaterialShift)).ToList(),
            s.ServiceIncreases.Select(si => new ServiceTypeIncreaseDto(si.ServiceType, si.ConsumerType, si.IncreasePercentage)).ToList());
        return Ok(dto);
    }

    [HttpPut("tariff-scenarios/{id}")]
    public async Task<IActionResult> UpdateTariffScenario(int id, [FromBody] UpdateTariffScenarioDto dto)
    {
        var scenario = await _db.TariffScenarios.Include(s => s.ServiceIncreases).FirstOrDefaultAsync(s => s.Id == id);
        if (scenario == null) return NotFound();
        if (scenario.Status == BillingApprovalStatus.Approved)
            return BadRequest("Cannot edit an Approved scenario. Archive it and create a new version.");
        if (dto.Name != null) scenario.Name = dto.Name;
        if (dto.Description != null) scenario.Description = dto.Description;
        if (dto.BaseIncreasePercentage.HasValue) scenario.BaseIncreasePercentage = dto.BaseIncreasePercentage.Value;
        if (dto.Justification != null) scenario.Justification = dto.Justification;
        if (dto.ServiceIncreases != null)
        {
            _db.TariffScenarioServiceIncreases.RemoveRange(scenario.ServiceIncreases);
            foreach (var si in dto.ServiceIncreases)
                _db.TariffScenarioServiceIncreases.Add(new TariffScenarioServiceIncrease { TariffScenarioId = id, ServiceType = si.ServiceType, ConsumerType = si.ConsumerType, IncreasePercentage = si.IncreasePercentage });
        }
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffScenario", id, "Updated", GetCurrentActor(), $"Scenario '{scenario.Name}' updated");
        return Ok();
    }

    [HttpDelete("tariff-scenarios/{id}")]
    public async Task<IActionResult> DeleteTariffScenario(int id)
    {
        var scenario = await _db.TariffScenarios.FindAsync(id);
        if (scenario == null) return NotFound();
        // Guardrail E.19: NEVER hard-delete an Approved scenario
        if (scenario.Status == BillingApprovalStatus.Approved)
            return BadRequest("Cannot delete an Approved scenario. Use Archive instead.");
        _db.TariffScenarios.Remove(scenario);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffScenario", id, "Deleted", GetCurrentActor(), $"Scenario '{scenario.Name}' permanently deleted");
        return NoContent();
    }

    [HttpPatch("tariff-scenarios/{id}/archive")]
    public async Task<IActionResult> ArchiveTariffScenario(int id)
    {
        var scenario = await _db.TariffScenarios.FindAsync(id);
        if (scenario == null) return NotFound();
        scenario.IsArchived = true;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffScenario", id, "Archived", GetCurrentActor(), $"Scenario '{scenario.Name}' archived");
        return Ok();
    }

    [HttpPatch("tariff-scenarios/{id}/unarchive")]
    public async Task<IActionResult> UnarchiveTariffScenario(int id)
    {
        var scenario = await _db.TariffScenarios.FindAsync(id);
        if (scenario == null) return NotFound();
        scenario.IsArchived = false;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffScenario", id, "Unarchived", GetCurrentActor(), $"Scenario '{scenario.Name}' unarchived");
        return Ok();
    }

    [HttpPost("tariff-scenarios/{id}/calculate")]
    public async Task<IActionResult> CalculateScenario(int id)
    {
        var scenario = await _db.TariffScenarios.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id);
        if (scenario == null) return NotFound();
        // Guardrail H.26: now returns explicit warnings
        var warnings = await _tariffService.CalculateScenarioLines(scenario);
        await _db.SaveChangesAsync();
        return Ok(new { warnings });
    }

    [HttpPost("tariff-scenarios/{id}/submit")]
    public async Task<IActionResult> SubmitScenario(int id, [FromBody] ApproveDto? dto)
    {
        var scenario = await _db.TariffScenarios.FindAsync(id);
        if (scenario == null) return NotFound();
        if (scenario.Status != BillingApprovalStatus.Draft && scenario.Status != BillingApprovalStatus.ReturnedForCorrection)
            return BadRequest($"Only Draft or ReturnedForCorrection scenarios can be submitted. Current status: {scenario.Status}");

        // Guardrail C.10: Justification required at submission
        if (string.IsNullOrWhiteSpace(scenario.Justification))
            return BadRequest("Justification is required before a scenario can be submitted.");

        var actor = GetCurrentActor();
        scenario.Status = BillingApprovalStatus.Submitted;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval
        {
            EntityType = "TariffScenario", EntityId = id,
            ApprovalType = BillingApprovalType.ScenarioReport,
            Decision = ApprovalDecision.Submitted, DecidedBy = actor
        });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffScenario", id, "Submitted", actor, "Scenario submitted for approval");
        return Ok();
    }

    [HttpPost("tariff-scenarios/{id}/approve")]
    public async Task<IActionResult> ApproveScenario(int id, [FromBody] ApproveDto? dto)
    {
        var scenario = await _db.TariffScenarios.FindAsync(id);
        if (scenario == null) return NotFound();
        // Guardrail E.17: Must be Submitted before Approve
        if (scenario.Status != BillingApprovalStatus.Submitted && scenario.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Scenario must be in Submitted or UnderReview status to approve. Current: {scenario.Status}");

        var actor = GetCurrentActor();
        scenario.Status = BillingApprovalStatus.Approved;
        scenario.ApprovedBy = actor;
        scenario.ApprovedOn = DateTime.UtcNow;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval
        {
            EntityType = "TariffScenario", EntityId = id,
            ApprovalType = BillingApprovalType.ScenarioReport,
            Decision = ApprovalDecision.Approved, Comment = dto?.Comment, DecidedBy = actor
        });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffScenario", id, "Approved", actor, $"Scenario approved. Comment: {dto?.Comment}");
        return Ok();
    }

    [HttpPost("tariff-scenarios/{id}/reject")]
    public async Task<IActionResult> RejectScenario(int id, [FromBody] RejectDto? dto)
    {
        var scenario = await _db.TariffScenarios.FindAsync(id);
        if (scenario == null) return NotFound();
        if (scenario.Status != BillingApprovalStatus.Submitted && scenario.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Scenario must be Submitted or UnderReview to reject. Current: {scenario.Status}");
        var actor = GetCurrentActor();
        scenario.Status = BillingApprovalStatus.Rejected;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval
        {
            EntityType = "TariffScenario", EntityId = id,
            ApprovalType = BillingApprovalType.ScenarioReport,
            Decision = ApprovalDecision.Rejected, Comment = dto?.Comment, DecidedBy = actor
        });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffScenario", id, "Rejected", actor, $"Scenario rejected. Comment: {dto?.Comment}");
        return Ok();
    }

    [HttpPost("tariff-scenarios/{id}/return")]
    public async Task<IActionResult> ReturnScenario(int id, [FromBody] RejectDto? dto)
    {
        var scenario = await _db.TariffScenarios.FindAsync(id);
        if (scenario == null) return NotFound();
        if (scenario.Status != BillingApprovalStatus.Submitted && scenario.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Scenario must be Submitted or UnderReview to return. Current: {scenario.Status}");
        var actor = GetCurrentActor();
        scenario.Status = BillingApprovalStatus.ReturnedForCorrection;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval
        {
            EntityType = "TariffScenario", EntityId = id,
            ApprovalType = BillingApprovalType.ScenarioReport,
            Decision = ApprovalDecision.Returned, Comment = dto?.Comment, DecidedBy = actor
        });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffScenario", id, "Returned", actor, $"Scenario returned for correction. Comment: {dto?.Comment}");
        return Ok();
    }

    [HttpPost("tariff-scenarios/{id}/push-to-draft")]
    public async Task<IActionResult> PushToDraft(int id)
    {
        // Monorepo adaptation (do not revert on sync): this API has no authentication middleware, so
        // upstream's "401 when there is no session" would refuse every call and sign the user out of
        // the shell. GetCurrentActor() falls back to "system" like the other endpoints.
        var actor = GetCurrentActor();
        var scenario = await _db.TariffScenarios.Include(s => s.FinancialYear).FirstOrDefaultAsync(s => s.Id == id);
        if (scenario == null) return NotFound();

        var fyText = scenario.FinancialYear.YearCode;
        var startYear = fyText.Split('/')[0].Trim();
        var pct = scenario.BaseIncreasePercentage / 100m;

        var versionRow = await _db.Const_Section71_ScoaVersion_Sys
            .Where(v => v.ScoaVersionEnabled && v.ScoaVersionYearStart == startYear).FirstOrDefaultAsync();
        if (versionRow == null) return BadRequest("No SCOA version found for financial year.");

        var scoaVersion = versionRow.ScoaVersionDesc!;
        var a4Codes = new[] { "0300", "0400", "0500", "0600", "1800" };

        var longCodes = await _db.Section71_NTMapping
            .Where(m => m.A1ScheduleSheet == "A4" && a4Codes.Contains(m.A1ScheduleCode) && m.ScoaVersion == scoaVersion)
            .Select(m => m.AccountNumberLongCode).Distinct().ToListAsync();
        if (!longCodes.Any()) return BadRequest("No SCOA long codes found for A4 services.");

        var scoaIds = await _db.ConstScoaStructureConsolidated
            .Where(s => s.FinYearText == fyText && longCodes.Contains(s.ScoaCode))
            .Select(s => s.ScoaID).Distinct().ToListAsync();
        if (!scoaIds.Any()) return BadRequest("No SCOA IDs resolved from long codes.");

        var scoaItemProjectMap = await _db.Plan_ProjectScoaItem
            .Where(psi => scoaIds.Contains(psi.ScoaItemID)).Select(psi => psi.ProjectID).Distinct().ToListAsync();

        var items = await _db.Plan_ProjectItem
            .Where(pi => scoaIds.Contains(pi.SCOAItemID) || scoaItemProjectMap.Contains(pi.ProjectID)).ToListAsync();

        if (!items.Any()) return Ok(new { updated = 0, message = "No Plan_ProjectItem records matched." });

        foreach (var item in items)
        {
            var newYear1 = (item.BudgetAmount ?? 0) * (1 + pct);
            var newYear2 = (item.BudgetAmountCurP1 ?? 0) * (1 + pct);
            var newYear3 = (item.BudgetAmountCurP2 ?? 0) * (1 + pct);
            var monthly = newYear1 / 12m;

            item.BudgetAmount = newYear1; item.BudgetAmountCurP1 = newYear2; item.BudgetAmountCurP2 = newYear3;
            item.Month01 = monthly; item.Month02 = monthly; item.Month03 = monthly;
            item.Month04 = monthly; item.Month05 = monthly; item.Month06 = monthly;
            item.Month07 = monthly; item.Month08 = monthly; item.Month09 = monthly;
            item.Month10 = monthly; item.Month11 = monthly; item.Month12 = monthly;
            item.DateModified = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync();

        // ── Guardrail C.11 / MFMA §17: persist comparison snapshot ──────────
        // actor was already resolved and validated at the top of this method
        // (via _actorProvider.GetActor()); re-declaring it here is a duplicate.
        // Archive any existing snapshots so the full push history is preserved
        // for governance purposes (re-push must not silently bury the prior record).
        var now = DateTime.UtcNow;
        var existingSnapshots = await _db.ScenarioComparisonSnapshots
            .Where(s => s.TariffScenarioId == id && !s.IsArchived)
            .ToListAsync();
        foreach (var existing in existingSnapshots)
        {
            existing.IsArchived = true;
            existing.ArchivedOn = now;
        }

        // Load scenario lines (populated by TariffModellingService at creation time)
        var lines = await _db.TariffScenarioLines
            .Include(l => l.ServiceCategory)
            .Where(l => l.TariffScenarioId == id)
            .ToListAsync();

        var totalCurrent   = lines.Sum(l => l.CurrentRevenue);
        var totalProjected = lines.Sum(l => l.ProjectedRevenue);
        var totalVariance  = totalProjected - totalCurrent;
        var totalVarPct    = totalCurrent != 0 ? Math.Round(totalVariance / totalCurrent * 100m, 2) : 0m;

        var snapshot = new ScenarioComparisonSnapshot
        {
            TariffScenarioId      = id,
            SnapshotOn            = now,
            SnapshotBy            = actor,
            BaseIncreasePercentage = scenario.BaseIncreasePercentage,
            TotalCurrentRevenue   = totalCurrent,
            TotalProjectedRevenue = totalProjected,
            TotalVariance         = totalVariance,
            TotalVariancePercent  = totalVarPct,
            MaterialShiftCount    = lines.Count(l => l.IsMaterialShift),
            IsArchived            = false,
            Lines = lines.Select(l => new ScenarioComparisonSnapshotLine
            {
                ServiceCategoryId   = l.ServiceCategoryId,
                ServiceCategoryName = l.ServiceCategory.Name,
                CurrentUnitRate     = l.CurrentUnitRate,
                CurrentBasicCharge  = l.CurrentBasicCharge,
                ProjectedUnitRate   = l.ProjectedUnitRate,
                ProjectedBasicCharge = l.ProjectedBasicCharge,
                CurrentRevenue      = l.CurrentRevenue,
                ProjectedRevenue    = l.ProjectedRevenue,
                VarianceAmount      = l.VarianceAmount,
                VariancePercent     = l.VariancePercent,
                IsMaterialShift     = l.IsMaterialShift,
            }).ToList()
        };
        _db.ScenarioComparisonSnapshots.Add(snapshot);
        await _db.SaveChangesAsync();

        await _audit.LogAsync("TariffScenario", id, "PushedToDraft", actor,
            $"Pushed {items.Count} Plan_ProjectItem records with {scenario.BaseIncreasePercentage}% increase. " +
            $"Comparison snapshot saved (snapshotId={snapshot.Id}, materialShifts={snapshot.MaterialShiftCount}).");
        return Ok(new { updated = items.Count, snapshotId = snapshot.Id });
    }

    [HttpGet("tariff-scenarios/{id}/comparison-snapshot")]
    public async Task<IActionResult> GetComparisonSnapshot(int id, [FromQuery] bool history = false)
    {
        if (history)
        {
            // Return all snapshots (active + archived) ordered newest first
            var allSnapshots = await _db.ScenarioComparisonSnapshots
                .Include(s => s.Lines)
                .Where(s => s.TariffScenarioId == id)
                .OrderByDescending(s => s.SnapshotOn)
                .ToListAsync();

            if (!allSnapshots.Any())
                return NotFound(new { message = $"No comparison snapshot found for scenario {id}." });

            return Ok(allSnapshots.Select(s => MapSnapshotToDto(s)).ToList());
        }

        // Default: return the current (non-archived) snapshot only
        var snapshot = await _db.ScenarioComparisonSnapshots
            .Include(s => s.Lines)
            .Where(s => s.TariffScenarioId == id && !s.IsArchived)
            .OrderByDescending(s => s.SnapshotOn)
            .FirstOrDefaultAsync();

        if (snapshot == null) return NotFound(new { message = $"No comparison snapshot found for scenario {id}." });

        return Ok(MapSnapshotToDto(snapshot));
    }

    private static ScenarioComparisonSnapshotDto MapSnapshotToDto(ScenarioComparisonSnapshot snapshot) =>
        new(
            snapshot.Id,
            snapshot.TariffScenarioId,
            snapshot.SnapshotOn,
            snapshot.SnapshotBy,
            snapshot.BaseIncreasePercentage,
            snapshot.TotalCurrentRevenue,
            snapshot.TotalProjectedRevenue,
            snapshot.TotalVariance,
            snapshot.TotalVariancePercent,
            snapshot.MaterialShiftCount,
            snapshot.Lines.Select(l => new ScenarioComparisonSnapshotLineDto(
                l.ServiceCategoryId,
                l.ServiceCategoryName,
                l.CurrentUnitRate,
                l.CurrentBasicCharge,
                l.ProjectedUnitRate,
                l.ProjectedBasicCharge,
                l.CurrentRevenue,
                l.ProjectedRevenue,
                l.VarianceAmount,
                l.VariancePercent,
                l.IsMaterialShift
            )).ToList(),
            snapshot.IsArchived,
            snapshot.ArchivedOn
        );

    [HttpGet("tariff-scenarios/{id}/comparison-snapshot/pdf")]
    public async Task<IActionResult> GetComparisonSnapshotPdf(int id)
    {
        var snapshot = await _db.ScenarioComparisonSnapshots
            .Include(s => s.Lines)
            .Where(s => s.TariffScenarioId == id)
            .OrderByDescending(s => s.SnapshotOn)
            .FirstOrDefaultAsync();

        if (snapshot == null)
            return NotFound(new { message = $"No comparison snapshot found for scenario {id}." });

        var scenario = await _db.TariffScenarios.Include(s => s.FinancialYear)
            .FirstOrDefaultAsync(s => s.Id == id);

        static string Fmt(decimal v)
        {
            if (v == 0) return "R 0";
            var abs = Math.Abs(v);
            var sign = v < 0 ? "-" : "";
            if (abs >= 1_000_000_000m) return sign + "R " + (abs / 1_000_000_000m).ToString("F1") + "B";
            if (abs >= 1_000_000m) return sign + "R " + (abs / 1_000_000m).ToString("F1") + "M";
            if (abs >= 1_000m) return sign + "R " + (abs / 1_000m).ToString("F0") + "K";
            return sign + "R " + abs.ToString("F0");
        }

        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(20, Unit.Millimetre);
                page.DefaultTextStyle(t => t.FontSize(9));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text("Tariff Variance Report — Council Submission")
                                .Bold().FontSize(14).FontColor("#1e293b");
                            c.Item().Text(scenario?.Name ?? $"Scenario #{id}")
                                .FontSize(10).FontColor("#475569");
                        });
                        row.AutoItem().AlignRight().Column(c =>
                        {
                            c.Item().Text($"Generated: {DateTime.Now:d MMM yyyy HH:mm}")
                                .FontSize(8).FontColor("#94a3b8");
                        });
                    });
                    col.Item().PaddingTop(4).LineHorizontal(1).LineColor("#cbd5e1");
                });

                page.Content().PaddingTop(8).Column(col =>
                {
                    // Metadata row
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(c => { c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); });
                        t.Cell().Background("#f1f5f9").Padding(6).Column(c =>
                        {
                            c.Item().Text("PROMOTED BY").FontSize(7).Bold().FontColor("#94a3b8");
                            c.Item().Text(snapshot.SnapshotBy ?? "—").Bold();
                        });
                        t.Cell().Background("#f1f5f9").Padding(6).Column(c =>
                        {
                            c.Item().Text("CAPTURED ON").FontSize(7).Bold().FontColor("#94a3b8");
                            c.Item().Text(snapshot.SnapshotOn.ToString("d MMM yyyy HH:mm")).Bold();
                        });
                        t.Cell().Background("#f1f5f9").Padding(6).Column(c =>
                        {
                            c.Item().Text("BASE INCREASE").FontSize(7).Bold().FontColor("#94a3b8");
                            c.Item().Text($"{snapshot.BaseIncreasePercentage:F1}%").Bold();
                        });
                    });

                    col.Item().PaddingVertical(8).Table(t =>
                    {
                        t.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn();
                        });

                        void TotalCard(string label, string value, string bg, string valueFg)
                        {
                            t.Cell().Background(bg).Padding(8).Column(c =>
                            {
                                c.Item().Text(label).FontSize(7).Bold().FontColor("#64748b");
                                c.Item().Text(value).Bold().FontSize(11).FontColor(valueFg);
                            });
                        }

                        TotalCard("CURRENT REVENUE",   Fmt(snapshot.TotalCurrentRevenue),   "#f8fafc", "#1e293b");
                        TotalCard("PROJECTED REVENUE", Fmt(snapshot.TotalProjectedRevenue),  "#f0fdf4", "#166534");

                        var varPct = $"{snapshot.TotalVariancePercent:F1}%";
                        var isPos = snapshot.TotalVariance >= 0;
                        TotalCard($"TOTAL VARIANCE ({varPct})", Fmt(snapshot.TotalVariance),
                            isPos ? "#f0fdf4" : "#fef2f2",
                            isPos ? "#166534"  : "#991b1b");

                        var hasMaterial = snapshot.MaterialShiftCount > 0;
                        TotalCard("MATERIAL SHIFTS",
                            hasMaterial ? $"{snapshot.MaterialShiftCount} service(s)" : "None",
                            hasMaterial ? "#fff7ed" : "#f8fafc",
                            hasMaterial ? "#9a3412"  : "#64748b");
                    });

                    // Service-line table
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(2.5f);
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn();
                            c.RelativeColumn(0.9f);
                            c.RelativeColumn(0.6f);
                        });

                        // Headers
                        t.Cell().Background("#1e3a5f").Padding(5).Text("Service").FontColor("#ffffff").Bold().FontSize(8);
                        t.Cell().Background("#1e3a5f").Padding(5).AlignRight().Text("Current Rate").FontColor("#ffffff").Bold().FontSize(8);
                        t.Cell().Background("#1e3a5f").Padding(5).AlignRight().Text("Projected Rate").FontColor("#ffffff").Bold().FontSize(8);
                        t.Cell().Background("#1e3a5f").Padding(5).AlignRight().Text("Current Revenue").FontColor("#ffffff").Bold().FontSize(8);
                        t.Cell().Background("#1e3a5f").Padding(5).AlignRight().Text("Projected Revenue").FontColor("#ffffff").Bold().FontSize(8);
                        t.Cell().Background("#1e3a5f").Padding(5).AlignRight().Text("Variance %").FontColor("#ffffff").Bold().FontSize(8);
                        t.Cell().Background("#1e3a5f").Padding(5).AlignCenter().Text("Flag").FontColor("#ffffff").Bold().FontSize(8);

                        bool alt = false;
                        foreach (var line in snapshot.Lines.OrderBy(l => l.ServiceCategoryName))
                        {
                            var rowBg = line.IsMaterialShift ? "#fffbeb" : (alt ? "#f8fafc" : "#ffffff");
                            alt = !alt;

                            t.Cell().Background(rowBg).Padding(5).Column(c =>
                            {
                                if (line.IsMaterialShift)
                                    c.Item().Text(line.ServiceCategoryName).Bold();
                                else
                                    c.Item().Text(line.ServiceCategoryName);
                                if (line.IsMaterialShift)
                                    c.Item().Text("Material Shift").FontSize(7).FontColor("#c2410c");
                            });
                            t.Cell().Background(rowBg).Padding(5).AlignRight().Text(Fmt(line.CurrentUnitRate)).FontColor("#475569");
                            t.Cell().Background(rowBg).Padding(5).AlignRight().Text(Fmt(line.ProjectedUnitRate)).FontColor("#475569");
                            t.Cell().Background(rowBg).Padding(5).AlignRight().Text(Fmt(line.CurrentRevenue));
                            t.Cell().Background(rowBg).Padding(5).AlignRight().Text(Fmt(line.ProjectedRevenue)).Bold();

                            var pctFg = line.VariancePercent >= 0 ? "#166534" : "#991b1b";
                            t.Cell().Background(rowBg).Padding(5).AlignRight().Text($"{line.VariancePercent:F1}%").FontColor(pctFg).Bold();

                            var flagFg = line.IsMaterialShift ? "#c2410c" : "#166534";
                            t.Cell().Background(rowBg).Padding(5).AlignCenter().Text(line.IsMaterialShift ? "!" : "OK").FontColor(flagFg).Bold().FontSize(8);
                        }
                    });
                });

                page.Footer().DefaultTextStyle(t => t.FontSize(7).FontColor("#94a3b8")).AlignCenter().Text(t =>
                {
                    t.Span("Platinum Budget Management System — Confidential Council Document  |  Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        });

        var pdfBytes = doc.GeneratePdf();
        var fileName = $"comparison-snapshot-scenario-{id}-{DateTime.Now:yyyyMMdd}.pdf";
        return File(pdfBytes, "application/pdf", fileName);
    }

    [HttpGet("tariff-scenarios/compare")]
    public async Task<IActionResult> CompareScenarios([FromQuery] string ids)
    {
        var idList = ids.Split(',').Select(int.Parse).ToList();
        var scenarios = await _db.TariffScenarios.Include(s => s.FinancialYear)
            .Where(s => idList.Contains(s.Id)).ToListAsync();

        var serviceCodeNames = new (string Code, string Name)[]
        {
            ("0300", "Electricity"), ("0400", "Water"), ("0500", "Sanitation"),
            ("0600", "Refuse"), ("1800", "Property Rates")
        };
        var a4Codes = serviceCodeNames.Select(x => x.Code).ToArray();

        var uniqueFyTexts = scenarios.Select(s => s.FinancialYear.YearCode).Distinct().ToList();
        var fyServiceMap = new Dictionary<string, Dictionary<string, decimal>>();

        foreach (var fyText in uniqueFyTexts)
        {
            fyServiceMap[fyText] = new Dictionary<string, decimal>();
            var startYear = fyText.Split('/')[0].Trim();
            var versionRow = await _db.Const_Section71_ScoaVersion_Sys
                .Where(v => v.ScoaVersionEnabled && v.ScoaVersionYearStart == startYear).FirstOrDefaultAsync();
            if (versionRow == null) { foreach (var c in a4Codes) fyServiceMap[fyText][c] = 0; continue; }

            var scoaVersion = versionRow.ScoaVersionDesc!;
            foreach (var a4Code in a4Codes)
            {
                var longCodes = await _db.Section71_NTMapping
                    .Where(m => m.A1ScheduleSheet == "A4" && m.A1ScheduleCode == a4Code && m.ScoaVersion == scoaVersion)
                    .Select(m => m.AccountNumberLongCode).Distinct().ToListAsync();
                if (!longCodes.Any()) { fyServiceMap[fyText][a4Code] = 0; continue; }

                var scoaIds = await _db.ConstScoaStructureConsolidated
                    .Where(s => s.FinYearText == fyText && longCodes.Contains(s.ScoaCode))
                    .Select(s => s.ScoaID).Distinct().ToListAsync();
                if (!scoaIds.Any()) { fyServiceMap[fyText][a4Code] = 0; continue; }

                var year1 = await (
                    from pi in _db.Plan_ProjectItem
                    let effectiveId = _db.Plan_ProjectScoaItem.Where(psi => psi.ProjectID == pi.ProjectID).Select(psi => (int?)psi.ScoaItemID).FirstOrDefault() ?? pi.SCOAItemID
                    where scoaIds.Contains(effectiveId)
                    select (decimal?)(pi.BudgetAmount ?? 0)
                ).SumAsync() ?? 0;

                fyServiceMap[fyText][a4Code] = Math.Abs(year1);
            }
        }

        var entries = scenarios.Select(s =>
        {
            var sMap = fyServiceMap.GetValueOrDefault(s.FinancialYear.YearCode, new Dictionary<string, decimal>());
            var current = sMap.Values.Sum();
            var projected = current * (1 + s.BaseIncreasePercentage / 100);
            var variance = projected - current;
            return new ScenarioComparisonEntry(s.Id, s.Name, s.BaseIncreasePercentage, current, projected, variance,
                current != 0 ? variance / current * 100 : 0);
        }).ToList();

        var firstFyMap = fyServiceMap.GetValueOrDefault(scenarios.First().FinancialYear.YearCode, new Dictionary<string, decimal>());
        var serviceRows = serviceCodeNames.Select((svc, idx) =>
        {
            var current = firstFyMap.GetValueOrDefault(svc.Code, 0);
            var scenarioRevenues = scenarios.Select(s =>
            {
                var sMap = fyServiceMap.GetValueOrDefault(s.FinancialYear.YearCode, new Dictionary<string, decimal>());
                var svcCurrent = sMap.GetValueOrDefault(svc.Code, 0);
                var projected = svcCurrent * (1 + s.BaseIncreasePercentage / 100);
                var variance = projected - svcCurrent;
                return new ScenarioRevenueEntry(s.Id, s.Name, projected, variance, svcCurrent != 0 ? variance / svcCurrent * 100 : 0);
            }).ToList();
            return new ServiceComparisonRow(idx + 1, svc.Name, current, scenarioRevenues);
        }).ToList();

        return Ok(new ScenarioComparisonDto(entries, serviceRows));
    }

    // ═══════════════════════════════════════════════════════════════════════
    // REVENUE PROJECTIONS (GRAP 9)
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("revenue-projections")]
    public async Task<IActionResult> GetRevenueProjections([FromQuery] int? financialYearId, [FromQuery] string? status)
    {
        var query = _db.RevenueProjections
            .Include(r => r.ServiceCategory).Include(r => r.ConsumerCategory)
            .Include(r => r.ScoaItem).Include(r => r.ScoaFund).Include(r => r.ScoaFunction)
            .Include(r => r.ScoaRegion).Include(r => r.ScoaCosting).AsQueryable();

        if (financialYearId.HasValue) query = query.Where(r => r.FinancialYearId == financialYearId);
        if (!string.IsNullOrEmpty(status) && Enum.TryParse<BillingApprovalStatus>(status, true, out var s)) query = query.Where(r => r.Status == s);

        var projections = await query.OrderBy(r => r.ServiceCategoryId).ToListAsync();
        var dtos = projections.Select(r => new RevenueProjectionDto(r.Id, r.FinancialYearId, r.BudgetVersionId, r.ServiceCategoryId, r.ServiceCategory.Name, r.ServiceCategory.Type.ToString(), r.ConsumerCategoryId, r.ConsumerCategory?.Name, r.TariffScenarioId, r.ConsumerCount, r.AvgConsumption, r.TariffRate, r.GrossRevenue, r.RebateAmount, r.NetRevenue, r.Year1Amount, r.Year2Amount, r.Year3Amount, r.Month01, r.Month02, r.Month03, r.Month04, r.Month05, r.Month06, r.Month07, r.Month08, r.Month09, r.Month10, r.Month11, r.Month12, r.Status.ToString(), r.ScoaItem?.Code, r.ScoaFund?.Code, r.ScoaFunction?.Code, r.ScoaRegion?.Code, r.ScoaCosting?.Code)).ToList();
        return Ok(dtos);
    }

    [HttpPost("revenue-projections/calculate")]
    public async Task<IActionResult> CalculateRevenueProjections([FromBody] CalculateRevenueDto dto)
    {
        var (projections, warnings) = await _revenueService.CalculateProjections(dto.FinancialYearId, dto.TariffScenarioId, dto.GrowthRateY2, dto.GrowthRateY3, GetCurrentActor());
        return Ok(new { count = projections.Count, totalRevenue = projections.Sum(p => p.Year1Amount), warnings });
    }

    [HttpGet("revenue-projections/summary")]
    public async Task<IActionResult> GetRevenueProjectionSummary([FromQuery] int? financialYearId)
    {
        var fyId = financialYearId ?? (await _db.FinancialYears.FirstOrDefaultAsync(f => f.IsActive))?.Id ?? 0;
        var projections = await _db.RevenueProjections.Include(r => r.ServiceCategory).Where(r => r.FinancialYearId == fyId).ToListAsync();

        var byService = projections.GroupBy(p => p.ServiceCategoryId).Select(g =>
        {
            var svc = g.First().ServiceCategory;
            return new RevenueByServiceDto(svc.Id, svc.Name, svc.Type.ToString(), g.Sum(p => p.GrossRevenue), g.Sum(p => p.RebateAmount), g.Sum(p => p.NetRevenue), g.Sum(p => p.Year1Amount), g.Sum(p => p.Year2Amount), g.Sum(p => p.Year3Amount));
        }).ToList();

        var summary = new RevenueProjectionSummaryDto(projections.Sum(p => p.GrossRevenue), projections.Sum(p => p.RebateAmount), projections.Sum(p => p.NetRevenue), projections.Sum(p => p.Year1Amount), projections.Sum(p => p.Year2Amount), projections.Sum(p => p.Year3Amount), byService);
        return Ok(summary);
    }

    [HttpPost("revenue-projections/{id}/submit")]
    public async Task<IActionResult> SubmitRevenueProjection(int id, [FromBody] ApproveDto? dto)
    {
        var proj = await _db.RevenueProjections.FindAsync(id);
        if (proj == null) return NotFound();
        if (proj.Status != BillingApprovalStatus.Draft && proj.Status != BillingApprovalStatus.ReturnedForCorrection)
            return BadRequest($"Only Draft or ReturnedForCorrection projections can be submitted. Current: {proj.Status}");

        // Guardrail A.1: All 7 segments must be present before submission
        if (!proj.ScoaItemId.HasValue || !proj.ScoaFundId.HasValue || !proj.ScoaFunctionId.HasValue ||
            !proj.ScoaRegionId.HasValue || !proj.ScoaCostingId.HasValue)
            return BadRequest("Revenue projection is missing one or more mSCOA segments. Run mSCOA validation before submitting.");

        // Guardrail C.13: Monthly totals must match Y1 within ±R1
        var monthError = RevenueProjectionService.ValidateMonthlyTotal(proj);
        if (monthError != null) return BadRequest(monthError);

        // Guardrail C.12: MTREF — reject if either Y2 or Y3 is zero (consistent with validation report)
        if (proj.Year2Amount == 0 || proj.Year3Amount == 0)
            return BadRequest("Year 2 and Year 3 MTREF amounts must both be non-zero. An explicit zero requires written justification added to the Description field before submission.");

        var actor = GetCurrentActor();
        proj.Status = BillingApprovalStatus.Submitted;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "RevenueProjection", EntityId = id, ApprovalType = BillingApprovalType.RevenueProjection, Decision = ApprovalDecision.Submitted, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RevenueProjection", id, "Submitted", actor, $"Revenue projection submitted. Y1={proj.Year1Amount:C}");
        return Ok();
    }

    [HttpPost("revenue-projections/{id}/approve")]
    public async Task<IActionResult> ApproveRevenueProjection(int id, [FromBody] ApproveDto? dto)
    {
        var proj = await _db.RevenueProjections.FindAsync(id);
        if (proj == null) return NotFound();
        // Guardrail E.17: Must be Submitted first
        if (proj.Status != BillingApprovalStatus.Submitted && proj.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Revenue projection must be Submitted or UnderReview to approve. Current: {proj.Status}");
        var actor = GetCurrentActor();
        proj.Status = BillingApprovalStatus.Approved;
        proj.ApprovedBy = actor; proj.ApprovedOn = DateTime.UtcNow;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "RevenueProjection", EntityId = id, ApprovalType = BillingApprovalType.RevenueProjection, Decision = ApprovalDecision.Approved, Comment = dto?.Comment, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RevenueProjection", id, "Approved", actor, $"Revenue projection approved. Y1={proj.Year1Amount:C}");
        return Ok();
    }

    [HttpPost("revenue-projections/{id}/return")]
    public async Task<IActionResult> ReturnRevenueProjection(int id, [FromBody] RejectDto? dto)
    {
        var proj = await _db.RevenueProjections.FindAsync(id);
        if (proj == null) return NotFound();
        if (proj.Status != BillingApprovalStatus.Submitted && proj.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Must be Submitted/UnderReview to return. Current: {proj.Status}");
        var actor = GetCurrentActor();
        proj.Status = BillingApprovalStatus.ReturnedForCorrection;
        // BILB4-G: stamp the return time so ApproveBudgetStringBatch can prove the return
        // happened after the batch was generated (not before — those can't be batch sources).
        proj.ReturnedForCorrectionOn = DateTime.UtcNow;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "RevenueProjection", EntityId = id, ApprovalType = BillingApprovalType.RevenueProjection, Decision = ApprovalDecision.Returned, Comment = dto?.Comment, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RevenueProjection", id, "ReturnedForCorrection", actor, newValues: $"Revenue projection returned for correction. Comment: {dto?.Comment}");
        return Ok();
    }

    [HttpGet("revenue-projections/{id}/audit-history")]
    public async Task<IActionResult> GetRevenueProjectionAuditHistory(int id)
    {
        var entries = await _audit.GetByEntityAsync("RevenueProjection", id);
        return Ok(entries.Select(e => new
        {
            e.Id,
            e.Action,
            e.UserName,
            e.Timestamp,
            // NewValues is the correct column for entries written after this fix.
            // OldValues fallback surfaces legacy entries written by the old positional call.
            Details = e.NewValues ?? e.OldValues
        }));
    }

    [HttpPost("revenue-projections/submit-all")]
    public async Task<IActionResult> SubmitAllRevenueProjections([FromQuery] int financialYearId)
    {
        var projs = await _db.RevenueProjections
            .Where(r => r.FinancialYearId == financialYearId
                && (r.Status == BillingApprovalStatus.Draft || r.Status == BillingApprovalStatus.ReturnedForCorrection))
            .ToListAsync();
        var skipped = new List<string>();
        foreach (var p in projs)
        {
            // Guardrail A.1: All 5 core mSCOA segments must be present
            if (!p.ScoaItemId.HasValue || !p.ScoaFundId.HasValue || !p.ScoaFunctionId.HasValue
                || !p.ScoaRegionId.HasValue || !p.ScoaCostingId.HasValue)
            {
                skipped.Add($"Projection {p.Id} skipped: missing mSCOA segments (Item/Fund/Function/Region/Costing required).");
                continue;
            }
            // Guardrail C.13: Monthly totals must match Y1 within ±R1
            var monthError = RevenueProjectionService.ValidateMonthlyTotal(p);
            if (monthError != null)
            {
                skipped.Add($"Projection {p.Id} skipped: {monthError}");
                continue;
            }
            // Guardrail C.12: MTREF — reject if either Y2 or Y3 is zero (matches individual submit + report)
            if (p.Year2Amount == 0 || p.Year3Amount == 0)
            {
                skipped.Add($"Projection {p.Id} skipped: Y2={p.Year2Amount:C} or Y3={p.Year3Amount:C} is zero. Explicit zero requires justification.");
                continue;
            }
            p.Status = BillingApprovalStatus.Submitted;
        }
        await _db.SaveChangesAsync();
        return Ok(new { updated = projs.Count - skipped.Count, skipped });
    }

    [HttpPost("revenue-projections/approve-all")]
    public async Task<IActionResult> ApproveAllRevenueProjections([FromQuery] int financialYearId, [FromBody] ApproveDto? dto)
    {
        var actor = GetCurrentActor();
        var projs = await _db.RevenueProjections
            .Where(r => r.FinancialYearId == financialYearId && r.Status == BillingApprovalStatus.Submitted).ToListAsync();
        foreach (var p in projs) { p.Status = BillingApprovalStatus.Approved; p.ApprovedBy = actor; p.ApprovedOn = DateTime.UtcNow; }
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RevenueProjection", 0, "ApprovedAll", actor, $"Approved {projs.Count} revenue projections for FY {financialYearId}");
        return Ok(new { updated = projs.Count });
    }

    // ═══════════════════════════════════════════════════════════════════════
    // PROPERTY RATES PROJECTIONS (GRAP 23) — BILB2
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("property-rates-projections")]
    public async Task<IActionResult> GetPropertyRatesProjections([FromQuery] int? financialYearId, [FromQuery] string? status)
    {
        var query = _db.PropertyRatesProjections
            .Include(r => r.ServiceCategory)
            .Include(r => r.ScoaItem).Include(r => r.ScoaFund).Include(r => r.ScoaFunction)
            .Include(r => r.ScoaRegion).Include(r => r.ScoaCosting).AsQueryable();
        if (financialYearId.HasValue) query = query.Where(r => r.FinancialYearId == financialYearId);
        if (!string.IsNullOrEmpty(status) && Enum.TryParse<BillingApprovalStatus>(status, true, out var s)) query = query.Where(r => r.Status == s);

        var items = await query.OrderBy(r => r.PropertyCategory).ToListAsync();
        var financialYearIds = items.Select(r => r.FinancialYearId).Distinct().ToArray();
        var yearById = await _db.FinancialYears
            .Where(y => financialYearIds.Contains(y.Id))
            .ToDictionaryAsync(y => y.Id, y => y.YearCode);
        var yearTexts = yearById.Values.Distinct().ToArray();

        var itemIds = items.Where(r => r.ScoaItemId.HasValue).Select(r => r.ScoaItemId!.Value).Distinct().ToArray();
        var fundIds = items.Where(r => r.ScoaFundId.HasValue).Select(r => r.ScoaFundId!.Value).Distinct().ToArray();
        var functionIds = items.Where(r => r.ScoaFunctionId.HasValue).Select(r => r.ScoaFunctionId!.Value).Distinct().ToArray();
        var regionIds = items.Where(r => r.ScoaRegionId.HasValue).Select(r => r.ScoaRegionId!.Value).Distinct().ToArray();
        var costingIds = items.Where(r => r.ScoaCostingId.HasValue).Select(r => r.ScoaCostingId!.Value).Distinct().ToArray();
        var projectIds = items.Where(r => r.ScoaProjectId.HasValue).Select(r => r.ScoaProjectId!.Value).Distinct().ToArray();
        var divisionIds = items.Where(r => r.ScoaMscId.HasValue).Select(r => r.ScoaMscId!.Value).Distinct().ToArray();

        var itemSegments = await _db.ConstScoaStructureConsolidated
            .Where(x => itemIds.Contains(x.ScoaID) && x.FinYearText != null && yearTexts.Contains(x.FinYearText))
            .Select(x => new { Year = x.FinYearText!, x.ScoaID, x.ScoaCode, x.ScoaDesc })
            .ToListAsync();
        var fundSegments = await _db.ConstScoaFundsStructureConsolidated
            .Where(x => fundIds.Contains(x.ScoaID) && x.FinYearText != null && yearTexts.Contains(x.FinYearText))
            .Select(x => new { Year = x.FinYearText!, x.ScoaID, x.ScoaCode, x.ScoaDesc })
            .ToListAsync();
        var functionSegments = await _db.ConstScoaFunctionStructureConsolidated
            .Where(x => functionIds.Contains(x.ScoaID) && x.FinYearText != null && yearTexts.Contains(x.FinYearText))
            .Select(x => new { Year = x.FinYearText!, x.ScoaID, x.ScoaCode, x.ScoaDesc })
            .ToListAsync();
        var regionSegments = await _db.ConstScoaRegionalStructureConsolidated
            .Where(x => regionIds.Contains(x.ScoaID) && x.FinYearText != null && yearTexts.Contains(x.FinYearText))
            .Select(x => new { Year = x.FinYearText!, x.ScoaID, x.ScoaCode, x.ScoaDesc })
            .ToListAsync();
        var costingSegments = await _db.ConstScoaCostingStructureConsolidated
            .Where(x => costingIds.Contains(x.ScoaID) && x.FinYearText != null && yearTexts.Contains(x.FinYearText))
            .Select(x => new { Year = x.FinYearText!, x.ScoaID, x.ScoaCode, x.ScoaDesc })
            .ToListAsync();
        var projectSegments = await _db.ConstScoaProjectStructureConsolidated
            .Where(x => projectIds.Contains(x.ScoaID) && x.FinYearText != null && yearTexts.Contains(x.FinYearText))
            .Select(x => new { Year = x.FinYearText!, x.ScoaID, x.ScoaCode, x.ScoaDesc })
            .ToListAsync();
        var mscSegments = await _db.Const_Division
            .Where(x => divisionIds.Contains(x.Division_ID) && x.Enabled &&
                (x.FinYear == null || yearTexts.Contains(x.FinYear)))
            .Select(x => new { x.Division_ID, x.DivisionCode, x.DivisionDesc, x.FinYear })
            .ToListAsync();

        var itemMap = itemSegments.ToDictionary(x => (x.Year, x.ScoaID), x => (x.ScoaCode, x.ScoaDesc));
        var fundMap = fundSegments.ToDictionary(x => (x.Year, x.ScoaID), x => (x.ScoaCode, x.ScoaDesc));
        var functionMap = functionSegments.ToDictionary(x => (x.Year, x.ScoaID), x => (x.ScoaCode, x.ScoaDesc));
        var regionMap = regionSegments.ToDictionary(x => (x.Year, x.ScoaID), x => (x.ScoaCode, x.ScoaDesc));
        var costingMap = costingSegments.ToDictionary(x => (x.Year, x.ScoaID), x => (x.ScoaCode, x.ScoaDesc));
        var projectMap = projectSegments.ToDictionary(x => (x.Year, x.ScoaID), x => (x.ScoaCode, x.ScoaDesc));

        static (string? Code, string? Description)? FindSegment(
            Dictionary<(string Year, int Id), (string? Code, string? Description)> map,
            string year,
            int? id)
        {
            if (id.HasValue && map.TryGetValue((year, id.Value), out var segment))
                return segment;
            return null;
        }

        var dtos = new List<PropertyRatesProjectionDto>(items.Count);
        foreach (var r in items)
        {
            var year = yearById.GetValueOrDefault(r.FinancialYearId) ?? string.Empty;
            var itemSegment = FindSegment(itemMap, year, r.ScoaItemId);
            var fundSegment = FindSegment(fundMap, year, r.ScoaFundId);
            var functionSegment = FindSegment(functionMap, year, r.ScoaFunctionId);
            var regionSegment = FindSegment(regionMap, year, r.ScoaRegionId);
            var costingSegment = FindSegment(costingMap, year, r.ScoaCostingId);
            var projectSegment = FindSegment(projectMap, year, r.ScoaProjectId);
            var divisionSegment = r.ScoaMscId.HasValue
                ? mscSegments.FirstOrDefault(x => x.Division_ID == r.ScoaMscId.Value &&
                    (x.FinYear == null || x.FinYear == year))
                : null;

            var budgetPpids = new List<int>();
            if (!string.IsNullOrEmpty(year) &&
                r.ScoaItemId.HasValue && r.ScoaFundId.HasValue && r.ScoaFunctionId.HasValue &&
                r.ScoaRegionId.HasValue && r.ScoaCostingId.HasValue && r.ScoaProjectId.HasValue)
            {
                budgetPpids = await (
                    from line in _db.Plan_ProjectItem
                    join project in _db.Plan_Project on line.ProjectID equals project.Project_ID
                    where line.FinYear == year
                        && line.ZeroBudgetItem != true
                        && line.SCOAItemID == r.ScoaItemId.Value
                        && line.SCOAFundId == r.ScoaFundId.Value
                        && line.SCOAFunctionId == r.ScoaFunctionId.Value
                        && line.SCOARegionId == r.ScoaRegionId.Value
                        && line.SCOACostingID == r.ScoaCostingId.Value
                        && project.FinYear == year
                        && project.ScoaProjectID == r.ScoaProjectId.Value
                        && (!r.ScoaMscId.HasValue || line.DivisionId == r.ScoaMscId.Value)
                    orderby line.PlanProjectItem_ID
                    select line.PlanProjectItem_ID
                ).ToListAsync();
            }

            var growthY2 = r.Year1Amount > 0 ? Math.Round((r.Year2Amount / r.Year1Amount - 1) * 100, 4) : 5.5m;
            var growthY3 = r.Year2Amount > 0 ? Math.Round((r.Year3Amount / r.Year2Amount - 1) * 100, 4) : 5.5m;
            dtos.Add(new PropertyRatesProjectionDto(
                r.Id, r.FinancialYearId, r.ServiceCategoryId, r.ServiceCategory.Name,
                r.PropertyCategory.ToString(), r.NumberOfProperties, r.AvgRatableValue, r.TariffRatePerThousand,
                r.Exemptions, r.Rebates, r.GrossRevenue, r.NetRevenue, r.Year1Amount, r.Year2Amount, r.Year3Amount,
                growthY2, growthY3, r.Status.ToString(),
                itemSegment?.Code ?? r.ScoaItem?.Code, fundSegment?.Code ?? r.ScoaFund?.Code,
                functionSegment?.Code ?? r.ScoaFunction?.Code,
                r.ScoaItemId, r.ScoaFundId, r.ScoaFunctionId, r.ScoaRegionId, r.ScoaCostingId, r.ScoaProjectId, r.ScoaMscId,
                itemSegment?.Description ?? r.ScoaItem?.Description,
                fundSegment?.Description ?? r.ScoaFund?.Description,
                functionSegment?.Description ?? r.ScoaFunction?.Description,
                regionSegment?.Code ?? r.ScoaRegion?.Code,
                regionSegment?.Description ?? r.ScoaRegion?.Description,
                costingSegment?.Code ?? r.ScoaCosting?.Code,
                costingSegment?.Description ?? r.ScoaCosting?.Description,
                projectSegment?.Code, projectSegment?.Description,
                divisionSegment?.DivisionCode, divisionSegment?.DivisionDesc,
                budgetPpids,
                r.Month01, r.Month02, r.Month03, r.Month04, r.Month05, r.Month06,
                r.Month07, r.Month08, r.Month09, r.Month10, r.Month11, r.Month12));
        }

        return Ok(dtos);
    }

    [HttpPost("property-rates-projections")]
    public async Task<IActionResult> CreatePropertyRatesProjection([FromBody] CreatePropertyRatesProjectionDto dto)
    {
        if (!Enum.TryParse<PropertyCategory>(dto.PropertyCategory, true, out var pc)) return BadRequest("Invalid property category");
        var actor = GetCurrentActor();

        // GRAP 23: Revenue = NumberOfProperties × AvgRatableValue × Rate/1000
        var grossRevenue = Math.Round((decimal)dto.NumberOfProperties * dto.AvgRatableValue * dto.TariffRatePerThousand / 1000m, 2);

        // Guard: deductions cannot exceed gross revenue (would produce a negative budget line)
        if (dto.Exemptions + dto.Rebates > grossRevenue)
            return BadRequest($"Exemptions (R {dto.Exemptions:N2}) and rebates (R {dto.Rebates:N2}) combined (R {dto.Exemptions + dto.Rebates:N2}) cannot exceed gross revenue (R {grossRevenue:N2}). Reduce deductions or increase the tariff / ratable values.");

        var netRevenue = Math.Round(grossRevenue - dto.Exemptions - dto.Rebates, 2);
        var y1 = netRevenue;
        var y2 = Math.Round(y1 * (1 + dto.GrowthRateY2 / 100), 2);
        var y3 = Math.Round(y2 * (1 + dto.GrowthRateY3 / 100), 2);

        // GRAP 23 monthly profile: uniform 1/12 (right arises annually)
        var monthlyAmount = Math.Round(y1 / 12, 2);
        var lastMonth = y1 - monthlyAmount * 11; // absorb rounding

        // Guardrail E.20: Check for existing projection for this key
        var existing = await _db.PropertyRatesProjections
            .FirstOrDefaultAsync(r => r.FinancialYearId == dto.FinancialYearId
                && r.ServiceCategoryId == dto.ServiceCategoryId
                && r.PropertyCategory == pc
                && r.Status != BillingApprovalStatus.Approved);

        if (existing != null)
        {
            // Update in place
            existing.NumberOfProperties = dto.NumberOfProperties;
            existing.AvgRatableValue = dto.AvgRatableValue;
            existing.TariffRatePerThousand = dto.TariffRatePerThousand;
            existing.Exemptions = dto.Exemptions;
            existing.Rebates = dto.Rebates;
            existing.GrossRevenue = grossRevenue;
            existing.NetRevenue = netRevenue;
            existing.Year1Amount = y1; existing.Year2Amount = y2; existing.Year3Amount = y3;
            existing.Month01 = monthlyAmount; existing.Month02 = monthlyAmount; existing.Month03 = monthlyAmount;
            existing.Month04 = monthlyAmount; existing.Month05 = monthlyAmount; existing.Month06 = monthlyAmount;
            existing.Month07 = monthlyAmount; existing.Month08 = monthlyAmount; existing.Month09 = monthlyAmount;
            existing.Month10 = monthlyAmount; existing.Month11 = monthlyAmount; existing.Month12 = lastMonth;
            existing.ScoaItemId = dto.ScoaItemId; existing.ScoaFundId = dto.ScoaFundId; existing.ScoaFunctionId = dto.ScoaFunctionId;
            existing.ScoaRegionId = dto.ScoaRegionId; existing.ScoaCostingId = dto.ScoaCostingId;
            existing.ScoaProjectId = dto.ScoaProjectId; existing.ScoaMscId = dto.ScoaMscId;
            existing.ModifiedBy = actor; existing.ModifiedOn = DateTime.UtcNow; existing.Status = BillingApprovalStatus.Draft;
            await _db.SaveChangesAsync();
            await _audit.LogAsync("PropertyRatesProjection", existing.Id, "Updated", actor, $"Property rates ({pc}) updated. Gross={grossRevenue:C}, Net={netRevenue:C}");
            return Ok(existing.Id);
        }

        var proj = new PropertyRatesProjection
        {
            FinancialYearId = dto.FinancialYearId, BudgetVersionId = null,
            ServiceCategoryId = dto.ServiceCategoryId, PropertyCategory = pc,
            NumberOfProperties = dto.NumberOfProperties, AvgRatableValue = dto.AvgRatableValue,
            TariffRatePerThousand = dto.TariffRatePerThousand,
            Exemptions = dto.Exemptions, Rebates = dto.Rebates,
            GrossRevenue = grossRevenue, NetRevenue = netRevenue,
            Year1Amount = y1, Year2Amount = y2, Year3Amount = y3,
            Month01 = monthlyAmount, Month02 = monthlyAmount, Month03 = monthlyAmount,
            Month04 = monthlyAmount, Month05 = monthlyAmount, Month06 = monthlyAmount,
            Month07 = monthlyAmount, Month08 = monthlyAmount, Month09 = monthlyAmount,
            Month10 = monthlyAmount, Month11 = monthlyAmount, Month12 = lastMonth,
            ScoaItemId = dto.ScoaItemId, ScoaFundId = dto.ScoaFundId, ScoaFunctionId = dto.ScoaFunctionId,
            ScoaRegionId = dto.ScoaRegionId, ScoaCostingId = dto.ScoaCostingId,
            ScoaProjectId = dto.ScoaProjectId, ScoaMscId = dto.ScoaMscId,
            Status = BillingApprovalStatus.Draft, CreatedBy = actor
        };
        _db.PropertyRatesProjections.Add(proj);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("PropertyRatesProjection", proj.Id, "Created", actor, $"Property rates ({pc}) created for FY {dto.FinancialYearId}. Gross={grossRevenue:C}");
        return Ok(proj.Id);
    }

    // ── Valuation-roll import (preview) ───────────────────────────────────────
    [HttpPost("property-rates-projections/import")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> PreviewPropertyRatesImport(
        IFormFile file,
        [FromForm] int financialYearId,
        [FromForm] int serviceCategoryId)
    {
        if (file == null || file.Length == 0) return BadRequest("No file uploaded.");
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext != ".csv" && ext != ".xlsx") return BadRequest("Only .csv and .xlsx files are supported.");

        // ── Define valid categories once ──────────────────────────────────────
        var validCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Residential", "Commercial", "Industrial", "Agricultural", "NGO", "Government" };

        var rows = new List<ImportPropertyRatesRowDto>();

        try
        {
            if (ext == ".csv")
            {
                using var reader = new StreamReader(file.OpenReadStream());
                var config = new CsvConfiguration(CultureInfo.InvariantCulture) { HeaderValidated = null, MissingFieldFound = null };
                using var csv = new CsvReader(reader, config);
                csv.Read(); csv.ReadHeader();
                int rowNum = 1;
                while (csv.Read())
                {
                    rowNum++;
                    rows.Add(ParseImportRow(rowNum, validCategories,
                        GetCsvField(csv, "PropertyCategory", "Category", "Property Category"),
                        GetCsvField(csv, "NumberOfProperties", "Properties", "Count", "Num Properties"),
                        GetCsvField(csv, "AvgRatableValue", "AvgValue", "Average Ratable Value", "Ratable Value"),
                        GetCsvField(csv, "TariffRatePerThousand", "TariffRate", "Rate", "Tariff Rate"),
                        GetCsvField(csv, "Exemptions", "Exemption"),
                        GetCsvField(csv, "Rebates", "Rebate")));
                }
            }
            else // .xlsx
            {
                using var stream = file.OpenReadStream();
                using var wb = new XLWorkbook(stream);
                var ws = wb.Worksheets.First();
                var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var headerRow = ws.Row(1);
                foreach (var cell in headerRow.CellsUsed())
                    headers[cell.GetString().Trim()] = cell.Address.ColumnNumber;

                string GetXlsxCell(IXLRow row, params string[] names)
                {
                    foreach (var n in names)
                        if (headers.TryGetValue(n, out int col))
                            return row.Cell(col).GetString().Trim();
                    return "";
                }

                for (int r = 2; r <= ws.LastRowUsed()!.RowNumber(); r++)
                {
                    var row = ws.Row(r);
                    if (row.IsEmpty()) continue;
                    rows.Add(ParseImportRow(r, validCategories,
                        GetXlsxCell(row, "PropertyCategory", "Category", "Property Category"),
                        GetXlsxCell(row, "NumberOfProperties", "Properties", "Count", "Num Properties"),
                        GetXlsxCell(row, "AvgRatableValue", "AvgValue", "Average Ratable Value", "Ratable Value"),
                        GetXlsxCell(row, "TariffRatePerThousand", "TariffRate", "Rate", "Tariff Rate"),
                        GetXlsxCell(row, "Exemptions", "Exemption"),
                        GetXlsxCell(row, "Rebates", "Rebate")));
                }
            }
        }
        catch (Exception ex)
        {
            return BadRequest($"Failed to parse file: {ex.Message}");
        }

        if (!rows.Any()) return BadRequest("No data rows found in the file.");

        var preview = new PropertyRatesImportPreviewDto(
            file.FileName,
            rows.Count,
            rows.Count(r => r.IsValid),
            rows.Count(r => !r.IsValid),
            rows);

        return Ok(preview);
    }

    private static string GetCsvField(CsvReader csv, params string[] names)
    {
        foreach (var n in names)
        {
            try { var v = csv.GetField(n); if (v != null) return v.Trim(); } catch { }
        }
        return "";
    }

    private static ImportPropertyRatesRowDto ParseImportRow(
        int rowNum, HashSet<string> validCategories,
        string categoryRaw, string numPropsRaw, string avgValueRaw,
        string rateRaw, string exemptRaw, string rebateRaw)
    {
        var errors = new List<string>();

        // Normalise category
        var category = validCategories.FirstOrDefault(c => c.Equals(categoryRaw?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? categoryRaw?.Trim() ?? "";
        if (!validCategories.Contains(category))
            errors.Add($"Unknown PropertyCategory '{categoryRaw}'. Must be one of: Residential, Commercial, Industrial, Agricultural, NGO, Government.");

        if (!int.TryParse(numPropsRaw?.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out int numProps) || numProps < 0)
            errors.Add("NumberOfProperties must be a non-negative integer.");

        if (!decimal.TryParse(avgValueRaw?.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal avgValue) || avgValue < 0)
            errors.Add("AvgRatableValue must be a non-negative number.");

        if (!decimal.TryParse(rateRaw?.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal rate) || rate < 0)
            errors.Add("TariffRatePerThousand must be a non-negative number.");

        decimal.TryParse(exemptRaw?.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal exemptions);
        decimal.TryParse(rebateRaw?.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal rebates);

        if (exemptions < 0) errors.Add("Exemptions cannot be negative.");
        if (rebates < 0) errors.Add("Rebates cannot be negative.");

        var gross = numProps * avgValue * rate / 1000m;
        if (errors.Count == 0 && exemptions + rebates > gross)
            errors.Add($"Exemptions + Rebates ({exemptions + rebates:N2}) exceed gross revenue ({gross:N2}).");

        return new ImportPropertyRatesRowDto(
            rowNum, category, numProps, avgValue, rate, exemptions, rebates,
            errors.Count == 0, errors.Count > 0 ? string.Join(" | ", errors) : null);
    }

    // ── Valuation-roll import (confirm) ───────────────────────────────────────
    [HttpPost("property-rates-projections/import/confirm")]
    public async Task<IActionResult> ConfirmPropertyRatesImport([FromBody] ConfirmPropertyRatesImportDto dto)
    {
        var actor = GetCurrentActor();   // ActedBy from the request DTO is ignored; JWT claimant is always used
        int totalSubmitted = dto.Rows.Count;

        // ── Server-side revalidation — never trust client IsValid / numeric values ──
        var validCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Residential", "Commercial", "Industrial", "Agricultural", "NGO", "Government" };

        var revalidated = dto.Rows
            .Select(r => ParseImportRow(
                r.RowNumber, validCategories,
                r.PropertyCategory,
                r.NumberOfProperties.ToString(CultureInfo.InvariantCulture),
                r.AvgRatableValue.ToString(CultureInfo.InvariantCulture),
                r.TariffRatePerThousand.ToString(CultureInfo.InvariantCulture),
                r.Exemptions.ToString(CultureInfo.InvariantCulture),
                r.Rebates.ToString(CultureInfo.InvariantCulture)))
            .ToList();

        int invalidCount = revalidated.Count(r => !r.IsValid);

        // ── Deduplicate by PropertyCategory — last file occurrence wins ───────────
        // This prevents a multi-row CSV from hitting the unique index mid-batch.
        var deduped = revalidated
            .Where(r => r.IsValid)
            .GroupBy(r => r.PropertyCategory, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Last())
            .ToList();

        int duplicateCount = revalidated.Count(r => r.IsValid) - deduped.Count;
        int skipped = invalidCount + duplicateCount;

        if (!deduped.Any()) return BadRequest("No valid rows to import after server-side validation.");

        int created = 0, updated = 0;

        foreach (var row in deduped)
        {
            if (!Enum.TryParse<PropertyCategory>(row.PropertyCategory, true, out var pc)) continue;

            // Recompute all derived values server-side — never use client values
            var grossRevenue = Math.Round((decimal)row.NumberOfProperties * row.AvgRatableValue * row.TariffRatePerThousand / 1000m, 2);
            var netRevenue = Math.Round(grossRevenue - row.Exemptions - row.Rebates, 2);
            var y1 = netRevenue;
            // Default MTREF growth 5.5% — officers can override via Edit after import
            var y2 = Math.Round(y1 * 1.055m, 2);
            var y3 = Math.Round(y2 * 1.055m, 2);
            var monthlyAmount = Math.Round(y1 / 12, 2);
            var lastMonth = y1 - monthlyAmount * 11;

            var existing = await _db.PropertyRatesProjections
                .FirstOrDefaultAsync(r => r.FinancialYearId == dto.FinancialYearId
                    && r.ServiceCategoryId == dto.ServiceCategoryId
                    && r.PropertyCategory == pc
                    && r.Status != BillingApprovalStatus.Approved);

            if (existing != null)
            {
                existing.NumberOfProperties = row.NumberOfProperties;
                existing.AvgRatableValue = row.AvgRatableValue;
                existing.TariffRatePerThousand = row.TariffRatePerThousand;
                existing.Exemptions = row.Exemptions;
                existing.Rebates = row.Rebates;
                existing.GrossRevenue = grossRevenue;
                existing.NetRevenue = netRevenue;
                existing.Year1Amount = y1; existing.Year2Amount = y2; existing.Year3Amount = y3;
                existing.Month01 = monthlyAmount; existing.Month02 = monthlyAmount; existing.Month03 = monthlyAmount;
                existing.Month04 = monthlyAmount; existing.Month05 = monthlyAmount; existing.Month06 = monthlyAmount;
                existing.Month07 = monthlyAmount; existing.Month08 = monthlyAmount; existing.Month09 = monthlyAmount;
                existing.Month10 = monthlyAmount; existing.Month11 = monthlyAmount; existing.Month12 = lastMonth;
                existing.ModifiedBy = actor; existing.ModifiedOn = DateTime.UtcNow;
                existing.Status = BillingApprovalStatus.Draft;
                updated++;
            }
            else
            {
                _db.PropertyRatesProjections.Add(new PropertyRatesProjection
                {
                    FinancialYearId = dto.FinancialYearId,
                    ServiceCategoryId = dto.ServiceCategoryId,
                    PropertyCategory = pc,
                    NumberOfProperties = row.NumberOfProperties,
                    AvgRatableValue = row.AvgRatableValue,
                    TariffRatePerThousand = row.TariffRatePerThousand,
                    Exemptions = row.Exemptions,
                    Rebates = row.Rebates,
                    GrossRevenue = grossRevenue,
                    NetRevenue = netRevenue,
                    Year1Amount = y1, Year2Amount = y2, Year3Amount = y3,
                    Month01 = monthlyAmount, Month02 = monthlyAmount, Month03 = monthlyAmount,
                    Month04 = monthlyAmount, Month05 = monthlyAmount, Month06 = monthlyAmount,
                    Month07 = monthlyAmount, Month08 = monthlyAmount, Month09 = monthlyAmount,
                    Month10 = monthlyAmount, Month11 = monthlyAmount, Month12 = lastMonth,
                    Status = BillingApprovalStatus.Draft,
                    CreatedBy = actor,
                });
                created++;
            }
        }

        await _db.SaveChangesAsync();
        await _audit.LogAsync("PropertyRatesProjection", 0, "BulkImported", actor,
            $"Valuation roll import: file='{dto.FileName}', submitted={totalSubmitted}, invalid={invalidCount}, duplicates={duplicateCount}, created={created}, updated={updated}, FY={dto.FinancialYearId}");

        return Ok(new PropertyRatesImportResultDto(created, updated, skipped));
    }

    [HttpPost("property-rates-projections/{id}/submit")]
    public async Task<IActionResult> SubmitPropertyRatesProjection(int id, [FromBody] ApproveDto? dto)
    {
        var proj = await _db.PropertyRatesProjections.FindAsync(id);
        if (proj == null) return NotFound();
        if (proj.Status != BillingApprovalStatus.Draft && proj.Status != BillingApprovalStatus.ReturnedForCorrection)
            return BadRequest($"Only Draft or ReturnedForCorrection projections can be submitted. Current: {proj.Status}");

        // Guardrail A.1: All 5 core mSCOA segments required (Item, Fund, Function, Region, Costing)
        var missingSeg = new List<string>();
        if (!proj.ScoaItemId.HasValue)     missingSeg.Add("Item");
        if (!proj.ScoaFundId.HasValue)     missingSeg.Add("Fund");
        if (!proj.ScoaFunctionId.HasValue) missingSeg.Add("Function");
        if (!proj.ScoaRegionId.HasValue)   missingSeg.Add("Region");
        if (!proj.ScoaCostingId.HasValue)  missingSeg.Add("Costing");
        if (!proj.ScoaProjectId.HasValue)  missingSeg.Add("Project");
        if (missingSeg.Any())
            return BadRequest($"Property rates projection is missing required mSCOA segments: {string.Join(", ", missingSeg)}. Item, Fund, Function, Region, Costing and Project are required before submitting. MSC is optional.");

        // Guardrail C.12: MTREF — reject if either Y2 or Y3 is zero (matches validation report)
        if (proj.Year2Amount == 0 || proj.Year3Amount == 0)
            return BadRequest("Property rates projection: Y2 or Y3 MTREF amount is zero. Explicit zero requires justification in the Description field before submission.");

        var actor = GetCurrentActor();
        proj.Status = BillingApprovalStatus.Submitted;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "PropertyRatesProjection", EntityId = id, ApprovalType = BillingApprovalType.PropertyRatesProjection, Decision = ApprovalDecision.Submitted, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("PropertyRatesProjection", id, "Submitted", actor, $"Property rates submitted. NetRevenue={proj.NetRevenue:C}");
        return Ok();
    }

    [HttpPost("property-rates-projections/{id}/approve")]
    public async Task<IActionResult> ApprovePropertyRatesProjection(int id, [FromBody] ApproveDto? dto)
    {
        var proj = await _db.PropertyRatesProjections.FindAsync(id);
        if (proj == null) return NotFound();
        if (proj.Status != BillingApprovalStatus.Submitted && proj.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Must be Submitted/UnderReview to approve. Current: {proj.Status}");
        var actor = GetCurrentActor();
        proj.Status = BillingApprovalStatus.Approved;
        proj.ApprovedBy = actor; proj.ApprovedOn = DateTime.UtcNow;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "PropertyRatesProjection", EntityId = id, ApprovalType = BillingApprovalType.PropertyRatesProjection, Decision = ApprovalDecision.Approved, Comment = dto?.Comment, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("PropertyRatesProjection", id, "Approved", actor, $"Property rates approved. NetRevenue={proj.NetRevenue:C}");
        return Ok();
    }

    [HttpPost("property-rates-projections/{id}/return")]
    public async Task<IActionResult> ReturnPropertyRatesProjection(int id, [FromBody] ApproveDto? dto)
    {
        var proj = await _db.PropertyRatesProjections.FindAsync(id);
        if (proj == null) return NotFound();
        if (proj.Status != BillingApprovalStatus.Submitted && proj.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Must be Submitted/UnderReview to return. Current: {proj.Status}");
        var actor = GetCurrentActor();   // dto.ActedBy is never used as audit identity
        proj.Status = BillingApprovalStatus.ReturnedForCorrection;
        // BILB4-G: stamp the return time so ApproveBudgetStringBatch can prove the return
        // happened after the batch was generated (not before — those can't be batch sources).
        proj.ReturnedForCorrectionOn = DateTime.UtcNow;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "PropertyRatesProjection", EntityId = id, ApprovalType = BillingApprovalType.PropertyRatesProjection, Decision = ApprovalDecision.Returned, Comment = dto?.Comment, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("PropertyRatesProjection", id, "ReturnedForCorrection", actor, $"Property rates projection returned for correction. Comment: {dto?.Comment}");
        return Ok();
    }

    // ═══════════════════════════════════════════════════════════════════════
    // REBATE TYPES & PROJECTIONS
    // BILB5/6/30/32/38: Split indigent vs other views and approval workflows
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("rebate-types")]
    public async Task<IActionResult> GetRebateTypes([FromQuery] string? category)
    {
        var query = _db.RebateTypes.Include(r => r.ServiceCategory).OrderBy(r => r.Category).AsQueryable();
        if (!string.IsNullOrEmpty(category) && Enum.TryParse<RebateCategory>(category, true, out var rc))
            query = query.Where(r => r.Category == rc);
        var types = await query.ToListAsync();
        var dtos = types.Select(r => new RebateTypeDto(r.Id, r.Name, r.Category.ToString(), r.ServiceCategoryId, r.ServiceCategory?.Name, r.RebatePercent, r.FixedAmount, r.IsActive)).ToList();
        return Ok(dtos);
    }

    [HttpPost("rebate-types")]
    public async Task<IActionResult> CreateRebateType([FromBody] CreateRebateTypeDto dto)
    {
        if (!Enum.TryParse<RebateCategory>(dto.Category, true, out var rc)) return BadRequest("Invalid rebate category");
        var rebate = new RebateType { Name = dto.Name, Category = rc, ServiceCategoryId = dto.ServiceCategoryId, RebatePercent = dto.RebatePercent, FixedAmount = dto.FixedAmount };
        _db.RebateTypes.Add(rebate);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RebateType", rebate.Id, "Created", GetCurrentActor(), $"Rebate type '{dto.Name}' ({dto.Category}) created");
        return Ok(rebate.Id);
    }

    [HttpGet("rebate-projections")]
    public async Task<IActionResult> GetRebateProjections([FromQuery] int? financialYearId, [FromQuery] string? category)
    {
        var query = _db.RebateProjections.Include(r => r.RebateType).Include(r => r.ServiceCategory).AsQueryable();
        if (financialYearId.HasValue) query = query.Where(r => r.FinancialYearId == financialYearId);
        // BILB30/38: Filter by category for split indigent/other views
        if (!string.IsNullOrEmpty(category) && Enum.TryParse<RebateCategory>(category, true, out var rc))
            query = query.Where(r => r.RebateType.Category == rc);

        var projections = await query.OrderBy(r => r.RebateTypeId).ToListAsync();
        var dtos = projections.Select(r => new RebateProjectionDto(r.Id, r.FinancialYearId, r.RebateTypeId, r.RebateType.Name, r.RebateType.Category.ToString(), r.ServiceCategoryId, r.ServiceCategory?.Name, r.EligibleCount, r.ProjectedUptakePercent, r.TotalRebateAmount, r.Year1Amount, r.Year2Amount, r.Year3Amount, r.Status.ToString())).ToList();
        return Ok(dtos);
    }

    [HttpPost("rebate-projections/calculate")]
    public async Task<IActionResult> CalculateRebateProjections([FromBody] CalculateRebateDto dto)
    {
        var (projections, warnings) = await _rebateService.CalculateProjections(dto.FinancialYearId, dto.GrowthRateY2, dto.GrowthRateY3, GetCurrentActor());
        return Ok(new { count = projections.Count, totalRebates = projections.Sum(p => p.Year1Amount), warnings });
    }

    [HttpPost("rebate-projections/{id}/submit")]
    public async Task<IActionResult> SubmitRebateProjection(int id, [FromBody] RebateApprovalDto? dto)
    {
        var proj = await _db.RebateProjections.FindAsync(id);
        if (proj == null) return NotFound();
        if (proj.Status != BillingApprovalStatus.Draft && proj.Status != BillingApprovalStatus.ReturnedForCorrection)
            return BadRequest($"Only Draft or ReturnedForCorrection projections can be submitted. Current: {proj.Status}");
        var actor = GetCurrentActor();
        proj.Status = BillingApprovalStatus.Submitted;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "RebateProjection", EntityId = id, ApprovalType = BillingApprovalType.RebateProjection, Decision = ApprovalDecision.Submitted, DecidedBy = actor, Comment = dto?.Comment });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RebateProjection", id, "Submitted", actor, $"Rebate projection submitted. Y1={proj.Year1Amount:C}");
        return Ok();
    }

    [HttpPost("rebate-projections/{id}/approve")]
    public async Task<IActionResult> ApproveRebateProjection(int id, [FromBody] RebateApprovalDto? dto)
    {
        var proj = await _db.RebateProjections.FindAsync(id);
        if (proj == null) return NotFound();
        // Guardrail E.17: Must be Submitted
        if (proj.Status != BillingApprovalStatus.Submitted && proj.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Rebate projection must be Submitted or UnderReview to approve. Current: {proj.Status}");
        var actor = GetCurrentActor();
        proj.Status = BillingApprovalStatus.Approved;
        proj.ApprovedBy = actor; proj.ApprovedOn = DateTime.UtcNow;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "RebateProjection", EntityId = id, ApprovalType = BillingApprovalType.RebateProjection, Decision = ApprovalDecision.Approved, DecidedBy = actor, Comment = dto?.Comment });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RebateProjection", id, "Approved", actor, $"Rebate projection approved. Y1={proj.Year1Amount:C}");
        return Ok();
    }

    [HttpPost("rebate-projections/{id}/return")]
    public async Task<IActionResult> ReturnRebateProjection(int id, [FromBody] RebateApprovalDto? dto)
    {
        var proj = await _db.RebateProjections.FindAsync(id);
        if (proj == null) return NotFound();
        if (proj.Status != BillingApprovalStatus.Submitted && proj.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Must be Submitted/UnderReview to return. Current: {proj.Status}");
        var actor = GetCurrentActor();
        proj.Status = BillingApprovalStatus.ReturnedForCorrection;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "RebateProjection", EntityId = id, ApprovalType = BillingApprovalType.RebateProjection, Decision = ApprovalDecision.Returned, DecidedBy = actor, Comment = dto?.Comment });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RebateProjection", id, "ReturnedForCorrection", actor, newValues: $"Rebate projection returned for correction. Comment: {dto?.Comment}");
        return Ok();
    }

    [HttpGet("rebate-projections/{id}/audit-history")]
    public async Task<IActionResult> GetRebateProjectionAuditHistory(int id)
    {
        var entries = await _audit.GetByEntityAsync("RebateProjection", id);
        return Ok(entries.Select(e => new
        {
            e.Id,
            e.Action,
            e.UserName,
            e.Timestamp,
            // NewValues is the correct column for entries written after this fix.
            // OldValues fallback surfaces legacy entries written by the old positional call.
            Details = e.NewValues ?? e.OldValues
        }));
    }

    // BILB5: Dedicated indigent rebate approval endpoint
    [HttpPost("rebate-projections/indigent/approve-all")]
    public async Task<IActionResult> ApproveAllIndigentRebates([FromQuery] int financialYearId, [FromBody] RebateApprovalDto? dto)
    {
        var actor = GetCurrentActor();
        var projs = await _db.RebateProjections
            .Include(r => r.RebateType)
            .Where(r => r.FinancialYearId == financialYearId
                && r.RebateType.Category == RebateCategory.Indigent
                && r.Status == BillingApprovalStatus.Submitted)
            .ToListAsync();
        foreach (var p in projs) { p.Status = BillingApprovalStatus.Approved; p.ApprovedBy = actor; p.ApprovedOn = DateTime.UtcNow; }
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RebateProjection", 0, "IndigentApprovedAll", actor, $"Approved {projs.Count} indigent rebate projections for FY {financialYearId}");
        return Ok(new { updated = projs.Count });
    }

    // BILB6: Dedicated other rebate approval endpoint
    [HttpPost("rebate-projections/other/approve-all")]
    public async Task<IActionResult> ApproveAllOtherRebates([FromQuery] int financialYearId, [FromBody] RebateApprovalDto? dto)
    {
        var actor = GetCurrentActor();
        var projs = await _db.RebateProjections
            .Include(r => r.RebateType)
            .Where(r => r.FinancialYearId == financialYearId
                && r.RebateType.Category != RebateCategory.Indigent
                && r.Status == BillingApprovalStatus.Submitted)
            .ToListAsync();
        foreach (var p in projs) { p.Status = BillingApprovalStatus.Approved; p.ApprovedBy = actor; p.ApprovedOn = DateTime.UtcNow; }
        await _db.SaveChangesAsync();
        await _audit.LogAsync("RebateProjection", 0, "OtherRebatesApprovedAll", actor, $"Approved {projs.Count} other rebate projections for FY {financialYearId}");
        return Ok(new { updated = projs.Count });
    }

    // ═══════════════════════════════════════════════════════════════════════
    // mSCOA VALIDATION REPORT (BILB28/29)
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("scoa-validation")]
    public async Task<IActionResult> GetMscoaValidation([FromQuery] int? financialYearId)
    {
        var fyId = financialYearId ?? (await _db.FinancialYears.FirstOrDefaultAsync(f => f.IsActive))?.Id ?? 0;
        var report = await _stringService.ValidateMscoaSegments(fyId);
        return Ok(report);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // BUDGET STRING GENERATION & APPROVAL GATE (BILB4, BILB16)
    // ═══════════════════════════════════════════════════════════════════════

    [HttpPost("generate-budget-strings")]
    public async Task<IActionResult> GenerateBudgetStrings([FromBody] GenerateBudgetStringsDto dto)
    {
        var result = await _stringService.GenerateBudgetStrings(dto.BudgetVersionId, dto.FinancialYearId, GetCurrentActor());
        return Ok(result);
    }

    [HttpGet("budget-string-batches")]
    public async Task<IActionResult> GetBudgetStringBatches([FromQuery] int? budgetVersionId, [FromQuery] int? financialYearId)
    {
        var query = _db.BillingBudgetStringBatches.AsQueryable();
        if (budgetVersionId.HasValue) query = query.Where(b => b.BudgetVersionId == budgetVersionId);
        if (financialYearId.HasValue) query = query.Where(b => b.FinancialYearId == financialYearId);
        var batches = await query.OrderByDescending(b => b.GeneratedOn).ToListAsync();
        var dtos = batches.Select(b => new BudgetStringBatchDto(
            b.Id, b.BudgetVersionId, b.FinancialYearId,
            b.StringsGenerated, b.StringsUpdated, b.Warnings,
            b.Status.ToString(), b.GeneratedBy, b.GeneratedOn,
            b.SubmittedBy, b.SubmittedOn,
            b.ApprovedBy, b.ApprovedOn, b.Comment)).ToList();
        return Ok(dtos);
    }

    [HttpPost("budget-string-batches/{id}/submit")]
    public async Task<IActionResult> SubmitBudgetStringBatch(int id, [FromBody] ApproveBatchDto? dto)
    {
        var batch = await _db.BillingBudgetStringBatches.FindAsync(id);
        if (batch == null) return NotFound();
        if (batch.Status != BillingApprovalStatus.Draft && batch.Status != BillingApprovalStatus.ReturnedForCorrection)
            return BadRequest($"Batch must be Draft or ReturnedForCorrection to submit. Current: {batch.Status}");

        // Guardrail C.13 / H.27: Reject batch submission when any staged string has monthly totals
        // that differ from Year1Amount by more than ±R1. A string with bad monthly data must not
        // be allowed to propagate — it would produce a wrong cash-flow profile after promotion.
        var stagedStrings = await _db.BudgetStrings
            .Where(bs => bs.BillingBudgetStringBatchId == id)
            .ToListAsync();

        var reconciliationErrors = new List<string>();
        foreach (var s in stagedStrings)
        {
            var monthSum = s.Month01 + s.Month02 + s.Month03 + s.Month04 + s.Month05 + s.Month06
                         + s.Month07 + s.Month08 + s.Month09 + s.Month10 + s.Month11 + s.Month12;
            if (Math.Abs(monthSum - s.Year1Amount) > 1.00m)
                reconciliationErrors.Add(
                    $"Budget string {s.Id} (item segment {s.ScoaItemId}): monthly sum {monthSum:C} differs from Year1Amount {s.Year1Amount:C} by more than ±R1. Regenerate budget strings to resolve.");
        }

        if (reconciliationErrors.Any())
            return BadRequest(new
            {
                message = "Batch cannot be submitted — one or more budget strings have unreconcilable monthly totals. Regenerate the batch to fix.",
                errors = reconciliationErrors
            });

        var actor = GetCurrentActor();
        batch.Status = BillingApprovalStatus.Submitted;
        batch.SubmittedBy = actor; batch.SubmittedOn = DateTime.UtcNow;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "BudgetStringBatch", EntityId = id, ApprovalType = BillingApprovalType.BudgetStringBatchApproval, Decision = ApprovalDecision.Submitted, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("BudgetStringBatch", id, "Submitted", actor, $"Budget string batch {id} submitted for approval. {stagedStrings.Count} strings validated.");
        return Ok();
    }

    [HttpPost("budget-string-batches/{id}/approve")]
    public async Task<IActionResult> ApproveBudgetStringBatch(int id, [FromBody] ApproveBatchDto? dto)
    {
        var batch = await _db.BillingBudgetStringBatches.FindAsync(id);
        if (batch == null) return NotFound();
        if (batch.Status != BillingApprovalStatus.Submitted && batch.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Batch must be Submitted or UnderReview to approve. Current: {batch.Status}");
        // BILB4-G: Stale-projection guard — reject approval if any source projection whose
        // mSCOA segment key matches a string in this batch has been returned for correction
        // since the batch was generated. Promoting strings from invalidated data would create
        // a mismatch between what the budget officer corrected and what reaches the budget system.
        var incomingStrings = await _db.BudgetStrings
            .Where(bs => bs.BillingBudgetStringBatchId == id && !bs.IsPromoted)
            .ToListAsync();

        var incomingKeyList = incomingStrings
            .Select(s => (s.ScoaItemId, s.ScoaFundId, s.ScoaFunctionId, s.ScoaRegionId, s.ScoaCostingId))
            .Distinct()
            .ToList();

        var stalledRevenue = await _db.RevenueProjections
            .Where(rp => rp.FinancialYearId == batch.FinancialYearId
                      && rp.ReturnedForCorrectionOn.HasValue
                      && rp.ReturnedForCorrectionOn > batch.GeneratedOn)
            .Include(rp => rp.ServiceCategory)
            .ToListAsync();

        var stalledRates = await _db.PropertyRatesProjections
            .Where(pp => pp.FinancialYearId == batch.FinancialYearId
                      && pp.ReturnedForCorrectionOn.HasValue
                      && pp.ReturnedForCorrectionOn > batch.GeneratedOn)
            .Include(pp => pp.ServiceCategory)
            .ToListAsync();

        var affectedServices = new List<string>();
        foreach (var rp in stalledRevenue)
        {
            if (incomingKeyList.Any(k => k.ScoaItemId == rp.ScoaItemId
                                      && k.ScoaFundId == rp.ScoaFundId
                                      && k.ScoaFunctionId == rp.ScoaFunctionId
                                      && k.ScoaRegionId == rp.ScoaRegionId
                                      && k.ScoaCostingId == rp.ScoaCostingId))
                affectedServices.Add($"Revenue – {rp.ServiceCategory.Name} (projection {rp.Id})");
        }
        foreach (var pp in stalledRates)
        {
            if (incomingKeyList.Any(k => k.ScoaItemId == pp.ScoaItemId
                                      && k.ScoaFundId == pp.ScoaFundId
                                      && k.ScoaFunctionId == pp.ScoaFunctionId
                                      && k.ScoaRegionId == pp.ScoaRegionId
                                      && k.ScoaCostingId == pp.ScoaCostingId))
                affectedServices.Add($"Property Rates – {pp.ServiceCategory.Name} (projection {pp.Id})");
        }

        if (affectedServices.Any())
            return BadRequest(new
            {
                message = "Batch cannot be approved — one or more source projections have been returned for correction since this batch was generated. Regenerate budget strings after the projections are re-approved.",
                affectedServices
            });


        var actor = GetCurrentActor();
        batch.Status = BillingApprovalStatus.Approved;
        batch.ApprovedBy = actor; batch.ApprovedOn = DateTime.UtcNow; batch.Comment = dto?.Comment;

        // BILB4: Supersede — demote prior promoted strings for the same version/FY that share
        // a segment key with the incoming batch. This prevents double-counting after regeneration.

        var incomingKeys = incomingStrings
            .Select(s => (s.ScoaItemId, s.ScoaFundId, s.ScoaFunctionId, s.ScoaRegionId, s.ScoaCostingId))
            .ToHashSet();

        // Find old promoted strings for the same budget version that share a segment key
        var superseded = await _db.BudgetStrings
            .Where(bs => bs.BudgetVersionId == batch.BudgetVersionId
                && bs.SourceModule == SourceModule.BillingBudget
                && bs.IsPromoted
                && bs.BillingBudgetStringBatchId != id)
            .ToListAsync();

        int demoted = 0;
        foreach (var old in superseded)
        {
            if (incomingKeys.Contains((old.ScoaItemId, old.ScoaFundId, old.ScoaFunctionId, old.ScoaRegionId, old.ScoaCostingId)))
            {
                old.IsPromoted = false;
                demoted++;
            }
        }

        // Now promote all strings in this batch
        int promoted = 0;
        foreach (var s in incomingStrings) { s.IsPromoted = true; promoted++; }

        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval {
            EntityType = "BudgetStringBatch", EntityId = id,
            ApprovalType = BillingApprovalType.BudgetStringBatchApproval,
            Decision = ApprovalDecision.Approved, Comment = dto?.Comment, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("BudgetStringBatch", id, "Approved", actor,
            $"Budget string batch {id} approved. {promoted} strings promoted, {demoted} prior strings superseded. Comment: {dto?.Comment}");
        return Ok(new { approved = true, stringsPromoted = promoted, priorStringsSuperseded = demoted });
    }

    [HttpPost("budget-string-batches/{id}/reject")]
    public async Task<IActionResult> RejectBudgetStringBatch(int id, [FromBody] ApproveBatchDto? dto)
    {
        var batch = await _db.BillingBudgetStringBatches.FindAsync(id);
        if (batch == null) return NotFound();
        if (batch.Status != BillingApprovalStatus.Submitted && batch.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Batch must be Submitted/UnderReview to reject. Current: {batch.Status}");
        var actor = GetCurrentActor();
        batch.Status = BillingApprovalStatus.Rejected;
        batch.RejectedBy = actor; batch.RejectedOn = DateTime.UtcNow; batch.Comment = dto?.Comment;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "BudgetStringBatch", EntityId = id, ApprovalType = BillingApprovalType.BudgetStringBatchApproval, Decision = ApprovalDecision.Rejected, Comment = dto?.Comment, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("BudgetStringBatch", id, "Rejected", actor, $"Budget string batch {id} rejected. Comment: {dto?.Comment}");
        return Ok();
    }

    [HttpGet("budget-strings")]
    public async Task<IActionResult> GetBillingBudgetStrings([FromQuery] int? versionId, [FromQuery] bool includeDraft = false)
    {
        // BILB4: Only return promoted (approved batch) strings by default.
        // Pass includeDraft=true for the review screen prior to batch approval.
        var query = _db.BudgetStrings.Where(bs => bs.SourceModule == SourceModule.BillingBudget);
        if (versionId.HasValue) query = query.Where(bs => bs.BudgetVersionId == versionId);
        if (!includeDraft) query = query.Where(bs => bs.IsPromoted);
        var strings = await query.Include(bs => bs.ScoaItem).Include(bs => bs.ScoaFund).Include(bs => bs.ScoaFunction)
            .Include(bs => bs.ScoaRegion).Include(bs => bs.ScoaCosting).Include(bs => bs.ScoaMsc)
            .OrderBy(bs => bs.ScoaItemId).ToListAsync();
        return Ok(strings.Select(bs => new {
            bs.Id, bs.BudgetVersionId, bs.IsPromoted, bs.BillingBudgetStringBatchId,
            ScoaItemCode = bs.ScoaItem.Code, ScoaItemDesc = bs.ScoaItem.Description,
            ScoaFundCode = bs.ScoaFund.Code, ScoaFunctionCode = bs.ScoaFunction.Code,
            ScoaRegionCode = bs.ScoaRegion.Code,
            bs.Year1Amount, bs.Year2Amount, bs.Year3Amount, bs.Description, bs.SourceModule }));
    }

    // ═══════════════════════════════════════════════════════════════════════
    // COST-REFLECTIVE TARIFF MODELS (BILB12)
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("cost-reflective-tariffs")]
    public async Task<IActionResult> GetCostReflectiveTariffs([FromQuery] int? financialYearId)
    {
        var query = _db.CostReflectiveTariffModels
            .Include(m => m.ServiceCategory)
            .Include(m => m.FinancialYear)
            .Include(m => m.ImplementationPlans)
            .AsQueryable();
        if (financialYearId.HasValue) query = query.Where(m => m.FinancialYearId == financialYearId);
        var models = await query.OrderBy(m => m.ServiceCategoryId).ToListAsync();

        var dtos = models.Select(m => new CostReflectiveTariffModelDto(
            m.Id, m.ServiceCategoryId, m.ServiceCategory.Name, m.FinancialYearId, m.FinancialYear.YearCode,
            m.BaseYearCustomers, m.NewYearCustomers, m.BaseYearVolume, m.NewYearVolume,
            m.ReturnFlowPercent, m.WastewaterTreatedVolume, m.NetworkDemandKva,
            m.ExpenditureRequired, m.GrantAllocated, m.NetRevenueRequired,
            m.FixedCostPerCustomer, m.VariableCostPerUnit, m.TariffRevenueRequired, m.RevenueGap,
            m.IsAffordable, m.AffordabilityNote, m.Status.ToString(),
            m.ImplementationPlans.OrderBy(p => p.PhaseNumber)
                .Select(p => new TariffImplementationPlanDto(p.Id, p.PhaseNumber, p.PhaseYear, p.InterimTariff, p.TargetTariff, p.AffordabilityJustification))
                .ToList())).ToList();
        return Ok(dtos);
    }

    [HttpPost("cost-reflective-tariffs")]
    public async Task<IActionResult> CreateOrUpdateCostReflectiveTariff([FromBody] CreateCostReflectiveTariffDto dto)
    {
        var actor = GetCurrentActor();
        var input = new CostReflectiveTariffModel
        {
            ServiceCategoryId = dto.ServiceCategoryId, FinancialYearId = dto.FinancialYearId,
            BaseYearCustomers = dto.BaseYearCustomers, NewYearCustomers = dto.NewYearCustomers,
            BaseYearVolume = dto.BaseYearVolume, NewYearVolume = dto.NewYearVolume,
            ReturnFlowPercent = dto.ReturnFlowPercent, WastewaterTreatedVolume = dto.WastewaterTreatedVolume,
            NetworkDemandKva = dto.NetworkDemandKva, ExpenditureRequired = dto.ExpenditureRequired,
            GrantAllocated = dto.GrantAllocated, AffordabilityNote = dto.AffordabilityNote
        };
        var model = await _costReflectiveService.CreateOrUpdateModel(dto.ServiceCategoryId, dto.FinancialYearId, input, actor);
        return Ok(model.Id);
    }

    [HttpPost("cost-reflective-tariffs/{id}/submit")]
    public async Task<IActionResult> SubmitCostReflectiveTariff(int id, [FromBody] ApproveDto? dto)
    {
        var model = await _db.CostReflectiveTariffModels.FindAsync(id);
        if (model == null) return NotFound();
        if (model.Status != BillingApprovalStatus.Draft && model.Status != BillingApprovalStatus.ReturnedForCorrection)
            return BadRequest($"Only Draft or ReturnedForCorrection models can be submitted. Current: {model.Status}");

        // Guardrail D.15: Unaffordable tariff requires implementation plan
        var errors = await _costReflectiveService.ValidateBeforeSubmit(id);
        if (errors.Any()) return BadRequest(new { errors });

        var actor = GetCurrentActor();
        model.Status = BillingApprovalStatus.Submitted;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "CostReflectiveTariffModel", EntityId = id, ApprovalType = BillingApprovalType.CostReflectiveTariff, Decision = ApprovalDecision.Submitted, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("CostReflectiveTariffModel", id, "Submitted", actor, $"Cost-reflective tariff model submitted. Gap={model.RevenueGap:C}, Affordable={model.IsAffordable}");
        return Ok();
    }

    /// <summary>
    /// Escalates a Submitted cost-reflective tariff to UnderReview (senior-reviewer
    /// escalation path).  The model must already be in Submitted status; the
    /// Guardrail D.15 re-check at the approve step still applies, so escalation
    /// does not bypass the implementation-plan requirement.
    /// </summary>
    [HttpPost("cost-reflective-tariffs/{id}/escalate")]
    public async Task<IActionResult> EscalateCostReflectiveTariff(int id, [FromBody] ApproveDto? dto)
    {
        var model = await _db.CostReflectiveTariffModels.FindAsync(id);
        if (model == null) return NotFound();
        if (model.Status != BillingApprovalStatus.Submitted)
            return BadRequest($"Only Submitted models can be escalated to UnderReview. Current: {model.Status}");

        var actor = GetCurrentActor();
        model.Status = BillingApprovalStatus.UnderReview;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval
        {
            EntityType   = "CostReflectiveTariffModel", EntityId = id,
            ApprovalType = BillingApprovalType.CostReflectiveTariff,
            Decision     = ApprovalDecision.Escalated, DecidedBy = actor,
            Comment      = dto?.Comment
        });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("CostReflectiveTariffModel", id, "Escalated", actor,
            "Cost-reflective tariff model escalated to UnderReview for senior review.");
        return Ok();
    }

    [HttpPost("cost-reflective-tariffs/{id}/approve")]
    public async Task<IActionResult> ApproveCostReflectiveTariff(int id, [FromBody] ApproveDto? dto)
    {
        var model = await _db.CostReflectiveTariffModels.FindAsync(id);
        if (model == null) return NotFound();
        if (model.Status != BillingApprovalStatus.Submitted && model.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Must be Submitted/UnderReview to approve. Current: {model.Status}");

        // Guardrail D.15 re-check: if the plan was removed after submission an
        // unaffordable model must not skip straight to Approved.
        var approveErrors = await _costReflectiveService.ValidateBeforeSubmit(id);
        if (approveErrors.Any()) return BadRequest(new { errors = approveErrors });


        var actor = GetCurrentActor();
        model.Status = BillingApprovalStatus.Approved;
        model.ModifiedBy = actor; model.ModifiedOn = DateTime.UtcNow;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval { EntityType = "CostReflectiveTariffModel", EntityId = id, ApprovalType = BillingApprovalType.CostReflectiveTariff, Decision = ApprovalDecision.Approved, Comment = dto?.Comment, DecidedBy = actor });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("CostReflectiveTariffModel", id, "Approved", actor, "Cost-reflective tariff model approved");
        return Ok();
    }

    [HttpPost("cost-reflective-tariffs/{id}/return")]
    public async Task<IActionResult> ReturnCostReflectiveTariff(int id, [FromBody] RejectDto? dto)
    {
        var model = await _db.CostReflectiveTariffModels.FindAsync(id);
        if (model == null) return NotFound();
        if (model.Status != BillingApprovalStatus.Submitted && model.Status != BillingApprovalStatus.UnderReview)
            return BadRequest($"Model must be Submitted or UnderReview to return for correction. Current: {model.Status}");
        var actor = GetCurrentActor();   // ActedBy from the request body is never accepted as audit identity
        model.Status = BillingApprovalStatus.ReturnedForCorrection;
        _db.BillingBudgetApprovals.Add(new BillingBudgetApproval
        {
            EntityType = "CostReflectiveTariffModel", EntityId = id,
            ApprovalType = BillingApprovalType.CostReflectiveTariff,
            Decision = ApprovalDecision.Returned, Comment = dto?.Comment, DecidedBy = actor
        });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("CostReflectiveTariffModel", id, "ReturnedForCorrection", actor,
            $"Cost-reflective tariff model returned for correction. Comment: {dto?.Comment}");
        return Ok();
    }

    [HttpPost("cost-reflective-tariffs/{id}/implementation-plans")]
    public async Task<IActionResult> AddImplementationPlan(int id, [FromBody] CreateTariffImplementationPlanDto dto)
    {
        var model = await _db.CostReflectiveTariffModels.FindAsync(id);
        if (model == null) return NotFound();
        if (model.Status == BillingApprovalStatus.Approved)
            return BadRequest("Cannot add implementation plans to an Approved model.");
        if (string.IsNullOrWhiteSpace(dto.AffordabilityJustification))
            return BadRequest("AffordabilityJustification is required for implementation plan phases.");

        var plan = new TariffImplementationPlan
        {
            CostReflectiveTariffModelId = id,
            PhaseNumber = dto.PhaseNumber, PhaseYear = dto.PhaseYear,
            InterimTariff = dto.InterimTariff, TargetTariff = dto.TargetTariff,
            AffordabilityJustification = dto.AffordabilityJustification,
            CreatedBy = GetCurrentActor()
        };
        _db.TariffImplementationPlans.Add(plan);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffImplementationPlan", plan.Id, "Created", GetCurrentActor(),
            $"Phase {dto.PhaseNumber} ({dto.PhaseYear}): interim={dto.InterimTariff:C4}, target={dto.TargetTariff:C4}");
        return Ok(plan.Id);
    }

    [HttpDelete("cost-reflective-tariffs/{modelId}/implementation-plans/{planId}")]
    public async Task<IActionResult> DeleteImplementationPlan(int modelId, int planId, [FromQuery] string? actedBy = null)
    {
        var model = await _db.CostReflectiveTariffModels.FindAsync(modelId);
        if (model == null) return NotFound();

        if (model.Status is BillingApprovalStatus.Submitted
                           or BillingApprovalStatus.UnderReview
                           or BillingApprovalStatus.Approved)
            return Conflict($"Cannot delete an implementation plan while the tariff model is {model.Status}. " +
                            "Return the model for correction first.");

        var plan = await _db.TariffImplementationPlans.FindAsync(planId);
        if (plan == null || plan.CostReflectiveTariffModelId != modelId) return NotFound();

        _db.TariffImplementationPlans.Remove(plan);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("TariffImplementationPlan", planId, "Deleted", GetCurrentActor(),
            $"Phase {plan.PhaseNumber} ({plan.PhaseYear}) deleted from model {modelId}");
        return NoContent();
    }

    // ═══════════════════════════════════════════════════════════════════════
    // DRAFT REVENUE BUDGET & INTEGRATION STATUS
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("draft-revenue-budget")]
    public async Task<IActionResult> GetDraftRevenueBudget([FromQuery] int? financialYearId)
    {
        var fyId = financialYearId ?? (await _db.FinancialYears.FirstOrDefaultAsync(f => f.IsActive))?.Id ?? 0;
        var projections = await _db.RevenueProjections.Include(r => r.ServiceCategory).Include(r => r.ScoaItem)
            .Include(r => r.ScoaFund).Include(r => r.ScoaFunction).Where(r => r.FinancialYearId == fyId).ToListAsync();
        var rateProjections = await _db.PropertyRatesProjections
            .Include(r => r.ServiceCategory)
            .Include(r => r.ScoaItem).Include(r => r.ScoaFund).Include(r => r.ScoaFunction)
            .Where(r => r.FinancialYearId == fyId).ToListAsync();
        var rebateProjections = await _db.RebateProjections.Include(r => r.ServiceCategory).Where(r => r.FinancialYearId == fyId).ToListAsync();
        var billingStrings = await _db.BudgetStrings.Where(bs => bs.SourceModule == SourceModule.BillingBudget).CountAsync();

        var lines = projections.GroupBy(p => p.ServiceCategoryId).Select(g =>
        {
            var svc = g.First().ServiceCategory;
            var rebates = rebateProjections.Where(r => r.ServiceCategoryId == svc.Id).Sum(r => r.Year1Amount);
            var gross = g.Sum(p => p.GrossRevenue);
            return new DraftRevenueLineDto(svc.Id, svc.Name, svc.Type.ToString(), g.First().ScoaItem?.Code, g.First().ScoaItem?.Description, g.First().ScoaFund?.Code, g.First().ScoaFunction?.Code, gross, rebates, gross - rebates, g.Sum(p => p.Year1Amount), g.Sum(p => p.Year2Amount), g.Sum(p => p.Year3Amount));
        }).ToList();

        // Include property rates (GRAP 23) as separate lines — each service category that
        // hasn't already appeared as a GRAP 9 line gets its own line with correct mSCOA codes.
        foreach (var rp in rateProjections.GroupBy(r => r.ServiceCategoryId))
        {
            var svc = rp.First().ServiceCategory;
            if (!lines.Any(l => l.ServiceCategoryId == svc.Id))
            {
                // Use the first projection's mSCOA codes (all projections in one service share
                // the same classification; pick the first non-null code available).
                var first = rp.FirstOrDefault(r => r.ScoaItemId.HasValue) ?? rp.First();
                // GRAP 23: "Rebates" in the line DTO represents total deductions (exemptions + rebates)
                // so that GrossRevenue − Rebates = NetRevenue reconciles for every line.
                var totalDeductions = rp.Sum(r => r.Exemptions) + rp.Sum(r => r.Rebates);
                lines.Add(new DraftRevenueLineDto(
                    svc.Id, $"{svc.Name} (Rates)", svc.Type.ToString(),
                    first.ScoaItem?.Code, first.ScoaItem?.Description,
                    first.ScoaFund?.Code, first.ScoaFunction?.Code,
                    rp.Sum(r => r.GrossRevenue), totalDeductions, rp.Sum(r => r.NetRevenue),
                    rp.Sum(r => r.Year1Amount), rp.Sum(r => r.Year2Amount), rp.Sum(r => r.Year3Amount)));
            }
        }

        // Net revenue = sum of per-line net (GRAP 9 lines already net rebates; GRAP 23 lines
        // already net exemptions+rebates). Do NOT subtract rebateProjections again here.
        var totalGross   = lines.Sum(l => l.GrossRevenue);
        var totalRebates = lines.Sum(l => l.Rebates);
        var totalNet     = lines.Sum(l => l.NetRevenue);
        var draft = new DraftRevenueBudgetDto(
            totalGross, totalRebates, totalNet,
            lines.Sum(l => l.Year1Amount), lines.Sum(l => l.Year2Amount), lines.Sum(l => l.Year3Amount),
            lines, billingStrings);
        return Ok(draft);
    }

    [HttpGet("integration-status")]
    public async Task<IActionResult> GetIntegrationStatus([FromQuery] int? financialYearId)
    {
        var fyId = financialYearId ?? (await _db.FinancialYears.FirstOrDefaultAsync(f => f.IsActive))?.Id ?? 0;
        var projections = await _db.RevenueProjections.Where(r => r.FinancialYearId == fyId).ToListAsync();
        var rebates = await _db.RebateProjections.Where(r => r.FinancialYearId == fyId).ToListAsync();
        var ratesProjs = await _db.PropertyRatesProjections.Where(r => r.FinancialYearId == fyId).ToListAsync();
        var strings = await _db.BudgetStrings.Where(bs => bs.SourceModule == SourceModule.BillingBudget).CountAsync();
        var batches = await _db.BillingBudgetStringBatches
            .Where(b => b.FinancialYearId == fyId && b.Status != BillingApprovalStatus.Approved).CountAsync();

        // Check for mSCOA validation errors
        var validationReport = await _stringService.ValidateMscoaSegments(fyId);

        var overallStatus = strings > 0 && batches == 0 ? "Integrated"
                          : projections.Any(p => p.Status == BillingApprovalStatus.Approved) ? "Ready"
                          : "Pending";

        var status = new BillingIntegrationStatusDto(
            overallStatus,
            projections.Count(p => p.Status == BillingApprovalStatus.Approved),
            projections.Count(p => p.Status != BillingApprovalStatus.Approved),
            rebates.Count(r => r.Status == BillingApprovalStatus.Approved),
            rebates.Count(r => r.Status != BillingApprovalStatus.Approved),
            strings, strings > 0 ? DateTime.UtcNow : null,
            ratesProjs.Count(r => r.Status == BillingApprovalStatus.Approved),
            ratesProjs.Count(r => r.Status != BillingApprovalStatus.Approved),
            batches, !validationReport.IsValid);
        return Ok(status);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // PROJECT BUDGET DRILL-DOWNS (unchanged from original)
    // ═══════════════════════════════════════════════════════════════════════

    [HttpGet("tariff-scenarios/{id}/water-project-budget")]
    public async Task<IActionResult> GetWaterProjectBudget(int id) => await GetServiceProjectBudget<WaterProjectBudgetDto, WaterProjectBudgetItemDto>(id, "0400", (fy, ver, matched, items, y1, y2, y3) => new WaterProjectBudgetDto(fy, ver, matched, items.Count, y1, y2, y3, items.Select(i => new WaterProjectBudgetItemDto(i.ProjectName, i.ScoaCode, i.ScoaDesc, i.Year1, i.Year2, i.Year3)).ToList()));

    [HttpGet("tariff-scenarios/{id}/electricity-project-budget")]
    public async Task<IActionResult> GetElectricityProjectBudget(int id) => await GetServiceProjectBudget<ElectricityProjectBudgetDto, ElectricityProjectBudgetItemDto>(id, "0300", (fy, ver, matched, items, y1, y2, y3) => new ElectricityProjectBudgetDto(fy, ver, matched, items.Count, y1, y2, y3, items.Select(i => new ElectricityProjectBudgetItemDto(i.ProjectName, i.ScoaCode, i.ScoaDesc, i.Year1, i.Year2, i.Year3)).ToList()));

    [HttpGet("tariff-scenarios/{id}/sanitation-project-budget")]
    public async Task<IActionResult> GetSanitationProjectBudget(int id) => await GetServiceProjectBudget<SanitationProjectBudgetDto, SanitationProjectBudgetItemDto>(id, "0500", (fy, ver, matched, items, y1, y2, y3) => new SanitationProjectBudgetDto(fy, ver, matched, items.Count, y1, y2, y3, items.Select(i => new SanitationProjectBudgetItemDto(i.ProjectName, i.ScoaCode, i.ScoaDesc, i.Year1, i.Year2, i.Year3)).ToList()));

    [HttpGet("tariff-scenarios/{id}/refuse-project-budget")]
    public async Task<IActionResult> GetRefuseProjectBudget(int id) => await GetServiceProjectBudget<RefuseProjectBudgetDto, RefuseProjectBudgetItemDto>(id, "0600", (fy, ver, matched, items, y1, y2, y3) => new RefuseProjectBudgetDto(fy, ver, matched, items.Count, y1, y2, y3, items.Select(i => new RefuseProjectBudgetItemDto(i.ProjectName, i.ScoaCode, i.ScoaDesc, i.Year1, i.Year2, i.Year3)).ToList()));

    [HttpGet("tariff-scenarios/{id}/property-rates-project-budget")]
    public async Task<IActionResult> GetPropertyRatesProjectBudget(int id) => await GetServiceProjectBudget<PropertyRatesProjectBudgetDto, PropertyRatesProjectBudgetItemDto>(id, "1800", (fy, ver, matched, items, y1, y2, y3) => new PropertyRatesProjectBudgetDto(fy, ver, matched, items.Count, y1, y2, y3, items.Select(i => new PropertyRatesProjectBudgetItemDto(i.ProjectName, i.ScoaCode, i.ScoaDesc, i.Year1, i.Year2, i.Year3)).ToList()));

    private async Task<IActionResult> GetServiceProjectBudget<TResult, TItem>(
        int scenarioId, string a4Code,
        Func<string, string, int, List<(string ProjectName, string ScoaCode, string ScoaDesc, decimal Year1, decimal Year2, decimal Year3)>, decimal, decimal, decimal, TResult> factory)
    {
        var scenario = await _db.TariffScenarios.Include(s => s.FinancialYear).FirstOrDefaultAsync(s => s.Id == scenarioId);
        if (scenario == null) return NotFound();

        var fyText = scenario.FinancialYear.YearCode;
        var startYear = fyText.Split('/')[0].Trim();
        var versionRow = await _db.Const_Section71_ScoaVersion_Sys
            .Where(v => v.ScoaVersionEnabled && v.ScoaVersionYearStart == startYear).FirstOrDefaultAsync();
        if (versionRow == null) return Ok(factory(fyText, "N/A", 0, new(), 0, 0, 0));

        var scoaVersion = versionRow.ScoaVersionDesc!;
        var longCodes = await _db.Section71_NTMapping
            .Where(m => m.A1ScheduleSheet == "A4" && m.A1ScheduleCode == a4Code && m.ScoaVersion == scoaVersion)
            .Select(m => m.AccountNumberLongCode).Distinct().ToListAsync();
        if (!longCodes.Any()) return Ok(factory(fyText, scoaVersion, 0, new(), 0, 0, 0));

        var scoaRows = await _db.ConstScoaStructureConsolidated
            .Where(s => s.FinYearText == fyText && longCodes.Contains(s.ScoaCode))
            .Select(s => new { s.ScoaID, s.ScoaCode, s.ScoaDesc }).Distinct().ToListAsync();
        var scoaIds = scoaRows.Select(s => s.ScoaID).Distinct().ToList();
        if (!scoaIds.Any()) return Ok(factory(fyText, scoaVersion, longCodes.Count, new(), 0, 0, 0));

        var itemsRaw = await (
            from pi in _db.Plan_ProjectItem
            join pp in _db.Plan_Project on pi.ProjectID equals pp.Project_ID
            let effectiveScoaItemId = _db.Plan_ProjectScoaItem.Where(psi => psi.ProjectID == pi.ProjectID).Select(psi => (int?)psi.ScoaItemID).FirstOrDefault() ?? pi.SCOAItemID
            where scoaIds.Contains(effectiveScoaItemId)
            select new { pp.ProjectName, EffectiveScoaItemId = effectiveScoaItemId, pi.BudgetAmount, pi.BudgetAmountCurP1, pi.BudgetAmountCurP2 }
        ).ToListAsync();

        var scoaMap = scoaRows.GroupBy(s => s.ScoaID).ToDictionary(g => g.Key, g => new { g.First().ScoaCode, g.First().ScoaDesc });
        var items = itemsRaw.Select(i =>
        {
            var scoa = scoaMap.GetValueOrDefault(i.EffectiveScoaItemId);
            return (i.ProjectName ?? "", scoa?.ScoaCode ?? "", scoa?.ScoaDesc ?? "", i.BudgetAmount ?? 0, i.BudgetAmountCurP1 ?? 0, i.BudgetAmountCurP2 ?? 0);
        }).ToList();

        return Ok(factory(fyText, scoaVersion, scoaIds.Count, items, items.Sum(i => i.Item4), items.Sum(i => i.Item5), items.Sum(i => i.Item6)));
    }
}
