using Microsoft.AspNetCore.Mvc;
using Dapper;
using AssetManagement.Data;
using AssetManagement.Services;
using ClosedXML.Excel;
using System.Collections.Concurrent;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/asset-split-combine")]
public class AssetSplitCombineController : ControllerBase
{
    private readonly DbConnectionFactory _db;
    private readonly TransactionService _txnService;

    private static readonly ConcurrentDictionary<int, SemaphoreSlim> _jobLocks = new();

    private static readonly string[] SplitHeaders = {
        "TransactionType",
        "ParentAssetNumber", "EffectiveDate", "FinYear", "NewAssetDescription", "NewAssetNumber", "ComponentIndicator",
        "AssetClassId", "AssetCategoryId", "AssetSubCategoryId", "AssetTypeId", "MeasurementTypeId",
        "CostAllocation", "AccDepAllocation", "AccImpAllocation", "RevalAllocation",
        "ResidualValue", "UsefulLifeMonths",
        "DebitCostPPI", "CreditCostPPI", "DebitAccDepPPI", "CreditAccDepPPI",
        "DebitAccImpPPI", "CreditAccImpPPI", "DebitRevalPPI", "CreditRevalPPI",
        "Reason"
    };

    private static readonly string[] CombineHeaders = {
        "TransactionType",
        "SurvivingAssetNumber", "CombinedAssetNumber", "EffectiveDate", "FinYear",
        "CostAmount", "AccDepAmount", "AccImpAmount", "RevalAmount",
        "AssetClassId", "AssetCategoryId", "AssetSubCategoryId", "AssetTypeId", "MeasurementTypeId",
        "DebitCostPPI", "CreditCostPPI", "DebitAccDepPPI", "CreditAccDepPPI",
        "DebitAccImpPPI", "CreditAccImpPPI", "DebitRevalPPI", "CreditRevalPPI",
        "Reason"
    };

    public AssetSplitCombineController(DbConnectionFactory db, TransactionService txnService)
    {
        _db = db;
        _txnService = txnService;
    }

    // ── Templates ──────────────────────────────────────────────────────────────

    [HttpGet("template/split")]
    public IActionResult GetSplitTemplate()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("AssetSplit");
        for (int c = 0; c < SplitHeaders.Length; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = SplitHeaders[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e3a5f");
            cell.Style.Font.FontColor = XLColor.White;
        }
        var instrWs = wb.AddWorksheet("Instructions");
        instrWs.Cell(1, 1).Value = "Asset Split Template — Instructions";
        instrWs.Cell(1, 1).Style.Font.Bold = true;
        string[] notes = {
            "ParentAssetNumber: Municipal Asset ID (public asset number) of the asset being split — will be made inactive after approval",
            "  Alternatively supply ParentAssetId (internal database ID) instead of ParentAssetNumber",
            "EffectiveDate: Date of split (yyyy-MM-dd)",
            "FinYear: Financial year (e.g. 2025/2026)",
            "NewAssetDescription: Description for the new child asset (also accepted as NewDescription)",
            "ComponentIndicator: Y if this child is a component of the parent; N or blank otherwise",
            "AssetClassId/CategoryId/SubCategoryId/TypeId/MeasurementTypeId: Classification for the new child (leave blank to copy from parent)",
            "CostAllocation: Cost portion allocated to this child (all children must sum to parent PurchaseAmount)",
            "AccDepAllocation: Accumulated depreciation allocated to this child (all must sum to parent AccumulatedDepreciation)",
            "AccImpAllocation: Accumulated impairment allocated (0 if none)",
            "RevalAllocation: Revaluation reserve allocated (0 if none)",
            "ResidualValue: Residual value for the new child asset",
            "UsefulLifeMonths: Remaining useful life in months for the new child",
            "DebitCostPPI / CreditCostPPI: Active Plan Project Item IDs (IsActiveForSCM=1) for cost GL reclassification",
            "DebitAccDepPPI / CreditAccDepPPI: Active Plan Project Item IDs for acc. depreciation GL reclassification",
            "DebitAccImpPPI / CreditAccImpPPI: Active Plan Project Item IDs for acc. impairment (leave blank if AccImpAllocation is 0)",
            "DebitRevalPPI / CreditRevalPPI: Active Plan Project Item IDs for revaluation reserve (leave blank if RevalAllocation is 0)",
            "Reason: Description/justification for the split",
            "",
            "Each row represents one NEW child asset. All rows for the same ParentAssetNumber form one split.",
            "PPI IDs must be active (IsActiveForSCM = 1).",
            "Document Type 420 (Asset Transfer) is used for GL postings."
        };
        for (int i = 0; i < notes.Length; i++) instrWs.Cell(i + 2, 1).Value = notes[i];
        instrWs.Column(1).AdjustToContents();
        ws.Cell(2, 1).Value = "Split"; // TransactionType — always "Split"; copy this value down for each data row
        ws.Cell(2, 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#d0e8ff");
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "AssetSplit_Template.xlsx");
    }

    [HttpGet("template/combine")]
    public IActionResult GetCombineTemplate()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("AssetCombine");
        for (int c = 0; c < CombineHeaders.Length; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = CombineHeaders[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e3a5f");
            cell.Style.Font.FontColor = XLColor.White;
        }
        var instrWs = wb.AddWorksheet("Instructions");
        instrWs.Cell(1, 1).Value = "Asset Combine Template — Instructions";
        instrWs.Cell(1, 1).Style.Font.Bold = true;
        string[] notes = {
            "SurvivingAssetNumber: Municipal Asset ID of the asset that will survive the combine (remains active)",
            "  Alternatively supply SurvivingAssetId (internal database ID) instead of SurvivingAssetNumber",
            "CombinedAssetNumber: Municipal Asset ID of the asset being absorbed/combined away (will be made inactive after approval)",
            "  Alternatively supply CombinedAssetId (internal database ID) instead of CombinedAssetNumber",
            "EffectiveDate: Date of combine (yyyy-MM-dd)",
            "FinYear: Financial year (e.g. 2025/2026)",
            "CostAmount: Cost of the combined-away asset being transferred to the survivor",
            "AccDepAmount: Accumulated depreciation being transferred",
            "AccImpAmount: Accumulated impairment being transferred (0 if none)",
            "RevalAmount: Revaluation reserve being transferred (0 if none)",
            "AssetClassId/CategoryId/SubCategoryId/TypeId/MeasurementTypeId: Override classification on surviving asset (leave blank to keep existing)",
            "DebitCostPPI / CreditCostPPI: Active Plan Project Item IDs — Debit = survivor account, Credit = combined-away account",
            "DebitAccDepPPI / CreditAccDepPPI: Active Plan Project Item IDs for acc. depreciation",
            "DebitAccImpPPI / CreditAccImpPPI: Active Plan Project Item IDs for acc. impairment (leave blank if AccImpAmount is 0)",
            "DebitRevalPPI / CreditRevalPPI: Active Plan Project Item IDs for revaluation reserve (leave blank if RevalAmount is 0)",
            "Reason: Description/justification for the combine",
            "",
            "Each row represents one asset being combined INTO the SurvivingAsset.",
            "Multiple rows can share the same SurvivingAssetNumber (many-to-one combine).",
            "PPI IDs must be active (IsActiveForSCM = 1).",
            "Document Type 420 (Asset Transfer) is used for GL postings."
        };
        for (int i = 0; i < notes.Length; i++) instrWs.Cell(i + 2, 1).Value = notes[i];
        instrWs.Column(1).AdjustToContents();
        ws.Cell(2, 1).Value = "Combine"; // TransactionType — always "Combine"; copy this value down for each data row
        ws.Cell(2, 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#d0e8ff");
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "AssetCombine_Template.xlsx");
    }

    // ── Upload ─────────────────────────────────────────────────────────────────

