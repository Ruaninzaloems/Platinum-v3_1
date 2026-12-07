using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PlatinumBudget.Api.Data;
using PlatinumBudget.Api.Models;

namespace PlatinumBudget.Api.Controllers;

[ApiController]
[Route("api/constants")]
public class SystemConstantsController : ControllerBase
{
    private readonly BudgetDbContext _db;

    public SystemConstantsController(BudgetDbContext db)
    {
        _db = db;
    }

    [HttpGet("budget-consumption-processes")]
    public async Task<IActionResult> GetBudgetConsumptionProcesses([FromQuery] bool? enabledOnly)
    {
        var query = _db.Const_BudgetConsumptionProcess_Sys.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.BudgetConsumptionProcessEnabled);
        return Ok(await query.OrderBy(x => x.BudgetConsumptionProcess_ID).ToListAsync());
    }

    [HttpGet("budget-consumption-processes/{id}")]
    public async Task<IActionResult> GetBudgetConsumptionProcess(int id)
    {
        var item = await _db.Const_BudgetConsumptionProcess_Sys.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("budget-split-options")]
    public async Task<IActionResult> GetBudgetSplitOptions([FromQuery] bool? enabledOnly)
    {
        var query = _db.Const_BudgetSplitOptions.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled);
        return Ok(await query.OrderBy(x => x.DivideBy_ID).ToListAsync());
    }

    [HttpGet("budget-split-options/{id}")]
    public async Task<IActionResult> GetBudgetSplitOption(int id)
    {
        var item = await _db.Const_BudgetSplitOptions.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("budget-transaction-types")]
    public async Task<IActionResult> GetBudgetTransactionTypes([FromQuery] bool? enabledOnly)
    {
        var query = _db.Const_BudgetTransactionType_sys.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled == true);
        return Ok(await query.OrderBy(x => x.BudgetTransactionType_ID).ToListAsync());
    }

    [HttpGet("budget-transaction-types/{id}")]
    public async Task<IActionResult> GetBudgetTransactionType(int id)
    {
        var item = await _db.Const_BudgetTransactionType_sys.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("budget-validation-rules")]
    public async Task<IActionResult> GetBudgetValidationRules([FromQuery] bool? enabledOnly)
    {
        var query = _db.Const_BudgetValidationRule_Sys.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.BudgetValidationRuleEnabled);
        return Ok(await query.OrderBy(x => x.BudgetValidationRule_ID).ToListAsync());
    }

    [HttpGet("budget-validation-rules/{id}")]
    public async Task<IActionResult> GetBudgetValidationRule(int id)
    {
        var item = await _db.Const_BudgetValidationRule_Sys.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("plan-adjustment-reasons")]
    public async Task<IActionResult> GetPlanAdjustmentReasons([FromQuery] bool? enabledOnly, [FromQuery] string? finYear)
    {
        var query = _db.Const_PlanAdjustmentReason_sys.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled);
        if (!string.IsNullOrEmpty(finYear)) query = query.Where(x => x.FinYear == finYear);
        return Ok(await query.OrderBy(x => x.Number).ThenBy(x => x.AdjustmentReason_ID).ToListAsync());
    }

    [HttpGet("plan-adjustment-reasons/{id}")]
    public async Task<IActionResult> GetPlanAdjustmentReason(int id)
    {
        var item = await _db.Const_PlanAdjustmentReason_sys.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("plan-adjustment-types")]
    public async Task<IActionResult> GetPlanAdjustmentTypes([FromQuery] bool? enabledOnly, [FromQuery] string? finYear)
    {
        var query = _db.Const_PlanAdjustmentType_sys.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled);
        if (!string.IsNullOrEmpty(finYear)) query = query.Where(x => x.FinYear == finYear);
        return Ok(await query.OrderBy(x => x.Number).ThenBy(x => x.AdjustmentType_ID).ToListAsync());
    }

    [HttpGet("plan-adjustment-types/{id}")]
    public async Task<IActionResult> GetPlanAdjustmentType(int id)
    {
        var item = await _db.Const_PlanAdjustmentType_sys.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("plan-capital-operational-types")]
    public async Task<IActionResult> GetPlanCapitalOperationalTypes([FromQuery] bool? enabledOnly)
    {
        var query = _db.Const_PlanCapitalOperationalTypes_sys.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled);
        return Ok(await query.OrderBy(x => x.SortOrder).ThenBy(x => x.Type_ID).ToListAsync());
    }

    [HttpGet("plan-capital-operational-types/{id}")]
    public async Task<IActionResult> GetPlanCapitalOperationalType(int id)
    {
        var item = await _db.Const_PlanCapitalOperationalTypes_sys.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("plan-virement-rules")]
    public async Task<IActionResult> GetPlanVirementRules([FromQuery] bool? enabledOnly, [FromQuery] string? finYear, [FromQuery] int? policyVersionId)
    {
        var query = _db.Const_PlanVirementRules_sys.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled);
        if (!string.IsNullOrEmpty(finYear)) query = query.Where(x => x.FinYear == finYear);
        if (policyVersionId.HasValue) query = query.Where(x => x.VirementPolicyVersionID == policyVersionId);
        return Ok(await query.OrderBy(x => x.Priority).ThenBy(x => x.VirementRule_ID).ToListAsync());
    }

    [HttpGet("plan-virement-rules/{id}")]
    public async Task<IActionResult> GetPlanVirementRule(int id)
    {
        var item = await _db.Const_PlanVirementRules_sys.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("idp-level-description-details")]
    public async Task<IActionResult> GetIdpLevelDescriptionDetails([FromQuery] int? headerId, [FromQuery] int? levelNumber)
    {
        var query = _db.ConstIdpLevelDescriptionDetails.AsQueryable();
        if (headerId.HasValue) query = query.Where(x => x.IDPLevelDescHeaderID == headerId);
        if (levelNumber.HasValue) query = query.Where(x => x.IDPLevelNumber == levelNumber);
        return Ok(await query.OrderBy(x => x.IDPLevelNumber).ThenBy(x => x.IDPLevelDescDetail_ID).ToListAsync());
    }

    [HttpGet("idp-level-description-details/{id}")]
    public async Task<IActionResult> GetIdpLevelDescriptionDetail(int id)
    {
        var item = await _db.ConstIdpLevelDescriptionDetails.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("idp-level-description-headers")]
    public async Task<IActionResult> GetIdpLevelDescriptionHeaders([FromQuery] string? financialYear)
    {
        var query = _db.ConstIdpLevelDescriptionHeaders.AsQueryable();
        if (!string.IsNullOrEmpty(financialYear)) query = query.Where(x => x.FinancialYear == financialYear);
        return Ok(await query.OrderBy(x => x.FinancialYear).ThenBy(x => x.IDPLevelDescHeader_ID).ToListAsync());
    }

    [HttpGet("idp-level-description-headers/{id}")]
    public async Task<IActionResult> GetIdpLevelDescriptionHeader(int id)
    {
        var item = await _db.ConstIdpLevelDescriptionHeaders.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("idp-national-kpa-details")]
    public async Task<IActionResult> GetIdpNationalKpaDetails([FromQuery] bool? enabledOnly, [FromQuery] int? headerId)
    {
        var query = _db.ConstIdpNationalKpaDetails.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.NationalKPAEnabled == true);
        if (headerId.HasValue) query = query.Where(x => x.NationalKPAHeaderID == headerId);
        return Ok(await query.OrderBy(x => x.NationalKPANumber).ThenBy(x => x.NationalKPADetail_ID).ToListAsync());
    }

    [HttpGet("idp-national-kpa-details/{id}")]
    public async Task<IActionResult> GetIdpNationalKpaDetail(int id)
    {
        var item = await _db.ConstIdpNationalKpaDetails.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("idp-national-kpa-headers")]
    public async Task<IActionResult> GetIdpNationalKpaHeaders([FromQuery] string? financialYear)
    {
        var query = _db.ConstIdpNationalKpaHeaders.AsQueryable();
        if (!string.IsNullOrEmpty(financialYear)) query = query.Where(x => x.FinancialYear == financialYear);
        return Ok(await query.OrderBy(x => x.FinancialYear).ThenBy(x => x.NationalKPAHeader_ID).ToListAsync());
    }

    [HttpGet("idp-national-kpa-headers/{id}")]
    public async Task<IActionResult> GetIdpNationalKpaHeader(int id)
    {
        var item = await _db.ConstIdpNationalKpaHeaders.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("idp-items")]
    public async Task<IActionResult> GetIdpItems([FromQuery] string? financialYear, [FromQuery] int? levelNumber, [FromQuery] int? parentId, [FromQuery] bool? isProj)
    {
        var query = _db.IdpItems.AsQueryable();
        if (!string.IsNullOrEmpty(financialYear)) query = query.Where(x => x.FinancialYear == financialYear);
        if (levelNumber.HasValue) query = query.Where(x => x.IDPLevelNumber == levelNumber);
        if (parentId.HasValue) query = query.Where(x => x.ItemParentID == parentId);
        if (isProj.HasValue) query = query.Where(x => x.isProj == isProj);
        return Ok(await query.OrderBy(x => x.IDPLevelNumber).ThenBy(x => x.ItemOrderID).ThenBy(x => x.Item_ID).ToListAsync());
    }

    [HttpGet("idp-items/with-path")]
    public async Task<IActionResult> GetIdpItemsWithPath([FromQuery] string? financialYear)
    {
        var fy = string.IsNullOrEmpty(financialYear) ? "2025/2026" : financialYear;

        var header = await _db.ConstIdpLevelDescriptionHeaders
            .Where(h => h.FinancialYear == fy)
            .FirstOrDefaultAsync();
        var maxLevel = header?.IDPNumLevel ?? 5;

        var allItems = await _db.IdpItems
            .Where(x => x.FinancialYear == fy && x.IDPLevelNumber < 50)
            .OrderBy(x => x.IDPLevelNumber).ThenBy(x => x.ItemOrderID).ThenBy(x => x.Item_ID)
            .ToListAsync();

        var map = allItems.ToDictionary(x => x.Item_ID);

        string BuildPath(IdpItem item)
        {
            var parts = new List<string>();
            var current = item;
            while (current != null)
            {
                parts.Insert(0, current.ItemDesc ?? "");
                current = current.ItemParentID.HasValue && map.ContainsKey(current.ItemParentID.Value)
                    ? map[current.ItemParentID.Value]
                    : null;
            }
            return string.Join(" > ", parts);
        }

        var leafItems = allItems.Where(x => x.IDPLevelNumber == maxLevel);

        var result = leafItems.Select(x => new
        {
            item_ID = x.Item_ID,
            itemDesc = x.ItemDesc,
            idpLevelNumber = x.IDPLevelNumber,
            itemParentID = x.ItemParentID,
            financialYear = x.FinancialYear,
            path = BuildPath(x)
        });

        return Ok(result);
    }

    [HttpGet("idp-items/{id}")]
    public async Task<IActionResult> GetIdpItem(int id)
    {
        var item = await _db.IdpItems.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("scoa-function-structure-consolidated")]
    public async Task<IActionResult> GetScoaFunctionStructureConsolidated([FromQuery] bool? enabledOnly, [FromQuery] string? finYearText, [FromQuery] int? parentId, [FromQuery] bool? rootOnly, [FromQuery] string? postingLevel, [FromQuery] string? search, [FromQuery] int? take)
    {
        var query = _db.ConstScoaFunctionStructureConsolidated.AsQueryable();
        if (enabledOnly == true)          query = query.Where(x => x.Enabled == true);
        if (!string.IsNullOrEmpty(finYearText)) query = query.Where(x => x.FinYearText == finYearText);
        if (parentId.HasValue)            query = query.Where(x => x.ScoaParentID == parentId);
        if (rootOnly == true)             query = query.Where(x => x.ScoaParentID == null || x.ScoaParentID == 0);
        if (!string.IsNullOrEmpty(postingLevel)) query = query.Where(x => x.PostingLevel == postingLevel);
        if (!string.IsNullOrEmpty(search))
            query = query.Where(x => (x.ScoaCode != null && x.ScoaCode.Contains(search)) ||
                                     (x.ScoaShortDesc != null && x.ScoaShortDesc.Contains(search)) ||
                                     (x.ScoaDesc != null && x.ScoaDesc.Contains(search)) ||
                                     (x.NTScoaID != null && x.NTScoaID.Contains(search)));
        var ordered = query.OrderBy(x => x.LevelID).ThenBy(x => x.ScoaID);
        var result = take.HasValue ? await ordered.Take(take.Value).ToListAsync() : await ordered.ToListAsync();
        return Ok(result);
    }

    [HttpGet("scoa-function-structure-consolidated/{id}")]
    public async Task<IActionResult> GetScoaFunctionStructureConsolidatedById(int id)
    {
        var item = await _db.ConstScoaFunctionStructureConsolidated.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("scoa-funds-structure-consolidated")]
    public async Task<IActionResult> GetScoaFundsStructureConsolidated([FromQuery] bool? enabledOnly, [FromQuery] string? finYearText, [FromQuery] int? levelID, [FromQuery] int? parentId, [FromQuery] bool? rootOnly, [FromQuery] string? postingLevel, [FromQuery] string? search, [FromQuery] int? take)
    {
        var query = _db.ConstScoaFundsStructureConsolidated.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled == true);
        if (!string.IsNullOrEmpty(finYearText)) query = query.Where(x => x.FinYearText == finYearText);
        if (levelID.HasValue) query = query.Where(x => x.LevelID == levelID);
        if (parentId.HasValue) query = query.Where(x => x.ScoaParentID == parentId);
        if (rootOnly == true) query = query.Where(x => x.ScoaParentID == null || x.ScoaParentID == 0);
        if (!string.IsNullOrEmpty(postingLevel)) query = query.Where(x => x.PostingLevel == postingLevel);
        if (!string.IsNullOrEmpty(search))
            query = query.Where(x => (x.ScoaCode != null && x.ScoaCode.Contains(search)) ||
                                     (x.ScoaShortDesc != null && x.ScoaShortDesc.Contains(search)) ||
                                     (x.ScoaDesc != null && x.ScoaDesc.Contains(search)) ||
                                     (x.NTScoaID != null && x.NTScoaID.Contains(search)));
        var ordered = query.OrderBy(x => x.LevelID).ThenBy(x => x.ScoaID);
        var result = take.HasValue ? await ordered.Take(take.Value).ToListAsync() : await ordered.ToListAsync();
        return Ok(result);
    }

    [HttpGet("scoa-funds-structure-consolidated/{id}")]
    public async Task<IActionResult> GetScoaFundsStructureConsolidatedById(int id)
    {
        var item = await _db.ConstScoaFundsStructureConsolidated.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("scoa-project-structure-consolidated")]
    public async Task<IActionResult> GetScoaProjectStructureConsolidated([FromQuery] bool? enabledOnly, [FromQuery] string? finYearText, [FromQuery] int? levelID, [FromQuery] int? parentId, [FromQuery] bool? rootOnly, [FromQuery] string? postingLevel, [FromQuery] string? search, [FromQuery] int? take)
    {
        var query = _db.ConstScoaProjectStructureConsolidated.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled == true);
        if (!string.IsNullOrEmpty(finYearText)) query = query.Where(x => x.FinYearText == finYearText);
        if (levelID.HasValue) query = query.Where(x => x.LevelID == levelID);
        if (parentId.HasValue) query = query.Where(x => x.ScoaParentID == parentId);
        if (rootOnly == true) query = query.Where(x => x.ScoaParentID == null || x.ScoaParentID == 0);
        if (!string.IsNullOrEmpty(postingLevel)) query = query.Where(x => x.PostingLevel == postingLevel);
        if (!string.IsNullOrEmpty(search))
            query = query.Where(x => (x.ScoaCode != null && x.ScoaCode.Contains(search)) ||
                                     (x.ScoaShortDesc != null && x.ScoaShortDesc.Contains(search)) ||
                                     (x.ScoaDesc != null && x.ScoaDesc.Contains(search)) ||
                                     (x.NTScoaID != null && x.NTScoaID.Contains(search)));
        var ordered = query.OrderBy(x => x.LevelID).ThenBy(x => x.ScoaID);
        var result = take.HasValue ? await ordered.Take(take.Value).ToListAsync() : await ordered.ToListAsync();
        return Ok(result);
    }

    [HttpGet("scoa-project-structure-consolidated/{id}")]
    public async Task<IActionResult> GetScoaProjectStructureConsolidatedById(int id)
    {
        var item = await _db.ConstScoaProjectStructureConsolidated.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("scoa-regional-structure-consolidated")]
    public async Task<IActionResult> GetScoaRegionalStructureConsolidated([FromQuery] bool? enabledOnly, [FromQuery] string? finYearText, [FromQuery] int? levelID, [FromQuery] int? parentId, [FromQuery] bool? rootOnly, [FromQuery] string? postingLevel, [FromQuery] string? search, [FromQuery] int? take)
    {
        var query = _db.ConstScoaRegionalStructureConsolidated.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled == true);
        if (!string.IsNullOrEmpty(finYearText)) query = query.Where(x => x.FinYearText == finYearText);
        if (levelID.HasValue) query = query.Where(x => x.LevelID == levelID);
        if (parentId.HasValue) query = query.Where(x => x.ScoaParentID == parentId.Value);
        if (rootOnly == true)  query = query.Where(x => x.ScoaParentID == null || x.ScoaParentID == 0);
        if (!string.IsNullOrEmpty(postingLevel)) query = query.Where(x => x.PostingLevel == postingLevel);
        if (!string.IsNullOrEmpty(search))
            query = query.Where(x => (x.ScoaCode != null && x.ScoaCode.Contains(search)) ||
                                     (x.ScoaShortDesc != null && x.ScoaShortDesc.Contains(search)) ||
                                     (x.ScoaDesc != null && x.ScoaDesc.Contains(search)) ||
                                     (x.NTScoaID != null && x.NTScoaID.Contains(search)));
        var ordered = query.OrderBy(x => x.LevelID).ThenBy(x => x.ScoaID);
        var result = take.HasValue ? await ordered.Take(take.Value).ToListAsync() : await ordered.ToListAsync();
        return Ok(result);
    }

    [HttpGet("scoa-regional-structure-consolidated/{id}")]
    public async Task<IActionResult> GetScoaRegionalStructureConsolidatedById(int id)
    {
        var item = await _db.ConstScoaRegionalStructureConsolidated.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("scoa-structure-consolidated")]
    public async Task<IActionResult> GetScoaStructureConsolidated([FromQuery] bool? enabledOnly, [FromQuery] string? finYearText, [FromQuery] string? scoaFile, [FromQuery] int? levelID, [FromQuery] int? parentId, [FromQuery] bool? rootOnly, [FromQuery] string? postingLevel, [FromQuery] string? search, [FromQuery] string? scoaCodePrefix, [FromQuery] int? take)
    {
        var query = _db.ConstScoaStructureConsolidated.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled == true);
        if (!string.IsNullOrEmpty(finYearText)) query = query.Where(x => x.FinYearText == finYearText);
        if (!string.IsNullOrEmpty(scoaFile)) query = query.Where(x => x.NTSCOAFile == scoaFile);
        if (levelID.HasValue) query = query.Where(x => x.LevelID == levelID);
        if (parentId.HasValue) query = query.Where(x => x.ScoaParentID == parentId);
        if (rootOnly == true) query = query.Where(x => x.ScoaParentID == null || x.ScoaParentID == 0);
        if (!string.IsNullOrEmpty(postingLevel)) query = query.Where(x => x.PostingLevel == postingLevel);
        if (!string.IsNullOrEmpty(scoaCodePrefix)) query = query.Where(x => x.ScoaCode != null && x.ScoaCode.StartsWith(scoaCodePrefix));
        if (!string.IsNullOrEmpty(search))
            query = query.Where(x => (x.ScoaCode != null && x.ScoaCode.Contains(search)) ||
                                     (x.ScoaShortDesc != null && x.ScoaShortDesc.Contains(search)) ||
                                     (x.ScoaDesc != null && x.ScoaDesc.Contains(search)) ||
                                     (x.NTScoaID != null && x.NTScoaID.Contains(search)));
        var ordered = query.OrderBy(x => x.NTSCOAFile).ThenBy(x => x.LevelID).ThenBy(x => x.ScoaID);
        var result = take.HasValue ? await ordered.Take(take.Value).ToListAsync() : await ordered.ToListAsync();
        return Ok(result);
    }

    [HttpGet("scoa-structure-consolidated/{id}")]
    public async Task<IActionResult> GetScoaStructureConsolidatedById(int id)
    {
        var item = await _db.ConstScoaStructureConsolidated.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("scoa-costing-structure-consolidated")]
    public async Task<IActionResult> GetScoaCostingStructureConsolidated([FromQuery] bool? enabledOnly, [FromQuery] string? finYearText, [FromQuery] string? scoaFile, [FromQuery] int? parentId, [FromQuery] bool? rootOnly, [FromQuery] string? postingLevel, [FromQuery] string? search, [FromQuery] int? take)
    {
        var query = _db.ConstScoaCostingStructureConsolidated.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled == true);
        if (!string.IsNullOrEmpty(finYearText)) query = query.Where(x => x.FinYearText == finYearText);
        if (!string.IsNullOrEmpty(scoaFile)) query = query.Where(x => x.NTSCOAFile == scoaFile);
        if (parentId.HasValue)
            query = query.Where(x => x.ScoaParentID == parentId.Value);
        else if (rootOnly == true)
            query = query.Where(x => x.ScoaParentID == null || x.ScoaParentID == 0);
        if (!string.IsNullOrEmpty(postingLevel)) query = query.Where(x => x.PostingLevel == postingLevel);
        if (!string.IsNullOrEmpty(search))
            query = query.Where(x => (x.ScoaCode != null && x.ScoaCode.Contains(search)) ||
                                     (x.ScoaShortDesc != null && x.ScoaShortDesc.Contains(search)) ||
                                     (x.ScoaDesc != null && x.ScoaDesc.Contains(search)) ||
                                     (x.NTScoaID != null && x.NTScoaID.Contains(search)));
        var ordered = query.OrderBy(x => x.LevelID).ThenBy(x => x.ScoaID);
        var result = take.HasValue ? await ordered.Take(take.Value).ToListAsync() : await ordered.ToListAsync();
        return Ok(result);
    }

    [HttpGet("scoa-costing-structure-consolidated/{id}")]
    public async Task<IActionResult> GetScoaCostingStructureConsolidatedById(int id)
    {
        var item = await _db.ConstScoaCostingStructureConsolidated.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpGet("budget-used-scoa-segments")]
    public async Task<IActionResult> GetBudgetUsedScoaSegments([FromQuery] string finYearText)
    {
        if (string.IsNullOrWhiteSpace(finYearText))
            return BadRequest("finYearText is required.");

        var budgetLines = _db.Plan_ProjectItem
            .Where(x => x.FinYear == finYearText && x.ZeroBudgetItem != true);

        var itemIds = await budgetLines.Select(x => x.SCOAItemID).Distinct().ToListAsync();
        var fundIds = await budgetLines.Where(x => x.SCOAFundId.HasValue)
            .Select(x => x.SCOAFundId!.Value).Distinct().ToListAsync();
        var functionIds = await budgetLines.Where(x => x.SCOAFunctionId.HasValue)
            .Select(x => x.SCOAFunctionId!.Value).Distinct().ToListAsync();
        var regionIds = await budgetLines.Where(x => x.SCOARegionId.HasValue)
            .Select(x => x.SCOARegionId!.Value).Distinct().ToListAsync();
        var costingIds = await budgetLines.Where(x => x.SCOACostingID.HasValue)
            .Select(x => x.SCOACostingID!.Value).Distinct().ToListAsync();
        var divisionIds = await budgetLines.Where(x => x.DivisionId.HasValue)
            .Select(x => x.DivisionId!.Value).Distinct().ToListAsync();
        var projectIds = await budgetLines.Select(x => x.ProjectID).Distinct().ToListAsync();
        var scoaProjectIds = await _db.Plan_Project
            .Where(x => projectIds.Contains(x.Project_ID) && x.FinYear == finYearText)
            .Select(x => x.ScoaProjectID).Distinct().ToListAsync();

        var items = await _db.ConstScoaStructureConsolidated
            .Where(x => itemIds.Contains(x.ScoaID)
                && x.FinYearText == finYearText && x.Enabled == true && x.PostingLevel == "Yes"
                && x.ScoaCode != null && x.ScoaCode.StartsWith("IR003008"))
            .OrderBy(x => x.ScoaCode)
            .Select(x => new { id = x.ScoaID, code = x.ScoaCode, description = x.ScoaShortDesc ?? x.ScoaDesc })
            .ToListAsync();
        var funds = await _db.ConstScoaFundsStructureConsolidated
            .Where(x => fundIds.Contains(x.ScoaID)
                && x.FinYearText == finYearText && x.Enabled == true && x.PostingLevel == "Yes")
            .OrderBy(x => x.ScoaCode)
            .Select(x => new { id = x.ScoaID, code = x.ScoaCode, description = x.ScoaShortDesc ?? x.ScoaDesc })
            .ToListAsync();
        var functions = await _db.ConstScoaFunctionStructureConsolidated
            .Where(x => functionIds.Contains(x.ScoaID)
                && x.FinYearText == finYearText && x.Enabled == true && x.PostingLevel == "Yes")
            .OrderBy(x => x.ScoaCode)
            .Select(x => new { id = x.ScoaID, code = x.ScoaCode, description = x.ScoaShortDesc ?? x.ScoaDesc })
            .ToListAsync();
        var regions = await _db.ConstScoaRegionalStructureConsolidated
            .Where(x => regionIds.Contains(x.ScoaID)
                && x.FinYearText == finYearText && x.Enabled == true && x.PostingLevel == "Yes")
            .OrderBy(x => x.ScoaCode)
            .Select(x => new { id = x.ScoaID, code = x.ScoaCode, description = x.ScoaShortDesc ?? x.ScoaDesc })
            .ToListAsync();
        var costings = await _db.ConstScoaCostingStructureConsolidated
            .Where(x => costingIds.Contains(x.ScoaID)
                && x.FinYearText == finYearText && x.Enabled == true && x.PostingLevel == "Yes")
            .OrderBy(x => x.ScoaCode)
            .Select(x => new { id = x.ScoaID, code = x.ScoaCode, description = x.ScoaShortDesc ?? x.ScoaDesc })
            .ToListAsync();
        var projects = await _db.ConstScoaProjectStructureConsolidated
            .Where(x => scoaProjectIds.Contains(x.ScoaID)
                && x.FinYearText == finYearText && x.Enabled == true && x.PostingLevel == "Yes")
            .OrderBy(x => x.ScoaCode)
            .Select(x => new { id = x.ScoaID, code = x.ScoaCode, description = x.ScoaShortDesc ?? x.ScoaDesc })
            .ToListAsync();
        var mscs = await _db.Const_Division
            .Where(x => divisionIds.Contains(x.Division_ID) && x.Enabled)
            .OrderBy(x => x.DivisionCode)
            .Select(x => new { id = x.Division_ID, code = x.DivisionCode, description = x.DivisionDesc })
            .ToListAsync();

        return Ok(new { items, funds, functions, regions, costings, projects, mscs });
    }

    [HttpGet("project-types")]
    public async Task<IActionResult> GetProjectTypes([FromQuery] string? finYear, [FromQuery] bool? enabledOnly)
    {
        var query = _db.ConstProjectTypes.AsQueryable();
        if (!string.IsNullOrEmpty(finYear)) query = query.Where(x => x.FinYear == finYear);
        if (enabledOnly == true) query = query.Where(x => x.Enabled);
        return Ok(await query.OrderBy(x => x.ProjectType_ID).ToListAsync());
    }

    [HttpGet("project-types/{id}")]
    public async Task<IActionResult> GetProjectType(int id)
    {
        var item = await _db.ConstProjectTypes.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    [HttpPost("project-types")]
    public async Task<IActionResult> CreateProjectType([FromBody] ConstProjectType model)
    {
        _db.ConstProjectTypes.Add(model);
        await _db.SaveChangesAsync();
        return CreatedAtAction(nameof(GetProjectType), new { id = model.ProjectType_ID }, model);
    }

    [HttpPut("project-types/{id}")]
    public async Task<IActionResult> UpdateProjectType(int id, [FromBody] ConstProjectType model)
    {
        if (id != model.ProjectType_ID) return BadRequest();
        _db.Entry(model).State = Microsoft.EntityFrameworkCore.EntityState.Modified;
        try { await _db.SaveChangesAsync(); } catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { if (!await _db.ConstProjectTypes.AnyAsync(e => e.ProjectType_ID == id)) return NotFound(); throw; }
        return NoContent();
    }

    [HttpDelete("project-types/{id}")]
    public async Task<IActionResult> DeleteProjectType(int id)
    {
        var item = await _db.ConstProjectTypes.FindAsync(id);
        if (item == null) return NotFound();
        _db.ConstProjectTypes.Remove(item);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("statuses")]
    public async Task<IActionResult> GetStatuses([FromQuery] bool? enabledOnly, [FromQuery] string? usedBy)
    {
        var query = _db.ConstStatuses.AsQueryable();
        if (enabledOnly == true) query = query.Where(x => x.Enabled);
        if (!string.IsNullOrEmpty(usedBy)) query = query.Where(x => x.UsedBy == usedBy);
        return Ok(await query.OrderBy(x => x.Status_ID).ToListAsync());
    }

    [HttpGet("statuses/{id}")]
    public async Task<IActionResult> GetStatus(int id)
    {
        var item = await _db.ConstStatuses.FindAsync(id);
        return item == null ? NotFound() : Ok(item);
    }

    // ── Municipal Classification tree ─────────────────────────────────────
    // rootOnly=true  → Const_Department nodes
    // deptId={id}    → root Const_Division nodes for that dept (DivisionParentID IS NULL)
    // parentId={id}  → child Const_Division nodes for that parent division
    [HttpGet("municipal-classification-tree")]
    public async Task<IActionResult> GetMunicipalClassificationTree(
        [FromQuery] bool? rootOnly,
        [FromQuery] int? deptId,
        [FromQuery] int? parentId)
    {
        if (rootOnly == true)
        {
            var depts = await _db.Const_Department
                .Where(d => d.Enabled)
                .OrderBy(d => d.DepartmentCode)
                .ToListAsync();

            var deptIds = depts.Select(d => d.Department_ID).ToList();
            var hasChildDiv = (await _db.Const_Division
                .Where(d => deptIds.Contains(d.DepartmentID) && d.DivisionParentID == null && d.Enabled)
                .Select(d => d.DepartmentID)
                .Distinct()
                .ToListAsync()).ToHashSet();

            return Ok(depts.Select(d => new
            {
                id       = d.Department_ID,
                code     = d.DepartmentCode,
                label    = !string.IsNullOrEmpty(d.DepartmentCode) && !string.IsNullOrEmpty(d.DepartmentDesc)
                           ? $"{d.DepartmentCode} - {d.DepartmentDesc}"
                           : d.DepartmentCode ?? d.DepartmentDesc,
                nodeType = "dept",
                isLeaf   = false
            }));
        }

        if (deptId.HasValue)
        {
            var rootDivs = await _db.Const_Division
                .Where(d => d.DepartmentID == deptId.Value && d.DivisionParentID == null && d.Enabled)
                .OrderBy(d => d.DivisionCode)
                .ToListAsync();

            var divIds = rootDivs.Select(d => d.Division_ID).ToList();
            var hasChildren = (await _db.Const_Division
                .Where(d => d.DivisionParentID.HasValue && divIds.Contains(d.DivisionParentID.Value) && d.Enabled)
                .Select(d => d.DivisionParentID!.Value)
                .Distinct()
                .ToListAsync()).ToHashSet();

            return Ok(rootDivs.Select(d => new
            {
                id       = d.Division_ID,
                code     = d.DivisionCode,
                label    = !string.IsNullOrEmpty(d.DivisionCode) && !string.IsNullOrEmpty(d.DivisionDesc)
                           ? $"{d.DivisionCode} - {d.DivisionDesc}"
                           : d.DivisionCode ?? d.DivisionDesc,
                nodeType = "div",
                isLeaf   = !hasChildren.Contains(d.Division_ID)
            }));
        }

        if (parentId.HasValue)
        {
            var children = await _db.Const_Division
                .Where(d => d.DivisionParentID == parentId.Value && d.Enabled)
                .OrderBy(d => d.DivisionCode)
                .ToListAsync();

            var childIds = children.Select(d => d.Division_ID).ToList();
            var hasGrandChildren = (await _db.Const_Division
                .Where(d => d.DivisionParentID.HasValue && childIds.Contains(d.DivisionParentID.Value) && d.Enabled)
                .Select(d => d.DivisionParentID!.Value)
                .Distinct()
                .ToListAsync()).ToHashSet();

            return Ok(children.Select(d => new
            {
                id       = d.Division_ID,
                code     = d.DivisionCode,
                label    = !string.IsNullOrEmpty(d.DivisionCode) && !string.IsNullOrEmpty(d.DivisionDesc)
                           ? $"{d.DivisionCode} - {d.DivisionDesc}"
                           : d.DivisionCode ?? d.DivisionDesc,
                nodeType = "div",
                isLeaf   = !hasGrandChildren.Contains(d.Division_ID)
            }));
        }

        return BadRequest("Provide rootOnly=true, deptId, or parentId");
    }

    // ──────────────────────────────────────────────────────────
    // GET /api/constants/project-items?finYear=&search=
    // Returns Const_ProjectItem entries (Enabled=true, filtered by FinYear and optional search text)
    // ──────────────────────────────────────────────────────────
    [HttpGet("project-items")]
    public async Task<IActionResult> GetProjectItems([FromQuery] string? finYear, [FromQuery] string? search)
    {
        var query = _db.Const_ProjectItem.Where(x => x.Enabled);
        if (!string.IsNullOrWhiteSpace(finYear))
            query = query.Where(x => x.FinYear == finYear || x.FinYear == null);
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(x => x.Code != null && x.Code.ToLower().Contains(search.ToLower()));

        var results = await query
            .OrderBy(x => x.Code)
            .Select(x => new { id = x.ProjectItem_ID, code = x.Code, description = x.Description, finYear = x.FinYear })
            .ToListAsync();

        return Ok(results);
    }
}