    [HttpPost("upload")]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<IActionResult> Upload([FromForm] IFormFile file, [FromForm] string transactionType, [FromForm] string? finYear, [FromForm] string? reference, [FromForm] string? notes,
        [FromServices] Assets.Authorization.PermissionAuthorizationService authorization)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "No file uploaded" });
        if (transactionType != "Split" && transactionType != "Combine")
            return BadRequest(new { error = "transactionType must be 'Split' or 'Combine'" });
        if (!await HasSplitCombinePermissionAsync(transactionType, "CREATE", authorization))
            return SplitCombineActionForbidden();
        var actorId = GetTrustedActorId();
        if (!actorId.HasValue) return Unauthorized(new { error = "Authenticated actor identity is unavailable." });

        XLWorkbook wb;
        try
        {
            using var stream = file.OpenReadStream();
            wb = new XLWorkbook(stream);
        }
        catch (Exception ex) { return BadRequest(new { error = $"Could not read Excel file: {ex.Message}" }); }

        var ws = wb.Worksheets.FirstOrDefault();
        if (ws is null) return BadRequest(new { error = "Excel file has no worksheets" });

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        if (lastRow < 2) return BadRequest(new { error = "No data rows found (expected header + data)" });

        var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int c = 1; c <= (ws.LastColumnUsed()?.ColumnNumber() ?? 0); c++)
        {
            var h = ws.Cell(1, c).GetString().Trim();
            if (!string.IsNullOrEmpty(h)) headers[h] = c;
        }

        // Flexible required-column check — accept business-facing names OR legacy internal-ID names
        var missingCols = new List<string>();
        if (transactionType == "Split")
        {
            if (!headers.ContainsKey("ParentAssetId") && !headers.ContainsKey("ParentAssetNumber"))
                missingCols.Add("ParentAssetNumber (or ParentAssetId)");
            if (!headers.ContainsKey("NewDescription") && !headers.ContainsKey("NewAssetDescription"))
                missingCols.Add("NewAssetDescription (or NewDescription)");
            foreach (var h in new[] { "EffectiveDate", "FinYear", "CostAllocation", "DebitCostPPI", "CreditCostPPI" })
                if (!headers.ContainsKey(h)) missingCols.Add(h);
        }
        else
        {
            if (!headers.ContainsKey("SurvivingAssetId") && !headers.ContainsKey("SurvivingAssetNumber"))
                missingCols.Add("SurvivingAssetNumber (or SurvivingAssetId)");
            if (!headers.ContainsKey("CombinedAssetId") && !headers.ContainsKey("CombinedAssetNumber"))
                missingCols.Add("CombinedAssetNumber (or CombinedAssetId)");
            foreach (var h in new[] { "EffectiveDate", "FinYear", "CostAmount", "DebitCostPPI", "CreditCostPPI" })
                if (!headers.ContainsKey(h)) missingCols.Add(h);
        }
        if (missingCols.Count > 0)
            return BadRequest(new { error = $"Missing required columns: {string.Join(", ", missingCols)}" });

        string GetStr(IXLRow r, string col)
        {
            if (!headers.TryGetValue(col, out int idx)) return "";
            return r.Cell(idx).GetString().Trim();
        }
        int? GetInt(IXLRow r, string col)
        {
            var v = GetStr(r, col);
            return int.TryParse(v, out int x) ? x : null;
        }
        decimal? GetDec(IXLRow r, string col)
        {
            var v = GetStr(r, col);
            return decimal.TryParse(v, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out decimal x) ? x : null;
        }
        DateTime? GetDate(IXLRow r, string col)
        {
            var v = GetStr(r, col);
            return DateTime.TryParse(v, out DateTime d) ? d : null;
        }

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        string jobFY = !string.IsNullOrWhiteSpace(finYear) ? finYear : "2025/2026";
        int jobId = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Asset_SplitCombine_Job""
                (""TransactionType"",""Status"",""Reference"",""Notes"",""FinancialYear"",""TotalRows"",""PostedRows"",""ErrorRows"",""UploadedDate"",""Filename"",""DateCaptured"",""UploadedBy"")
            VALUES (@txType,'Pending',@reference,@notes,@finYear,0,0,0,NOW(),@filename,NOW(),@actorId)
            RETURNING ""Job_ID""",
            new { txType = transactionType, reference, notes, finYear = jobFY, filename = file.FileName, actorId = actorId.Value });

        var validationErrors = new List<object>();
        var rows = new List<object>();
        int rowNum = 0;

        for (int r = 2; r <= lastRow; r++)
        {
            var row = ws.Row(r);
            if (row.IsEmpty()) continue;
            rowNum++;

            if (transactionType == "Split")
            {
                // Resolve parent asset — accept MunicipalAssetID (ParentAssetNumber) or internal ID (ParentAssetId)
                int? parentId = GetInt(row, "ParentAssetId");
                if (!parentId.HasValue || parentId.Value <= 0)
                {
                    var assetNum = GetStr(row, "ParentAssetNumber");
                    if (!string.IsNullOrEmpty(assetNum))
                        parentId = await conn.QueryFirstOrDefaultAsync<int?>(
                            @"SELECT ""AssetRegisterItem_ID"" FROM ""Asset_Register_Items"" WHERE ""MunicipalAssetID""=@assetNum",
                            new { assetNum });
                }
                DateTime? effectiveDate = GetDate(row, "EffectiveDate");
                string fy = GetStr(row, "FinYear");
                // Accept NewAssetDescription (business-facing) or legacy NewDescription
                string desc = GetStr(row, "NewAssetDescription");
                if (string.IsNullOrWhiteSpace(desc)) desc = GetStr(row, "NewDescription");
                string newAssetNumber = GetStr(row, "NewAssetNumber");
                decimal? costAlloc = GetDec(row, "CostAllocation");

                if (!parentId.HasValue || parentId.Value <= 0)
                    validationErrors.Add(new { row = r, error = $"Row {r}: ParentAssetNumber (or ParentAssetId) is required — asset not found" });
                if (!effectiveDate.HasValue)
                    validationErrors.Add(new { row = r, error = $"Row {r}: EffectiveDate is required and must be a valid date" });
                if (string.IsNullOrWhiteSpace(desc))
                    validationErrors.Add(new { row = r, error = $"Row {r}: NewAssetDescription is required" });
                if (!costAlloc.HasValue || costAlloc.Value <= 0)
                    validationErrors.Add(new { row = r, error = $"Row {r}: CostAllocation must be a positive number" });

                rows.Add(new {
                    jobId, rowNumber = r,
                    parentAssetId = parentId,
                    effectiveDate,
                    financialYear = !string.IsNullOrWhiteSpace(fy) ? fy : jobFY,
                    newDescription = desc,
                    newAssetNumber = newAssetNumber,
                    assetClassId = GetInt(row, "AssetClassId"),
                    assetCategoryId = GetInt(row, "AssetCategoryId"),
                    assetSubCategoryId = GetInt(row, "AssetSubCategoryId"),
                    assetTypeId = GetInt(row, "AssetTypeId"),
                    measurementTypeId = GetInt(row, "MeasurementTypeId"),
                    costAllocation = costAlloc,
                    accDepAllocation = GetDec(row, "AccDepAllocation"),
                    accImpAllocation = GetDec(row, "AccImpAllocation"),
                    revalAllocation = GetDec(row, "RevalAllocation"),
                    residualValue = GetDec(row, "ResidualValue"),
                    usefulLifeMonths = GetDec(row, "UsefulLifeMonths"),
                    debitCostPPI = GetInt(row, "DebitCostPPI"),
                    creditCostPPI = GetInt(row, "CreditCostPPI"),
                    debitAccDepPPI = GetInt(row, "DebitAccDepPPI"),
                    creditAccDepPPI = GetInt(row, "CreditAccDepPPI"),
                    debitAccImpPPI = GetInt(row, "DebitAccImpPPI"),
                    creditAccImpPPI = GetInt(row, "CreditAccImpPPI"),
                    debitRevalPPI = GetInt(row, "DebitRevalPPI"),
                    creditRevalPPI = GetInt(row, "CreditRevalPPI"),
                    reason = GetStr(row, "Reason")
                });
            }
            else // Combine
            {
                // Resolve surviving asset — accept MunicipalAssetID (SurvivingAssetNumber) or internal ID (SurvivingAssetId)
                int? survivingId = GetInt(row, "SurvivingAssetId");
                if (!survivingId.HasValue || survivingId.Value <= 0)
                {
                    var survNum = GetStr(row, "SurvivingAssetNumber");
                    if (!string.IsNullOrEmpty(survNum))
                        survivingId = await conn.QueryFirstOrDefaultAsync<int?>(
                            @"SELECT ""AssetRegisterItem_ID"" FROM ""Asset_Register_Items"" WHERE ""MunicipalAssetID""=@survNum",
                            new { survNum });
                }
                // Resolve combined asset — accept MunicipalAssetID (CombinedAssetNumber) or internal ID (CombinedAssetId)
                int? combinedId = GetInt(row, "CombinedAssetId");
                if (!combinedId.HasValue || combinedId.Value <= 0)
                {
                    var combNum = GetStr(row, "CombinedAssetNumber");
                    if (!string.IsNullOrEmpty(combNum))
                        combinedId = await conn.QueryFirstOrDefaultAsync<int?>(
                            @"SELECT ""AssetRegisterItem_ID"" FROM ""Asset_Register_Items"" WHERE ""MunicipalAssetID""=@combNum",
                            new { combNum });
                }
                DateTime? effectiveDate = GetDate(row, "EffectiveDate");
                string fy = GetStr(row, "FinYear");
                decimal? costAmt = GetDec(row, "CostAmount");

                if (!survivingId.HasValue || survivingId.Value <= 0)
                    validationErrors.Add(new { row = r, error = $"Row {r}: SurvivingAssetNumber (or SurvivingAssetId) is required — asset not found" });
                if (!combinedId.HasValue || combinedId.Value <= 0)
                    validationErrors.Add(new { row = r, error = $"Row {r}: CombinedAssetNumber (or CombinedAssetId) is required — asset not found" });
                if (survivingId.HasValue && combinedId.HasValue && survivingId.Value == combinedId.Value)
                    validationErrors.Add(new { row = r, error = $"Row {r}: SurvivingAsset and CombinedAsset cannot be the same asset" });
                if (!effectiveDate.HasValue)
                    validationErrors.Add(new { row = r, error = $"Row {r}: EffectiveDate is required and must be a valid date" });
                if (!costAmt.HasValue || costAmt.Value <= 0)
                    validationErrors.Add(new { row = r, error = $"Row {r}: CostAmount must be a positive number" });

                rows.Add(new {
                    jobId, rowNumber = r,
                    parentAssetId = combinedId,     // combined-away = parent (will be made inactive)
                    survivingAssetId = survivingId,
                    effectiveDate,
                    financialYear = !string.IsNullOrWhiteSpace(fy) ? fy : jobFY,
                    newDescription = (string?)null,
                    assetClassId = GetInt(row, "AssetClassId"),
                    assetCategoryId = GetInt(row, "AssetCategoryId"),
                    assetSubCategoryId = GetInt(row, "AssetSubCategoryId"),
                    assetTypeId = GetInt(row, "AssetTypeId"),
                    measurementTypeId = GetInt(row, "MeasurementTypeId"),
                    costAllocation = costAmt,
                    accDepAllocation = GetDec(row, "AccDepAmount"),
                    accImpAllocation = GetDec(row, "AccImpAmount"),
                    revalAllocation = GetDec(row, "RevalAmount"),
                    residualValue = (decimal?)null,
                    usefulLifeMonths = (decimal?)null,
                    debitCostPPI = GetInt(row, "DebitCostPPI"),
                    creditCostPPI = GetInt(row, "CreditCostPPI"),
                    debitAccDepPPI = GetInt(row, "DebitAccDepPPI"),
                    creditAccDepPPI = GetInt(row, "CreditAccDepPPI"),
                    debitAccImpPPI = GetInt(row, "DebitAccImpPPI"),
                    creditAccImpPPI = GetInt(row, "CreditAccImpPPI"),
                    debitRevalPPI = GetInt(row, "DebitRevalPPI"),
                    creditRevalPPI = GetInt(row, "CreditRevalPPI"),
                    reason = GetStr(row, "Reason")
                });
            }
        }

        if (validationErrors.Count > 0)
        {
            await conn.ExecuteAsync(@"DELETE FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@jobId", new { jobId });
            return BadRequest(new { errors = validationErrors });
        }

        // Validate that parent/combined/surviving asset IDs exist AND are active
        var allAssetIds = rows
            .SelectMany(rr =>
            {
                dynamic d = rr;
                var ids = new List<int>();
                if (d.parentAssetId is int pid && pid > 0) ids.Add(pid);
                if (d.survivingAssetId is int sid && sid > 0) ids.Add(sid);
                return ids;
            })
            .Distinct().ToList();

        if (allAssetIds.Count > 0)
        {
            var assetInfo = (await conn.QueryAsync<dynamic>(
                @"SELECT ""AssetRegisterItem_ID"", COALESCE(""Decommissioning"",0) AS ""Decommissioning""
                  FROM ""Asset_Register_Items"" WHERE ""AssetRegisterItem_ID"" = ANY(@ids)",
                new { ids = allAssetIds.ToArray() })).ToList();
            var existingIds = assetInfo.Select(a => (int)a.AssetRegisterItem_ID).ToHashSet();
            var notFound = allAssetIds.Where(id => !existingIds.Contains(id)).ToList();
            if (notFound.Count > 0)
            {
                await conn.ExecuteAsync(@"DELETE FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@jobId", new { jobId });
                return BadRequest(new { errors = notFound.Select(id => new { row = 0, error = $"Asset ID {id} does not exist" }).ToList() });
            }
            var inactiveIds = assetInfo.Where(a => (int)a.Decommissioning == 1).Select(a => (int)a.AssetRegisterItem_ID).ToList();
            if (inactiveIds.Count > 0)
            {
                await conn.ExecuteAsync(@"DELETE FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@jobId", new { jobId });
                return BadRequest(new { errors = inactiveIds.Select(id => new { row = 0, error = $"Asset ID {id} is inactive (Decommissioning=1) and cannot be split or combined" }).ToList() });
            }
        }

        // Validate Plan Project Item IDs exist
        var allPpiIds = rows.SelectMany(rr =>
        {
            dynamic d = rr;
            var ids = new List<int>();
            if (d.debitCostPPI is int dcp && dcp > 0)   ids.Add(dcp);
            if (d.creditCostPPI is int ccp && ccp > 0)  ids.Add(ccp);
            if (d.debitAccDepPPI is int dad && dad > 0)  ids.Add(dad);
            if (d.creditAccDepPPI is int cad && cad > 0) ids.Add(cad);
            if (d.debitAccImpPPI is int dai && dai > 0)  ids.Add(dai);
            if (d.creditAccImpPPI is int cai && cai > 0) ids.Add(cai);
            if (d.debitRevalPPI is int drv && drv > 0)   ids.Add(drv);
            if (d.creditRevalPPI is int crv && crv > 0)  ids.Add(crv);
            return ids;
        }).Distinct().ToList();
        if (allPpiIds.Count > 0)
        {
            var existingPpis = (await conn.QueryAsync<int>(
                @"SELECT ""PlanProjectItem_ID"" FROM ""Plan_ProjectItem"" WHERE ""PlanProjectItem_ID"" = ANY(@ids) AND ""IsActiveForSCM"" = 1",
                new { ids = allPpiIds.ToArray() })).ToHashSet();
            var missingPpis = allPpiIds.Where(id => !existingPpis.Contains(id)).ToList();
            if (missingPpis.Count > 0)
            {
                await conn.ExecuteAsync(@"DELETE FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@jobId", new { jobId });
                return BadRequest(new { errors = missingPpis.Select(id => new { row = 0, error = $"Plan Project Item ID {id} does not exist or is not active for SCM (IsActiveForSCM must be 1)" }).ToList() });
            }
        }

        // Validate: non-zero allocations require both corresponding GL account PPIs (prevents silent GL omissions at approval)
        {
            var ppiReqdErr = new List<object>();
            foreach (var rr in rows)
            {
                dynamic dv = rr;
                int rn = (int)(dv.rowNumber ?? 0);
                decimal rCost   = (decimal)(dv.costAllocation   ?? 0m);
                decimal rAccDep = (decimal)(dv.accDepAllocation ?? 0m);
                decimal rAccImp = (decimal)(dv.accImpAllocation ?? 0m);
                decimal rReval  = (decimal)(dv.revalAllocation  ?? 0m);
                if (rCost   != 0 && (!(dv.debitCostPPI   is int dc2 && dc2 > 0) || !(dv.creditCostPPI   is int cc2 && cc2 > 0)))
                    ppiReqdErr.Add(new { row = rn, error = "CostAllocation is non-zero — DebitCostPPI and CreditCostPPI are both required" });
                if (rAccDep != 0 && (!(dv.debitAccDepPPI is int da2 && da2 > 0) || !(dv.creditAccDepPPI is int ca2 && ca2 > 0)))
                    ppiReqdErr.Add(new { row = rn, error = "AccDepAllocation is non-zero — DebitAccDepPPI and CreditAccDepPPI are both required" });
                if (rAccImp != 0 && (!(dv.debitAccImpPPI is int di2 && di2 > 0) || !(dv.creditAccImpPPI is int ci2 && ci2 > 0)))
                    ppiReqdErr.Add(new { row = rn, error = "AccImpAllocation is non-zero — DebitAccImpPPI and CreditAccImpPPI are both required" });
                if (rReval  != 0 && (!(dv.debitRevalPPI  is int dr2 && dr2 > 0) || !(dv.creditRevalPPI  is int cr2 && cr2 > 0)))
                    ppiReqdErr.Add(new { row = rn, error = "RevalAllocation is non-zero — DebitRevalPPI and CreditRevalPPI are both required" });
            }
            if (ppiReqdErr.Count > 0)
            {
                await conn.ExecuteAsync(@"DELETE FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@jobId", new { jobId });
                return BadRequest(new { errors = ppiReqdErr });
            }
        }

        // For splits: validate that cost allocations balance to parent PurchaseAmount
        if (transactionType == "Split")
        {
            var splitGroups = rows
                .GroupBy(rr => { dynamic d = rr; return (int)(d.parentAssetId ?? 0); })
                .Where(g => g.Key > 0).ToList();
            var balanceErrors = new List<object>();
            foreach (var grp in splitGroups)
            {
                int parentId = grp.Key;
                decimal totalAlloc = grp.Sum(rr => { dynamic d = rr; return (decimal)(d.costAllocation ?? 0m); });
                decimal totalAccDepAlloc = grp.Sum(rr => { dynamic d = rr; return (decimal)(d.accDepAllocation ?? 0m); });
                var parentBal = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    @"SELECT ""PurchaseAmount"", ""AccumulatedDepreciationClosingBalance""
                      FROM ""Asset_Register_Items"" WHERE ""AssetRegisterItem_ID""=@parentId",
                    new { parentId });
                if (parentBal != null)
                {
                    decimal parentCost = (decimal)(parentBal.PurchaseAmount ?? 0m);
                    decimal parentAccDep = (decimal)(parentBal.AccumulatedDepreciationClosingBalance ?? 0m);
                    if (Math.Abs(totalAlloc - parentCost) > 0.01m)
                        balanceErrors.Add(new { row = 0, error = $"Asset {parentId}: split CostAllocation totals {totalAlloc:F2} but parent PurchaseAmount is {parentCost:F2} — they must balance" });
                    if (Math.Abs(totalAccDepAlloc - parentAccDep) > 0.01m)
                        balanceErrors.Add(new { row = 0, error = $"Asset {parentId}: split AccDepAllocation totals {totalAccDepAlloc:F2} but parent AccumulatedDepreciationClosingBalance is {parentAccDep:F2} — they must balance" });
                }
            }
            if (balanceErrors.Count > 0)
            {
                await conn.ExecuteAsync(@"DELETE FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@jobId", new { jobId });
                return BadRequest(new { errors = balanceErrors });
            }
        }

        // Insert all items
        foreach (dynamic item in rows)
        {
            await conn.ExecuteAsync(@"
                INSERT INTO ""Asset_SplitCombine_JobItem""
                    (""Job_ID"",""RowNumber"",""ParentAssetId"",""SurvivingAssetId"",""NewDescription"",""NewAssetNumber"",
                     ""AssetClassId"",""AssetCategoryId"",""AssetSubCategoryId"",""AssetTypeId"",""MeasurementTypeId"",
                     ""DebitCostPPI"",""CreditCostPPI"",""DebitAccDepPPI"",""CreditAccDepPPI"",
                     ""DebitAccImpPPI"",""CreditAccImpPPI"",""DebitRevalPPI"",""CreditRevalPPI"",
                     ""CostAllocation"",""AccDepAllocation"",""AccImpAllocation"",""RevalAllocation"",
                     ""ResidualValue"",""UsefulLifeMonths"",""EffectiveDate"",""FinancialYear"",""Reason"",""Status"",""DateCaptured"")
                VALUES
                    (@jobId,@rowNumber,@parentAssetId,@survivingAssetId,@newDescription,@newAssetNumber,
                     @assetClassId,@assetCategoryId,@assetSubCategoryId,@assetTypeId,@measurementTypeId,
                     @debitCostPPI,@creditCostPPI,@debitAccDepPPI,@creditAccDepPPI,
                     @debitAccImpPPI,@creditAccImpPPI,@debitRevalPPI,@creditRevalPPI,
                     @costAllocation,@accDepAllocation,@accImpAllocation,@revalAllocation,
                     @residualValue,@usefulLifeMonths,@effectiveDate,@financialYear,@reason,'Pending',NOW())",
                new {
                    jobId = (int)item.jobId, rowNumber = (int)item.rowNumber,
                    parentAssetId = (int?)item.parentAssetId, survivingAssetId = (int?)item.survivingAssetId,
                    newDescription = (string?)item.newDescription,
                    newAssetNumber = (string?)item.newAssetNumber,
                    assetClassId = (int?)item.assetClassId, assetCategoryId = (int?)item.assetCategoryId,
                    assetSubCategoryId = (int?)item.assetSubCategoryId, assetTypeId = (int?)item.assetTypeId,
                    measurementTypeId = (int?)item.measurementTypeId,
                    debitCostPPI = (int?)item.debitCostPPI, creditCostPPI = (int?)item.creditCostPPI,
                    debitAccDepPPI = (int?)item.debitAccDepPPI, creditAccDepPPI = (int?)item.creditAccDepPPI,
                    debitAccImpPPI = (int?)item.debitAccImpPPI, creditAccImpPPI = (int?)item.creditAccImpPPI,
                    debitRevalPPI = (int?)item.debitRevalPPI, creditRevalPPI = (int?)item.creditRevalPPI,
                    costAllocation = (decimal?)item.costAllocation, accDepAllocation = (decimal?)item.accDepAllocation,
                    accImpAllocation = (decimal?)item.accImpAllocation, revalAllocation = (decimal?)item.revalAllocation,
                    residualValue = (decimal?)item.residualValue, usefulLifeMonths = (decimal?)item.usefulLifeMonths,
                    effectiveDate = (DateTime?)item.effectiveDate,
                    financialYear = (string?)item.financialYear, reason = (string?)item.reason
                });
        }

        await conn.ExecuteAsync(@"UPDATE ""Asset_SplitCombine_Job"" SET ""TotalRows""=@cnt WHERE ""Job_ID""=@jobId",
            new { cnt = rowNum, jobId });

        return Ok(new { jobId, totalRows = rowNum, message = $"Uploaded {rowNum} rows. Job #{jobId} is Pending approval." });
    }

    // ── List Jobs ──────────────────────────────────────────────────────────────

    [HttpGet("jobs")]
    public async Task<IActionResult> GetJobs([FromQuery] string? type, [FromQuery] string? status)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var data = await conn.QueryAsync<dynamic>(@"
            SELECT j.""Job_ID"" AS ""id"", j.""TransactionType"" AS ""transactionType"",
                   j.""Status"" AS ""status"", j.""Reference"" AS ""reference"",
                   j.""FinancialYear"" AS ""financialYear"", j.""TotalRows"" AS ""totalRows"",
                   j.""PostedRows"" AS ""postedRows"", j.""ErrorRows"" AS ""errorRows"",
                   j.""UploadedBy"" AS ""uploadedBy"",
                   j.""Filename"" AS ""filename"", j.""UploadedDate"" AS ""uploadedDate"",
                   j.""ApprovedBy"" AS ""approvedBy"", j.""ApprovedDate"" AS ""approvedDate"",
                   j.""RejectedBy"" AS ""rejectedBy"", j.""RejectedDate"" AS ""rejectedDate"",
                   j.""RejectionReason"" AS ""rejectionReason""
            FROM ""Asset_SplitCombine_Job"" j
            WHERE (@type IS NULL OR j.""TransactionType"" = @type)
              AND (@status IS NULL OR j.""Status"" = @status)
            ORDER BY j.""Job_ID"" DESC",
            new { type = (string?)type, status = (string?)status });
        return Ok(data);
    }

    [HttpGet("jobs/{id:int}")]
    public async Task<IActionResult> GetJob(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var job = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""Job_ID"" AS ""id"", ""TransactionType"" AS ""transactionType"",
                   ""Status"" AS ""status"", ""Reference"" AS ""reference"", ""Notes"" AS ""notes"",
                   ""FinancialYear"" AS ""financialYear"", ""TotalRows"" AS ""totalRows"",
                   ""PostedRows"" AS ""postedRows"", ""ErrorRows"" AS ""errorRows"",
                   ""Filename"" AS ""filename"", ""UploadedDate"" AS ""uploadedDate"",
                   ""ApprovedDate"" AS ""approvedDate"", ""RejectedDate"" AS ""rejectedDate"",
                   ""RejectionReason"" AS ""rejectionReason""
            FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@id", new { id });
        if (job is null) return NotFound(new { error = "Job not found" });
        return Ok(job);
    }

    [HttpGet("jobs/{id:int}/items")]
    public async Task<IActionResult> GetJobItems(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var items = await conn.QueryAsync<dynamic>(@"
            SELECT i.""Item_ID"" AS ""itemId"", i.""Job_ID"" AS ""jobId"",
                   i.""RowNumber"" AS ""rowNumber"",
                   i.""ParentAssetId"" AS ""parentAssetId"",
                   COALESCE(par.""MunicipalAssetID"", par.""AssetRegisterItem_ID""::TEXT) AS ""parentAssetNo"",
                   COALESCE(par.""MainAssetDescription"", '') AS ""parentDescription"",
                   i.""SurvivingAssetId"" AS ""survivingAssetId"",
                   COALESCE(sur.""MunicipalAssetID"", sur.""AssetRegisterItem_ID""::TEXT) AS ""survivingAssetNo"",
                   COALESCE(sur.""MainAssetDescription"", '') AS ""survivingDescription"",
                   i.""NewDescription"" AS ""newDescription"",
                   i.""CostAllocation"" AS ""costAllocation"",
                   i.""AccDepAllocation"" AS ""accDepAllocation"",
                   i.""AccImpAllocation"" AS ""accImpAllocation"",
                   i.""RevalAllocation"" AS ""revalAllocation"",
                   i.""ResidualValue"" AS ""residualValue"",
                   i.""UsefulLifeMonths"" AS ""usefulLifeMonths"",
                   i.""DebitCostPPI"" AS ""debitCostPPI"", i.""CreditCostPPI"" AS ""creditCostPPI"",
                   i.""DebitAccDepPPI"" AS ""debitAccDepPPI"", i.""CreditAccDepPPI"" AS ""creditAccDepPPI"",
                   i.""DebitAccImpPPI"" AS ""debitAccImpPPI"", i.""CreditAccImpPPI"" AS ""creditAccImpPPI"",
                   i.""DebitRevalPPI"" AS ""debitRevalPPI"", i.""CreditRevalPPI"" AS ""creditRevalPPI"",
                   i.""EffectiveDate"" AS ""effectiveDate"", i.""FinancialYear"" AS ""financialYear"",
                   i.""Reason"" AS ""reason"", i.""Status"" AS ""status"",
                   i.""ErrorMessage"" AS ""errorMessage"",
                   i.""NewAssetRegisterItemId"" AS ""newAssetRegisterItemId""
            FROM ""Asset_SplitCombine_JobItem"" i
            LEFT JOIN ""Asset_Register_Items"" par ON par.""AssetRegisterItem_ID"" = i.""ParentAssetId""
            LEFT JOIN ""Asset_Register_Items"" sur ON sur.""AssetRegisterItem_ID"" = i.""SurvivingAssetId""
            WHERE i.""Job_ID""=@id
            ORDER BY i.""RowNumber""", new { id });
        return Ok(items);
    }

    [HttpGet("jobs/{id:int}/progress")]
    public async Task<IActionResult> GetProgress(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var job = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""Status"" AS ""status"", ""TotalRows"" AS ""totalRows"",
                   ""PostedRows"" AS ""postedRows"", ""ErrorRows"" AS ""errorRows""
            FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@id", new { id });
        if (job is null) return NotFound(new { error = "Job not found" });

        var counts = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT COUNT(*) FILTER (WHERE ""Status""='Posted')     AS posted,
                   COUNT(*) FILTER (WHERE ""Status""='Error')      AS errored,
                   COUNT(*) FILTER (WHERE ""Status""='Pending')    AS pending,
                   COUNT(*) FILTER (WHERE ""Status""='Processing') AS processing,
                   COUNT(*) AS total
            FROM ""Asset_SplitCombine_JobItem"" WHERE ""Job_ID""=@id", new { id });

        return Ok(new {
            status = (string?)job.status,
            totalRows = (int)(job.totalRows ?? 0),
            postedRows = (int)(counts?.posted ?? 0),
            errorRows = (int)(counts?.errored ?? 0),
            pendingRows = (int)(counts?.pending ?? 0),
            processingRows = (int)(counts?.processing ?? 0)
        });
    }

    // ── Approve ────────────────────────────────────────────────────────────────

    [HttpPost("jobs/{id:int}/approve")]
    public async Task<IActionResult> Approve(int id,
        [FromServices] Assets.Authorization.PermissionAuthorizationService authorization,
        [FromBody] Dictionary<string, object?>? body = null)
    {
        // System-wide pending block — uses canonical GetAllPendingTransactionCounts (includes WIP transfers + unbundlings)
        await using var chkConn = _db.CreateConnection();
        await chkConn.OpenAsync();
        var (pendingImp, pendingDisp, pendingReval, pendingRev, pendingWipT, pendingWipU, pendingBulk) =
            await _txnService.GetAllPendingTransactionCounts(chkConn);
        if (pendingImp > 0 || pendingDisp > 0 || pendingReval > 0 || pendingRev > 0 ||
            pendingWipT > 0 || pendingWipU > 0 || pendingBulk > 0)
        {
            var parts = new List<string>();
            if (pendingImp   > 0) parts.Add($"{pendingImp} unapproved impairment{(pendingImp==1?"":"s")}");
            if (pendingDisp  > 0) parts.Add($"{pendingDisp} pending disposal{(pendingDisp==1?"":"s")}");
            if (pendingReval > 0) parts.Add($"{pendingReval} unapproved revaluation{(pendingReval==1?"":"s")}");
            if (pendingRev   > 0) parts.Add($"{pendingRev} pending reversal{(pendingRev==1?"":"s")}");
            if (pendingWipT  > 0) parts.Add($"{pendingWipT} pending WIP transfer{(pendingWipT==1?"":"s")}");
            if (pendingWipU  > 0) parts.Add($"{pendingWipU} pending WIP unbundling{(pendingWipU==1?"":"s")}");
            if (pendingBulk  > 0) parts.Add($"{pendingBulk} pending bulk transaction job{(pendingBulk==1?"":"s")}");
            return Conflict(new { error = $"Cannot approve while there are pending transactions: {string.Join(", ", parts)}" });
        }

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var job = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT ""Job_ID"" AS id, ""Status"" AS status, ""TransactionType"" AS txType, ""FinancialYear"" AS finYear
              FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@id", new { id });
        if (job is null) return NotFound(new { error = "Job not found" });
        string? storedTransactionType = job.txType;
        if (!IsSupportedSplitCombineType(storedTransactionType))
            return BadRequest(new { error = "The stored transaction type is not supported for split/combine approval." });
        if (!await HasSplitCombinePermissionAsync(storedTransactionType, "APPROVE", authorization))
            return SplitCombineActionForbidden();
        var actorId = GetTrustedActorId();
        if (!actorId.HasValue) return Unauthorized(new { error = "Authenticated actor identity is unavailable." });
        if ((string)job.status != "Pending")
            return BadRequest(new { error = $"Job is not Pending (current: {job.status})" });

        var sem = _jobLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        if (!await sem.WaitAsync(TimeSpan.Zero))
            return StatusCode(409, new { error = "Approval already in progress for this job." });

        int capturedUserId = actorId.Value;
        _ = Task.Run(async () =>
        {
            try
            {
                await using var bgConn = _db.CreateConnection();
                await bgConn.OpenAsync();
                await RunApprovalAsync(bgConn, id, (string)job.txType, (string)(job.finYear ?? "2025/2026"), capturedUserId);
            }
            catch (Exception ex) { Console.Error.WriteLine($"[SplitCombine] Approval for job {id} crashed: {ex.Message}"); }
            finally { sem.Release(); }
        });

        return Accepted(new { jobId = id, status = "Approving", message = "Approval started. Poll /jobs/{id}/progress for status." });
    }

    private async Task RunApprovalAsync(System.Data.Common.DbConnection conn, int jobId, string txType, string finYear, int userId)
    {
        // Mark Approving and reset stuck items OUTSIDE the main transaction for progress visibility
        await conn.ExecuteAsync(
            @"UPDATE ""Asset_SplitCombine_Job"" SET ""Status""='Approving' WHERE ""Job_ID""=@jobId", new { jobId });
        await conn.ExecuteAsync(
            @"UPDATE ""Asset_SplitCombine_JobItem"" SET ""Status""='Pending' WHERE ""Job_ID""=@jobId AND ""Status""='Processing'",
            new { jobId });

        var items = (await conn.QueryAsync<dynamic>(
            @"SELECT * FROM ""Asset_SplitCombine_JobItem"" WHERE ""Job_ID""=@jobId AND ""Status""='Pending' ORDER BY ""RowNumber""",
            new { jobId })).ToList();

        if (items.Count == 0)
        {
            await conn.ExecuteAsync(@"
                UPDATE ""Asset_SplitCombine_Job""
                SET ""Status""='Approved',""PostedRows""=0,""ErrorRows""=0,""ApprovedDate""=NOW(),""ApprovedBy""=@userId
                WHERE ""Job_ID""=@jobId", new { jobId, userId });
            return;
        }

        int processingMonth = await _txnService.GetProcessingMonth(conn);
        int journalTransTypeId = await conn.ExecuteScalarAsync<int?>(@"
            SELECT COALESCE(""AssetJournalTransactionType_ID"", 0)
            FROM ""Const_AssetJournalTransactionType_Sys""
            WHERE ""AssetJournalTransactionDesc"" = 'Asset Transfer' LIMIT 1") ?? 25;

        // Collect errors in memory — all items run inside ONE atomic outer transaction
        var itemErrors = new List<(int itemId, string error)>();
        var splitNewAssets = new Dictionary<int, int>(); // itemId -> newAssetId
        var processedParents = new HashSet<int>();
        var processedSurvivors = new Dictionary<int, (decimal cost, decimal accDep, decimal accImp, decimal reval)>();
        var survivorClassOverrides = new Dictionary<int, (int? classId, int? catId, int? subCatId, int? typeId, int? measId)>();

        await using var txn = await conn.BeginTransactionAsync();
        try
        {
            foreach (var item in items)
            {
                int itemId = (int)item.Item_ID;
                if (txType == "Split")
                {
                    // Cast required: passing dynamic arg makes call dynamic; explicit cast restores strong typing
                    (string? err, int newId) = await ((Task<(string? error, int newAssetId)>)(object)ApproveSplitItem(conn, txn, item, finYear, processingMonth, journalTransTypeId));
                    if (err != null)
                        itemErrors.Add((itemId, err));
                    else
                    {
                        splitNewAssets[itemId] = newId;
                        if (item.ParentAssetId is int pid) processedParents.Add(pid);
                    }
                }
                else
                {
                    string? err = await ((Task<string?>)(object)ApproveCombineItem(conn, txn, item, finYear, processingMonth, journalTransTypeId));
                    if (err != null)
                        itemErrors.Add((itemId, err));
                    else if (item.SurvivingAssetId is int sid)
                    {
                        decimal c = (decimal)(item.CostAllocation ?? 0m);
                        decimal d2 = (decimal)(item.AccDepAllocation ?? 0m);
                        decimal i2 = (decimal)(item.AccImpAllocation ?? 0m);
                        decimal rv = (decimal)(item.RevalAllocation ?? 0m);
                        if (processedSurvivors.TryGetValue(sid, out var existing))
                            processedSurvivors[sid] = (existing.cost + c, existing.accDep + d2, existing.accImp + i2, existing.reval + rv);
                        else
                            processedSurvivors[sid] = (c, d2, i2, rv);

                        int? oc = item.AssetClassId == null ? (int?)null : (int)item.AssetClassId;
                        int? ocat = item.AssetCategoryId == null ? (int?)null : (int)item.AssetCategoryId;
                        int? osub = item.AssetSubCategoryId == null ? (int?)null : (int)item.AssetSubCategoryId;
                        int? ot = item.AssetTypeId == null ? (int?)null : (int)item.AssetTypeId;
                        int? om = item.MeasurementTypeId == null ? (int?)null : (int)item.MeasurementTypeId;
                        if (oc != null || ocat != null || osub != null || ot != null || om != null)
                        {
                            if (survivorClassOverrides.TryGetValue(sid, out var ex3))
                                survivorClassOverrides[sid] = (oc ?? ex3.classId, ocat ?? ex3.catId, osub ?? ex3.subCatId, ot ?? ex3.typeId, om ?? ex3.measId);
                            else
                                survivorClassOverrides[sid] = (oc, ocat, osub, ot, om);
                        }
                    }
                }
            }

            if (itemErrors.Count > 0)
            {
                await txn.RollbackAsync();
            }
            else
            {
                // Post-approval: decommission split parents (inside transaction)
                foreach (int pid in processedParents)
                    await conn.ExecuteAsync(
                        @"UPDATE ""Asset_Register_Items"" SET ""Decommissioning""=1 WHERE ""AssetRegisterItem_ID""=@pid",
                        new { pid }, txn);

                // Post-approval: batch survivor monetary + classification update (inside transaction)
                foreach (var kvp in processedSurvivors)
                {
                    int sid = kvp.Key;
                    var (totalCost, totalAccDep, totalAccImp, totalReval) = kvp.Value;
                    survivorClassOverrides.TryGetValue(sid, out var cls);
                    await conn.ExecuteAsync(@"
                        UPDATE ""Asset_Register_Items""
                        SET ""PurchaseAmount"" = COALESCE(""PurchaseAmount"", 0) + @totalCost,
                            ""AccumulatedDepreciationClosingBalance"" = COALESCE(""AccumulatedDepreciationClosingBalance"", 0) + @totalAccDep,
                            ""AccumulatedImpairmentClosingBalance""   = COALESCE(""AccumulatedImpairmentClosingBalance"", 0) + @totalAccImp,
                            ""RevaluationReserveClosingBalance""      = COALESCE(""RevaluationReserveClosingBalance"", 0) + @totalReval,
                            ""AssetClass_ID""         = COALESCE(@oc,  ""AssetClass_ID""),
                            ""AssetCategory_ID""      = COALESCE(@ocat, ""AssetCategory_ID""),
                            ""Asset_SubCategory_ID""  = COALESCE(@osub, ""Asset_SubCategory_ID""),
                            ""AssetType_ID""          = COALESCE(@ot,   ""AssetType_ID""),
                            ""MeasurementType_ID""    = COALESCE(@om,   ""MeasurementType_ID"")
                        WHERE ""AssetRegisterItem_ID""=@sid",
                        new { sid, totalCost, totalAccDep, totalAccImp, totalReval,
                              oc = cls.classId, ocat = cls.catId, osub = cls.subCatId, ot = cls.typeId, om = cls.measId }, txn);
                }

                // Mark all items Posted (with newAssetId for splits)
                foreach (var item in items)
                {
                    int itemId = (int)item.Item_ID;
                    if (txType == "Split" && splitNewAssets.TryGetValue(itemId, out int newId))
                        await conn.ExecuteAsync(
                            @"UPDATE ""Asset_SplitCombine_JobItem"" SET ""Status""='Posted',""NewAssetRegisterItemId""=@newId WHERE ""Item_ID""=@itemId",
                            new { newId, itemId }, txn);
                    else
                        await conn.ExecuteAsync(
                            @"UPDATE ""Asset_SplitCombine_JobItem"" SET ""Status""='Posted' WHERE ""Item_ID""=@itemId",
                            new { itemId }, txn);
                }

                // Mark job Approved and commit atomically
                await conn.ExecuteAsync(@"
                    UPDATE ""Asset_SplitCombine_Job""
                    SET ""Status""='Approved',""PostedRows""=@cnt,""ErrorRows""=0,""ApprovedDate""=NOW(),""ApprovedBy""=@userId
                    WHERE ""Job_ID""=@jobId",
                    new { jobId, cnt = items.Count, userId }, txn);
                await txn.CommitAsync();
                return;
            }
        }
        catch (Exception ex)
        {
            try { await txn.RollbackAsync(); } catch { }
            itemErrors.Add((-1, ex.Message.Length > 900 ? ex.Message.Substring(0, 900) : ex.Message));
        }

        // Rollback path: persist per-item errors and mark job Rejected (outside rolled-back transaction)
        foreach (var (itemId, err) in itemErrors.Where(e => e.itemId > 0))
            await conn.ExecuteAsync(
                @"UPDATE ""Asset_SplitCombine_JobItem"" SET ""Status""='Error',""ErrorMessage""=@err WHERE ""Item_ID""=@itemId",
                new { err, itemId });

        string rejReason = string.Join("; ", itemErrors.Select(e => e.error).Take(3));
        if (rejReason.Length > 490) rejReason = rejReason.Substring(0, 490);
        await conn.ExecuteAsync(@"
            UPDATE ""Asset_SplitCombine_Job""
            SET ""Status""='Rejected',""RejectionReason""=@reason,""PostedRows""=0,
                ""ErrorRows""=@cnt,""RejectedDate""=NOW()
            WHERE ""Job_ID""=@jobId",
            new { reason = rejReason, jobId, cnt = itemErrors.Count(e => e.itemId > 0) });
    }

    private async Task<(string? error, int newAssetId)> ApproveSplitItem(
        System.Data.Common.DbConnection conn, System.Data.Common.DbTransaction txn,
        dynamic item, string finYear, int processingMonth, int journalTransTypeId)
    {
        int parentId = (int)(item.ParentAssetId ?? 0);
        if (parentId <= 0) return ("ParentAssetId is missing", 0);

        var parent = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""AssetRegisterItem_ID"", ""AssetType_ID"", ""AssetCategory_ID"", ""Asset_SubCategory_ID"",
                   ""AssetClass_ID"", ""MeasurementType_ID"", ""AssetStatus_ID"",
                   ""MunicipalDepartment_ID"", ""DivisionID"",
                   ""Description"", ""UsefulLifeMonthComponent"", ""ResidualValue"",
                   COALESCE(""Decommissioning"", 0) AS ""Decommissioning""
            FROM ""Asset_Register_Items"" WHERE ""AssetRegisterItem_ID""=@parentId",
            new { parentId }, txn);
        if (parent is null) return ($"Parent asset {parentId} not found", 0);
        if ((int)(parent.Decommissioning ?? 0) == 1) return ($"Parent asset {parentId} is already decommissioned/inactive", 0);

        decimal costAlloc   = (decimal)(item.CostAllocation   ?? 0m);
        decimal accDepAlloc = (decimal)(item.AccDepAllocation  ?? 0m);
        decimal accImpAlloc = (decimal)(item.AccImpAllocation  ?? 0m);
        decimal revalAlloc  = (decimal)(item.RevalAllocation   ?? 0m);
        DateTime effectiveDate = item.EffectiveDate is DateTime d ? d : DateTime.Today;
        string fy = !string.IsNullOrWhiteSpace((string?)item.FinancialYear) ? (string)item.FinancialYear : finYear;

        int? debitCostPPI    = item.DebitCostPPI    == null ? (int?)null : (int)item.DebitCostPPI;
        int? creditCostPPI   = item.CreditCostPPI   == null ? (int?)null : (int)item.CreditCostPPI;
        int? debitAccDepPPI  = item.DebitAccDepPPI  == null ? (int?)null : (int)item.DebitAccDepPPI;
        int? creditAccDepPPI = item.CreditAccDepPPI == null ? (int?)null : (int)item.CreditAccDepPPI;
        int? debitAccImpPPI  = item.DebitAccImpPPI  == null ? (int?)null : (int)item.DebitAccImpPPI;
        int? creditAccImpPPI = item.CreditAccImpPPI == null ? (int?)null : (int)item.CreditAccImpPPI;
        int? debitRevalPPI   = item.DebitRevalPPI   == null ? (int?)null : (int)item.DebitRevalPPI;
        int? creditRevalPPI  = item.CreditRevalPPI  == null ? (int?)null : (int)item.CreditRevalPPI;

        var transactionId = Guid.NewGuid();
        string docNumber = await _txnService.GenerateDocumentNumber(conn, 420, txn);
        int intDocNum = int.TryParse(docNumber.Split('/').LastOrDefault(), out var dn) ? dn : 1;

        int journalId = await _txnService.InsertJournalAsset(conn, (System.Data.Common.DbTransaction)txn,
            fy, processingMonth, transactionId, journalTransTypeId,
            effectiveDate, null, null, costAlloc, docNumber, intDocNum, parentId,
            itemDescription: "Asset Split - Reclassification");

        var outboxId = await _txnService.CreateGlOutboxHeaderAsync(
            conn, (System.Data.Common.DbTransaction)txn, "ASSET_SPLIT", docNumber);

        async Task PostGlLeg(int? ppiId, decimal amount, bool isDebit, string narration)
        {
            if (!ppiId.HasValue || amount <= 0) return;
            await _txnService.InsertGeneralLedgerEntry(conn, (System.Data.Common.DbTransaction)txn,
                effectiveDate, processingMonth, null, fy,
                null, narration, docNumber,
                debit: isDebit ? amount : (decimal?)null,
                credit: isDebit ? (decimal?)null : amount,
                matchTranGuid: transactionId, journalTransactionTypeId: journalTransTypeId,
                assetLinkId: journalId,
                scoaFundsId: null, scoaRegionId: null, scoaCostingId: null,
                scoaProjectId: null, scoaFunctionId: null, scoaItemId: 0,
                divisionId: null, projectId: null, planProjectItemId: ppiId,
                outboxId: outboxId);
        }

        if (debitCostPPI != creditCostPPI)
        {
            await PostGlLeg(debitCostPPI,  costAlloc, true,  "Asset Split - Cost");
            await PostGlLeg(creditCostPPI, costAlloc, false, "Asset Split - Cost");
        }
        if (debitAccDepPPI != creditAccDepPPI)
        {
            await PostGlLeg(debitAccDepPPI,  accDepAlloc, true,  "Asset Split - AccumulatedDepreciation");
            await PostGlLeg(creditAccDepPPI, accDepAlloc, false, "Asset Split - AccumulatedDepreciation");
        }
        if (accImpAlloc > 0 && debitAccImpPPI != creditAccImpPPI)
        {
            await PostGlLeg(debitAccImpPPI,  accImpAlloc, true,  "Asset Split - AccumulatedImpairment");
            await PostGlLeg(creditAccImpPPI, accImpAlloc, false, "Asset Split - AccumulatedImpairment");
        }
        if (revalAlloc > 0 && debitRevalPPI != creditRevalPPI)
        {
            await PostGlLeg(debitRevalPPI,  revalAlloc, true,  "Asset Split - RevaluationReserve");
            await PostGlLeg(creditRevalPPI, revalAlloc, false, "Asset Split - RevaluationReserve");
        }

        int? newClassId  = item.AssetClassId       == null ? (int?)null : (int)item.AssetClassId;
        int? newCatId    = item.AssetCategoryId    == null ? (int?)null : (int)item.AssetCategoryId;
        int? newSubCatId = item.AssetSubCategoryId == null ? (int?)null : (int)item.AssetSubCategoryId;
        int? newTypeId   = item.AssetTypeId        == null ? (int?)null : (int)item.AssetTypeId;
        int? newMeasId   = item.MeasurementTypeId  == null ? (int?)null : (int)item.MeasurementTypeId;
        decimal? residual = item.ResidualValue   == null ? (decimal?)null : (decimal)item.ResidualValue;
        decimal? rul      = item.UsefulLifeMonths == null ? (decimal?)null : (decimal)item.UsefulLifeMonths;
        string newDesc    = !string.IsNullOrWhiteSpace((string?)item.NewDescription)
                                ? (string)item.NewDescription
                                : COALESCE_DESC(parent);

        int newAssetId = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Asset_Register_Items""
                (""AssetType_ID"",""AssetCategory_ID"",""Asset_SubCategory_ID"",""AssetClass_ID"",
                 ""MeasurementType_ID"",""AssetStatus_ID"",""MunicipalDepartment_ID"",""DivisionID"",
                 ""Description"",""PurchaseAmount"",""AccumulatedDepreciationClosingBalance"",
                 ""AccumulatedImpairmentClosingBalance"",""RevaluationReserveClosingBalance"",
                 ""ResidualValue"",""RemainingUsefulLife"",""UsefulLifeMonthComponent"",
                 ""ParentAssetRegisterItem_ID"",""Decommissioning"",""DateCaptured"",""Capturer_ID"")
            VALUES
                (@newTypeId,@newCatId,@newSubCatId,@newClassId,
                 @newMeasId,@fromStatusId,@fromDept,@fromDivId,
                 @desc,@cost,@accDep,@accImp,@reval,
                 @residual,@rul,@rul,
                 @parentId::VARCHAR,0,NOW(),1)
            RETURNING ""AssetRegisterItem_ID""",
            new {
                newTypeId  = newTypeId  ?? (int?)parent.AssetType_ID,
                newCatId   = newCatId   ?? (int?)parent.AssetCategory_ID,
                newSubCatId = newSubCatId ?? (int?)parent.Asset_SubCategory_ID,
                newClassId = newClassId ?? (int?)parent.AssetClass_ID,
                newMeasId  = newMeasId  ?? (int?)parent.MeasurementType_ID,
                fromStatusId = (int?)parent.AssetStatus_ID,
                fromDept = (string?)parent.MunicipalDepartment_ID,
                fromDivId = (int?)parent.DivisionID,
                desc = newDesc, cost = costAlloc,
                accDep = accDepAlloc, accImp = accImpAlloc, reval = revalAlloc,
                residual = residual ?? (decimal?)parent.ResidualValue,
                rul = rul ?? (decimal?)parent.UsefulLifeMonthComponent,
                parentId
            }, txn);

        if (!string.IsNullOrWhiteSpace((string?)item.NewAssetNumber))
        {
            await conn.ExecuteAsync(
                @"UPDATE ""Asset_Register_Items"" SET ""MunicipalAssetID""=@n WHERE ""AssetRegisterItem_ID""=@id",
                new { n = (string)item.NewAssetNumber, id = newAssetId }, txn);
        }
        return (null, newAssetId);
    }

    private static string COALESCE_DESC(dynamic parent)
    {
        string? d = (string?)parent.Description;
        return string.IsNullOrWhiteSpace(d) ? "Split Asset" : d + " (Split)";
    }

    private async Task<string?> ApproveCombineItem(
        System.Data.Common.DbConnection conn, System.Data.Common.DbTransaction txn,
        dynamic item, string finYear, int processingMonth, int journalTransTypeId)
    {
        int combinedId  = (int)(item.ParentAssetId   ?? 0);
        int survivingId = (int)(item.SurvivingAssetId ?? 0);
        if (combinedId <= 0)  return "CombinedAssetId is missing";
        if (survivingId <= 0) return "SurvivingAssetId is missing";
        if (combinedId == survivingId) return "CombinedAssetId and SurvivingAssetId cannot be the same";

        var combined = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""AssetRegisterItem_ID"", COALESCE(""Decommissioning"", 0) AS ""Decommissioning""
            FROM ""Asset_Register_Items"" WHERE ""AssetRegisterItem_ID""=@combinedId",
            new { combinedId }, txn);
        if (combined is null) return $"Combined asset {combinedId} not found";
        if ((int)(combined.Decommissioning ?? 0) == 1) return $"Asset {combinedId} is already decommissioned";

        var surviving = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""AssetRegisterItem_ID"" FROM ""Asset_Register_Items"" WHERE ""AssetRegisterItem_ID""=@survivingId",
            new { survivingId }, txn);
        if (surviving is null) return $"Surviving asset {survivingId} not found";

        decimal costAmt   = (decimal)(item.CostAllocation   ?? 0m);
        decimal accDepAmt = (decimal)(item.AccDepAllocation  ?? 0m);
        decimal accImpAmt = (decimal)(item.AccImpAllocation  ?? 0m);
        decimal revalAmt  = (decimal)(item.RevalAllocation   ?? 0m);
        DateTime effectiveDate = item.EffectiveDate is DateTime d ? d : DateTime.Today;
        string fy = !string.IsNullOrWhiteSpace((string?)item.FinancialYear) ? (string)item.FinancialYear : finYear;

        int? debitCostPPI    = item.DebitCostPPI    == null ? (int?)null : (int)item.DebitCostPPI;
        int? creditCostPPI   = item.CreditCostPPI   == null ? (int?)null : (int)item.CreditCostPPI;
        int? debitAccDepPPI  = item.DebitAccDepPPI  == null ? (int?)null : (int)item.DebitAccDepPPI;
        int? creditAccDepPPI = item.CreditAccDepPPI == null ? (int?)null : (int)item.CreditAccDepPPI;
        int? debitAccImpPPI  = item.DebitAccImpPPI  == null ? (int?)null : (int)item.DebitAccImpPPI;
        int? creditAccImpPPI = item.CreditAccImpPPI == null ? (int?)null : (int)item.CreditAccImpPPI;
        int? debitRevalPPI   = item.DebitRevalPPI   == null ? (int?)null : (int)item.DebitRevalPPI;
        int? creditRevalPPI  = item.CreditRevalPPI  == null ? (int?)null : (int)item.CreditRevalPPI;

        var transactionId = Guid.NewGuid();
        string docNumber = await _txnService.GenerateDocumentNumber(conn, 420, txn);
        int intDocNum = int.TryParse(docNumber.Split('/').LastOrDefault(), out var dn) ? dn : 1;

        int journalId = await _txnService.InsertJournalAsset(conn, (System.Data.Common.DbTransaction)txn,
            fy, processingMonth, transactionId, journalTransTypeId,
            effectiveDate, null, null, costAmt, docNumber, intDocNum, combinedId,
            itemDescription: "Asset Combine - Reclassification");

        var outboxId = await _txnService.CreateGlOutboxHeaderAsync(
            conn, (System.Data.Common.DbTransaction)txn, "ASSET_COMBINE", docNumber);

        async Task PostGlLeg(int? ppiId, decimal amount, bool isDebit, string narration)
        {
            if (!ppiId.HasValue || amount <= 0) return;
            await _txnService.InsertGeneralLedgerEntry(conn, (System.Data.Common.DbTransaction)txn,
                effectiveDate, processingMonth, null, fy,
                null, narration, docNumber,
                debit: isDebit ? amount : (decimal?)null,
                credit: isDebit ? (decimal?)null : amount,
                matchTranGuid: transactionId, journalTransactionTypeId: journalTransTypeId,
                assetLinkId: journalId,
                scoaFundsId: null, scoaRegionId: null, scoaCostingId: null,
                scoaProjectId: null, scoaFunctionId: null, scoaItemId: 0,
                divisionId: null, projectId: null, planProjectItemId: ppiId,
                outboxId: outboxId);
        }

        if (debitCostPPI != creditCostPPI)
        {
            await PostGlLeg(debitCostPPI,  costAmt, true,  "Asset Combine - Cost");
            await PostGlLeg(creditCostPPI, costAmt, false, "Asset Combine - Cost");
        }
        if (debitAccDepPPI != creditAccDepPPI)
        {
            await PostGlLeg(debitAccDepPPI,  accDepAmt, true,  "Asset Combine - AccumulatedDepreciation");
            await PostGlLeg(creditAccDepPPI, accDepAmt, false, "Asset Combine - AccumulatedDepreciation");
        }
        if (accImpAmt > 0 && debitAccImpPPI != creditAccImpPPI)
        {
            await PostGlLeg(debitAccImpPPI,  accImpAmt, true,  "Asset Combine - AccumulatedImpairment");
            await PostGlLeg(creditAccImpPPI, accImpAmt, false, "Asset Combine - AccumulatedImpairment");
        }
        if (revalAmt > 0 && debitRevalPPI != creditRevalPPI)
        {
            await PostGlLeg(debitRevalPPI,  revalAmt, true,  "Asset Combine - RevaluationReserve");
            await PostGlLeg(creditRevalPPI, revalAmt, false, "Asset Combine - RevaluationReserve");
        }

        // Mark combined-away asset as inactive (inside outer transaction)
        await conn.ExecuteAsync(
            @"UPDATE ""Asset_Register_Items"" SET ""Decommissioning""=1 WHERE ""AssetRegisterItem_ID""=@combinedId",
            new { combinedId }, txn);

        return null;
    }

    // ── Reject ─────────────────────────────────────────────────────────────────

    [HttpPost("jobs/{id:int}/reject")]
    public async Task<IActionResult> Reject(int id, [FromBody] Dictionary<string, object?>? body,
        [FromServices] Assets.Authorization.PermissionAuthorizationService authorization)
    {
        string? reason = null;
        if (body is not null && body.TryGetValue("reason", out var rv)) reason = rv?.ToString();
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var job = await conn.QueryFirstOrDefaultAsync<dynamic>(
            @"SELECT ""Job_ID"" AS id, ""Status"" AS status, ""TransactionType"" AS txType
              FROM ""Asset_SplitCombine_Job"" WHERE ""Job_ID""=@id", new { id });
        if (job is null) return NotFound(new { error = "Job not found" });
        string? storedTransactionType = job.txType;
        if (!IsSupportedSplitCombineType(storedTransactionType))
            return BadRequest(new { error = "The stored transaction type is not supported for split/combine rejection." });
        if (!await HasSplitCombinePermissionAsync(storedTransactionType, "REJECT", authorization))
            return SplitCombineActionForbidden();
        var actorId = GetTrustedActorId();
        if (!actorId.HasValue) return Unauthorized(new { error = "Authenticated actor identity is unavailable." });
        if ((string)job.status != "Pending")
            return BadRequest(new { error = $"Only Pending jobs can be rejected (current: {job.status})" });
        await conn.ExecuteAsync(@"
            UPDATE ""Asset_SplitCombine_Job""
            SET ""Status""='Rejected',""RejectionReason""=@reason,""RejectedDate""=NOW(),""RejectedBy""=@rejUserId
            WHERE ""Job_ID""=@id", new { id, reason, rejUserId = actorId.Value });
        return Ok(new { jobId = id, status = "Rejected" });
    }

    // ── Report ─────────────────────────────────────────────────────────────────

    [HttpGet("report")]
    public async Task<IActionResult> GetReport(
        [FromQuery] string? type, [FromQuery] string? finYear,
        [FromQuery] string? status, [FromQuery] string? format,
        [FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate,
        [FromServices] Assets.Authorization.PermissionAuthorizationService authorization)
    {
        if (string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            if (!await Assets.Authorization.ProcessPermissionAuthorization.HasNamedPermissionAsync(
                    HttpContext, authorization, "PAM.BULK_UPLOAD.SPLIT_COMBINE.EXPORT"))
                return SplitCombineActionForbidden();
        }
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var data = (await conn.QueryAsync<dynamic>(@"
            SELECT j.""Job_ID"" AS ""jobId"", j.""TransactionType"" AS ""transactionType"",
                   j.""Status"" AS ""jobStatus"", j.""Reference"" AS ""reference"",
                   j.""FinancialYear"" AS ""financialYear"", j.""ApprovedDate"" AS ""approvedDate"",
                   j.""ApprovedBy"" AS ""approvedBy"", j.""Filename"" AS ""filename"",
                   i.""Item_ID"" AS ""itemId"", i.""RowNumber"" AS ""rowNumber"",
                   i.""ParentAssetId"" AS ""parentAssetId"",
                   COALESCE(par.""MunicipalAssetID"", par.""AssetRegisterItem_ID""::TEXT) AS ""parentAssetNo"",
                   COALESCE(par.""MainAssetDescription"", '') AS ""parentDescription"",
                   i.""SurvivingAssetId"" AS ""survivingAssetId"",
                   COALESCE(sur.""MunicipalAssetID"", sur.""AssetRegisterItem_ID""::TEXT) AS ""survivingAssetNo"",
                   COALESCE(sur.""MainAssetDescription"", '') AS ""survivingDescription"",
                   i.""NewAssetRegisterItemId"" AS ""newAssetRegisterItemId"",
                   COALESCE(newAri.""MunicipalAssetID"", newAri.""AssetRegisterItem_ID""::TEXT) AS ""newAssetNo"",
                   COALESCE(newAri.""MainAssetDescription"", '') AS ""newAssetDescription"",
                   i.""NewDescription"" AS ""newDescription"",
                   i.""CostAllocation"" AS ""costAllocation"",
                   i.""AccDepAllocation"" AS ""accDepAllocation"",
                   i.""AccImpAllocation"" AS ""accImpAllocation"",
                   i.""RevalAllocation"" AS ""revalAllocation"",
                   i.""EffectiveDate"" AS ""effectiveDate"",
                   i.""FinancialYear"" AS ""itemFinYear"",
                   i.""Reason"" AS ""reason"",
                   i.""Status"" AS ""itemStatus"",
                   i.""ErrorMessage"" AS ""errorMessage""
            FROM ""Asset_SplitCombine_Job"" j
            JOIN ""Asset_SplitCombine_JobItem"" i ON i.""Job_ID"" = j.""Job_ID""
            LEFT JOIN ""Asset_Register_Items"" par ON par.""AssetRegisterItem_ID"" = i.""ParentAssetId""
            LEFT JOIN ""Asset_Register_Items"" sur ON sur.""AssetRegisterItem_ID"" = i.""SurvivingAssetId""
            LEFT JOIN ""Asset_Register_Items"" newAri ON newAri.""AssetRegisterItem_ID"" = i.""NewAssetRegisterItemId""
            WHERE (@type IS NULL OR j.""TransactionType"" = @type)
              AND (@finYear IS NULL OR j.""FinancialYear"" = @finYear)
              AND (@status IS NULL OR j.""Status"" = @status)
              AND (@fromDate IS NULL OR j.""ApprovedDate"" >= @fromDate)
              AND (@toDate IS NULL OR j.""ApprovedDate"" <= @toDate)
            ORDER BY j.""Job_ID"" DESC, i.""RowNumber""",
            new { type = (string?)type, finYear = (string?)finYear, status = (string?)status,
                  fromDate = (DateTime?)fromDate, toDate = (DateTime?)toDate })).ToList();

        if (string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase))
            return BuildXlsxReport(data, "Split Combine Report", "split_combine_report");
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
            return BuildCsvReport(data);
        return Ok(data);
    }

    private async Task<bool> HasSplitCombinePermissionAsync(string? storedTransactionType, string action,
        Assets.Authorization.PermissionAuthorizationService authorization)
    {
        if (HasPermissionBypass()) return true;
        if (!IsSupportedSplitCombineType(storedTransactionType)) return false;
        return await Assets.Authorization.ProcessPermissionAuthorization.HasNamedPermissionAsync(
            HttpContext, authorization, $"PAM.BULK_UPLOAD.SPLIT_COMBINE.{action}");
    }

    private static bool IsSupportedSplitCombineType(string? transactionType) =>
        string.Equals(transactionType, "Split", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(transactionType, "Combine", StringComparison.OrdinalIgnoreCase);

    private bool HasPermissionBypass() =>
        Assets.Authorization.ProcessPermissionAuthorization.HasPermissionBypass(HttpContext);

    private int? GetTrustedActorId()
    {
        var nameIdentifier = HttpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (int.TryParse(nameIdentifier, out var actorId) && actorId > 0) return actorId;
        return HasPermissionBypass() ? 1 : null;
    }

    private IActionResult SplitCombineActionForbidden() =>
        StatusCode(StatusCodes.Status403Forbidden,
            new { error = "The stored transaction type is unknown or the required split/combine process permission is not assigned." });

    private static readonly string[] ReportCols = {
        "jobId", "transactionType", "effectiveDate",
        "parentAssetNo", "parentDescription",
        "survivingAssetNo", "survivingDescription",
        "newAssetNo", "newAssetDescription",
        "financialYear", "costAllocation", "accDepAllocation", "accImpAllocation", "revalAllocation",
        "itemStatus", "approvedDate", "approvedBy"
    };

    private static readonly string[] ReportColLabels = {
        "Job ID", "Type", "Effective Date",
        "Source Asset No.", "Source Asset Description",
        "Target Asset No.", "Target Asset Description",
        "New Asset No.", "New Asset Description",
        "Financial Year", "Cost (R)", "Acc. Dep. (R)", "Acc. Imp. (R)", "Reval. Reserve (R)",
        "Status", "Approved Date", "Approved By"
    };

    private IActionResult BuildXlsxReport(IList<dynamic> data, string sheetName, string filePrefix)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(sheetName);
        for (int c = 0; c < ReportColLabels.Length; c++)
        {
            var hdr = ws.Cell(1, c + 1);
            hdr.Value = ReportColLabels[c];
            hdr.Style.Font.Bold = true;
            hdr.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e3a5f");
            hdr.Style.Font.FontColor = XLColor.White;
        }
        for (int r = 0; r < data.Count; r++)
        {
            var row = (IDictionary<string, object?>)data[r];
            for (int c = 0; c < ReportCols.Length; c++)
            {
                row.TryGetValue(ReportCols[c], out var v);
                ws.Cell(r + 2, c + 1).Value = v == null ? "" : v.ToString();
            }
        }
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        string fname = $"{filePrefix}_{DateTime.Today:yyyy-MM-dd}.xlsx";
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fname);
    }

    private IActionResult BuildCsvReport(IList<dynamic> data)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Join(",", ReportColLabels.Select(l => $"\"{l}\"")));
        foreach (var row2 in data)
        {
            var row = (IDictionary<string, object?>)row2;
            var cells = ReportCols.Select(col => {
                row.TryGetValue(col, out var v);
                var s = v == null ? "" : v.ToString()!.Replace("\"", "\"\"");
                return $"\"{s}\"";
            });
            sb.AppendLine(string.Join(",", cells));
        }
        string fname2 = $"split_combine_report_{DateTime.Today:yyyy-MM-dd}.csv";
        return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", fname2);
    }
}
