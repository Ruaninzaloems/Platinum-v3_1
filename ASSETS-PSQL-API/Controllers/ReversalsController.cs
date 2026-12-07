using Microsoft.AspNetCore.Mvc;
using Dapper;
using AssetManagement.Data;
using AssetManagement.Services;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/transaction-reversals")]
public class ReversalsController : ControllerBase
{
    private readonly DbConnectionFactory _db;
    private readonly TransactionService _txnService;

    public ReversalsController(DbConnectionFactory db, TransactionService txnService)
    {
        _db = db;
        _txnService = txnService;
    }

    // ── GET /api/transaction-reversals ──────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetReversalRequests([FromQuery] string? status = null)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var tableExists = await conn.QuerySingleAsync<bool>(@"
            SELECT EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'Asset_Reversal_Requests'
            )");
        if (!tableExists) return Ok(new List<object>());

        var whereStatus = string.IsNullOrWhiteSpace(status) ? "" : @"WHERE r.""Status"" = @status";
        var items = await conn.QueryAsync<dynamic>($@"
            SELECT r.*,
                   i.""MunicipalAssetID"" AS ""AssetNumber"", i.""Description"" AS ""AssetDescription"",
                   t.""TransactionDate"" AS ""PivotTransactionDate"",
                   rd.""Description"" AS ""TransactionTypeName""
            FROM ""Asset_Reversal_Requests"" r
            LEFT JOIN ""Asset_Register_Items"" i ON i.""AssetRegisterItem_ID"" = r.""AssetRegisterItem_ID""
            LEFT JOIN ""Asset_Register_Transactions"" t ON t.""ID"" = r.""PivotTransactionID""
            LEFT JOIN ""Const_ReferenceData_sys"" rd ON rd.""ReferenceData_ID"" = t.""TransactionTypeID""
            {whereStatus}
            ORDER BY r.""RequestedDate"" DESC
            LIMIT 200",
            new { status });
        return Ok(items);
    }

    // ── GET /api/transaction-reversals/search?assetId=&finYear=&finPeriod=&transactionTypeId= ──
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] int assetId = 0,
        [FromQuery] string? finYear = null,
        [FromQuery] int? finPeriod = null,
        [FromQuery] int? transactionTypeId = null)
    {
        if (assetId <= 0) return BadRequest(new { error = "assetId is required" });
        return await GetEligibleTransactions(assetId, finYear, finPeriod, transactionTypeId);
    }

    // ── GET /api/transaction-reversals/eligible/{assetId} ───────────────────
    [HttpGet("eligible/{assetId:int}")]
    public async Task<IActionResult> GetEligibleTransactions(int assetId,
        [FromQuery] string? finYear = null,
        [FromQuery] int? finPeriod = null,
        [FromQuery] int? transactionTypeId = null)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        // Build optional WHERE clauses dynamically — PostgreSQL cannot infer the type of
        // DBNull.Value parameters in "@p IS NULL OR col = @p" patterns (error 42P08).
        var extraWhere = new System.Text.StringBuilder();
        var dp = new Dapper.DynamicParameters();
        dp.Add("assetId", assetId);

        if (!string.IsNullOrWhiteSpace(finYear))
        {
            extraWhere.Append(@" AND t.""FinancialYear"" = @finYear");
            dp.Add("finYear", finYear);
        }
        if (finPeriod.HasValue)
        {
            extraWhere.Append(@" AND t.""FinancialPeriod"" = @finPeriod");
            dp.Add("finPeriod", finPeriod.Value);
        }
        if (transactionTypeId.HasValue)
        {
            extraWhere.Append(@" AND t.""TransactionTypeID"" = @transactionTypeId");
            dp.Add("transactionTypeId", transactionTypeId.Value);
        }

        var sql = $@"
            SELECT
                t.""ID"",
                t.""AssetRegisterItem_ID"",
                t.""TransactionDate"",
                t.""FinancialYear"",
                t.""FinancialPeriod"",
                t.""PurchaseAmount"",
                t.""CurrentValue"",
                t.""DepreciationValue"",
                t.""ImpairmentValue"",
                t.""ImpairmentReversalValue"",
                t.""RevaluationValue"",
                t.""FairValue"",
                t.""DisposalValue"",
                t.""TransferFromValue"",
                t.""TransferToValue"",
                t.""GLGUID_ID"",
                t.""TransactionTypeID"",
                t.""TransactionTypeID"" AS ""HighLevelTypeId"",
                rd.""Description"" AS ""TransactionTypeName"",
                CASE
                    WHEN t.""DepreciationValue"" <> 0 THEN ABS(t.""DepreciationValue"")
                    WHEN t.""ImpairmentValue"" <> 0 THEN ABS(t.""ImpairmentValue"")
                    WHEN t.""ImpairmentReversalValue"" <> 0 THEN ABS(t.""ImpairmentReversalValue"")
                    WHEN t.""RevaluationValue"" <> 0 THEN ABS(t.""RevaluationValue"")
                    WHEN t.""FairValue"" <> 0 THEN ABS(t.""FairValue"")
                    WHEN t.""DisposalValue"" <> 0 THEN ABS(t.""DisposalValue"")
                    ELSE 0
                END AS ""Amount"",
                EXISTS (
                    SELECT 1 FROM ""Asset_Reversal_Requests"" rr
                    WHERE rr.""PivotTransactionID"" = t.""ID"" AND rr.""Status"" IN ('Pending','Approved')
                ) AS ""HasPendingReversal""
            FROM ""Asset_Register_Transactions"" t
            LEFT JOIN ""Const_ReferenceData_sys"" rd ON rd.""ReferenceData_ID"" = t.""TransactionTypeID""
            WHERE t.""AssetRegisterItem_ID"" = @assetId
              AND COALESCE(t.""IsReversed"", FALSE) = FALSE
              AND (rd.""Description"" IS NULL OR (rd.""Description"" NOT LIKE '%WIP%' AND rd.""Description"" NOT LIKE '%Bulk Upload%' AND rd.""Description"" NOT LIKE '%Opening Balance%'))
              {extraWhere}
            ORDER BY t.""TransactionDate"" DESC, t.""ID"" DESC
            LIMIT 100";

        var items = await conn.QueryAsync<dynamic>(sql, dp);
        return Ok(items);
    }

    // ── GET /api/transaction-reversals/cascade?fromTransactionId= ──────────
    [HttpGet("cascade")]
    public async Task<IActionResult> CascadeAlias([FromQuery] int fromTransactionId = 0)
    {
        if (fromTransactionId <= 0)
            return BadRequest(new { error = "fromTransactionId is required" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var pivot = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""ID"", ""AssetRegisterItem_ID"", ""FinancialYear"", ""FinancialPeriod"", ""TransactionDate""
            FROM ""Asset_Register_Transactions""
            WHERE ""ID"" = @fromTransactionId",
            new { fromTransactionId });

        if (pivot == null) return NotFound(new { error = "Transaction not found" });

        int assetId = (int)pivot.AssetRegisterItem_ID;
        string pivotFinYear = (string)(pivot.FinancialYear ?? "");

        return await FetchCascadeRows(conn, assetId, fromTransactionId, pivotFinYear);
    }

    // ── GET /api/transaction-reversals/cascade-preview/{assetId}/{pivotId} ──
    [HttpGet("cascade-preview/{assetId:int}/{pivotTransactionId:int}")]
    public async Task<IActionResult> GetCascadePreview(int assetId, int pivotTransactionId,
        [FromQuery] string? finYear = null)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var pivot = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""ID"", ""FinancialYear"", ""FinancialPeriod"", ""TransactionDate""
            FROM ""Asset_Register_Transactions""
            WHERE ""ID"" = @pivotTransactionId AND ""AssetRegisterItem_ID"" = @assetId",
            new { pivotTransactionId, assetId });

        if (pivot == null) return NotFound(new { error = "Pivot transaction not found" });

        string pivotFinYear = (string)(pivot.FinancialYear ?? finYear ?? "");
        return await FetchCascadeRows(conn, assetId, pivotTransactionId, pivotFinYear);
    }

    private async Task<IActionResult> FetchCascadeRows(
        System.Data.Common.DbConnection conn, int assetId, int fromTransactionId, string finYear)
    {
        var cascadeRows = await conn.QueryAsync<dynamic>(@"
            SELECT
                t.""ID"",
                t.""AssetRegisterItem_ID"",
                t.""TransactionDate"",
                t.""FinancialYear"",
                t.""FinancialPeriod"",
                t.""GLGUID_ID"",
                rd.""Description"" AS ""TransactionTypeName"",
                gl.""DocumentNumber"",
                CASE
                    WHEN t.""DepreciationValue"" <> 0 THEN ABS(t.""DepreciationValue"")
                    WHEN t.""ImpairmentValue"" <> 0 THEN ABS(t.""ImpairmentValue"")
                    WHEN t.""ImpairmentReversalValue"" <> 0 THEN ABS(t.""ImpairmentReversalValue"")
                    WHEN t.""RevaluationValue"" <> 0 THEN ABS(t.""RevaluationValue"")
                    WHEN t.""FairValue"" <> 0 THEN ABS(t.""FairValue"")
                    WHEN t.""DisposalValue"" <> 0 THEN ABS(t.""DisposalValue"")
                    ELSE 0
                END AS ""Amount""
            FROM ""Asset_Register_Transactions"" t
            LEFT JOIN ""Const_ReferenceData_sys"" rd ON rd.""ReferenceData_ID"" = t.""TransactionTypeID""
            LEFT JOIN LATERAL (
                SELECT ""DocumentNumber""
                FROM ""Asset_GeneralLedger""
                WHERE ""MatchTranGuid"" = t.""GLGUID_ID""::uuid
                LIMIT 1
            ) gl ON TRUE
            WHERE t.""AssetRegisterItem_ID"" = @assetId
              AND t.""ID"" >= @fromTransactionId
              AND t.""FinancialYear"" = @finYear
              AND COALESCE(t.""IsReversed"", FALSE) = FALSE
            ORDER BY t.""ID"" ASC",
            new { assetId, fromTransactionId, finYear });

        var rows = cascadeRows.ToList();
        return Ok(new
        {
            fromTransactionId,
            assetId,
            pivotFinancialYear = finYear,
            totalCount = rows.Count,
            transactions = rows
        });
    }

    // ── GET /api/transaction-reversals/detail?reversalRequestId= ────────────
    [HttpGet("detail")]
    public async Task<IActionResult> GetDetail([FromQuery] int reversalRequestId = 0)
    {
        if (reversalRequestId <= 0) return BadRequest(new { error = "reversalRequestId is required" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var tableExists = await conn.QuerySingleAsync<bool>(@"
            SELECT EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'Asset_Reversal_Requests'
            )");
        if (!tableExists) return NotFound(new { error = "Reversals table not found" });

        var req = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT r.*,
                   i.""MunicipalAssetID"" AS ""AssetNumber"", i.""Description"" AS ""AssetDescription"",
                   t.""TransactionDate"" AS ""PivotTransactionDate"",
                   t.""FinancialYear"" AS ""PivotFinancialYear"",
                   t.""FinancialPeriod"" AS ""PivotFinancialPeriod"",
                   rd.""Description"" AS ""TransactionTypeName""
            FROM ""Asset_Reversal_Requests"" r
            LEFT JOIN ""Asset_Register_Items"" i ON i.""AssetRegisterItem_ID"" = r.""AssetRegisterItem_ID""
            LEFT JOIN ""Asset_Register_Transactions"" t ON t.""ID"" = r.""PivotTransactionID""
            LEFT JOIN ""Const_ReferenceData_sys"" rd ON rd.""ReferenceData_ID"" = t.""TransactionTypeID""
            WHERE r.""ReversalRequest_ID"" = @id",
            new { id = reversalRequestId });

        if (req == null) return NotFound(new { error = "Reversal request not found" });

        int assetId = (int)req.AssetRegisterItem_ID;
        int pivotId = (int)req.PivotTransactionID;
        string finYear = (string)(req.PivotFinancialYear ?? req.FinancialYear ?? "");

        // Asset header card data
        var asset = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT a.""AssetRegisterItem_ID"", a.""Description"", a.""PurchaseAmount"",
                   a.""AccumulatedDepreciationClosingBalance"", a.""CarryingAmountClosingBalance"",
                   a.""RemainingUsefulLife"", a.""ResidualValue"",
                   at.""AssetTypeDesc""                  AS ""AssetTypeName"",
                   cat.""AssetCategoryDesc""             AS ""CategoryName"",
                   sub.""Asset_SubCategoryDescription"" AS ""SubCategoryName""
            FROM ""Asset_Register_Items"" a
            LEFT JOIN ""Const_AssetType_Sys""     at  ON a.""AssetType_ID""         = at.""AssetType_ID""
            LEFT JOIN ""Const_AssetCategory_sys"" cat ON a.""AssetCategory_ID""     = cat.""AssetCategoryID""
            LEFT JOIN ""Const_Asset_SubCategory"" sub ON a.""Asset_SubCategory_ID"" = sub.""Asset_SubCategory_ID""
            WHERE a.""AssetRegisterItem_ID"" = @assetId",
            new { assetId });

        var assetDict = (IDictionary<string, object?>?)asset;
        var projected = new
        {
            accumulatedDepreciation = assetDict != null && assetDict.TryGetValue("AccumulatedDepreciationClosingBalance", out var ad) ? Convert.ToDecimal(ad ?? 0m) : 0m,
            carryingAmount          = assetDict != null && assetDict.TryGetValue("CarryingAmountClosingBalance",          out var ca) ? Convert.ToDecimal(ca ?? 0m) : 0m
        };

        // Fetch cascade rows for approver visibility
        var cascadeRows = await conn.QueryAsync<dynamic>(@"
            SELECT
                t.""ID"",
                t.""TransactionDate"",
                t.""FinancialYear"",
                t.""FinancialPeriod"",
                rd.""Description"" AS ""TransactionTypeName"",
                gl.""DocumentNumber"",
                CASE
                    WHEN t.""DepreciationValue"" <> 0 THEN ABS(t.""DepreciationValue"")
                    WHEN t.""ImpairmentValue"" <> 0 THEN ABS(t.""ImpairmentValue"")
                    WHEN t.""ImpairmentReversalValue"" <> 0 THEN ABS(t.""ImpairmentReversalValue"")
                    WHEN t.""RevaluationValue"" <> 0 THEN ABS(t.""RevaluationValue"")
                    WHEN t.""FairValue"" <> 0 THEN ABS(t.""FairValue"")
                    WHEN t.""DisposalValue"" <> 0 THEN ABS(t.""DisposalValue"")
                    ELSE 0
                END AS ""Amount""
            FROM ""Asset_Register_Transactions"" t
            LEFT JOIN ""Const_ReferenceData_sys"" rd ON rd.""ReferenceData_ID"" = t.""TransactionTypeID""
            LEFT JOIN LATERAL (
                SELECT ""DocumentNumber""
                FROM ""Asset_GeneralLedger""
                WHERE ""MatchTranGuid"" = t.""GLGUID_ID""::uuid
                LIMIT 1
            ) gl ON TRUE
            WHERE t.""AssetRegisterItem_ID"" = @assetId
              AND t.""ID"" >= @pivotId
              AND t.""FinancialYear"" = @finYear
              AND COALESCE(t.""IsReversed"", FALSE) = FALSE
            ORDER BY t.""ID"" ASC",
            new { assetId, pivotId, finYear });

        return Ok(new { request = req, asset, projected, cascadeRows = cascadeRows.ToList(), totalCascadeCount = cascadeRows.Count() });
    }

    // ── GET /api/transaction-reversals/{id} ─────────────────────────────────
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetReversalRequest(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var tableExists = await conn.QuerySingleAsync<bool>(@"
            SELECT EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'Asset_Reversal_Requests'
            )");
        if (!tableExists) return NotFound(new { error = "Reversals table not found" });

        var item = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT r.*,
                   i.""MunicipalAssetID"" AS ""AssetNumber"", i.""Description"" AS ""AssetDescription"",
                   t.""TransactionDate"" AS ""PivotTransactionDate"",
                   t.""FinancialYear"" AS ""PivotFinancialYear"",
                   t.""FinancialPeriod"" AS ""PivotFinancialPeriod"",
                   rd.""Description"" AS ""TransactionTypeName""
            FROM ""Asset_Reversal_Requests"" r
            LEFT JOIN ""Asset_Register_Items"" i ON i.""AssetRegisterItem_ID"" = r.""AssetRegisterItem_ID""
            LEFT JOIN ""Asset_Register_Transactions"" t ON t.""ID"" = r.""PivotTransactionID""
            LEFT JOIN ""Const_ReferenceData_sys"" rd ON rd.""ReferenceData_ID"" = t.""TransactionTypeID""
            WHERE r.""ReversalRequest_ID"" = @id",
            new { id });
        if (item == null) return NotFound(new { error = "Reversal request not found" });
        return Ok(item);
    }

    // ── POST /api/transaction-reversals/submit (alias) ────────────────────
    [HttpPost("submit")]
    public async Task<IActionResult> Submit([FromBody] ReversalRequestBody body)
        => await SubmitReversalRequest(body);

    // ── POST /api/transaction-reversals/request ───────────────────────────
    [HttpPost("request")]
    public async Task<IActionResult> SubmitReversalRequest([FromBody] ReversalRequestBody body)
    {
        int effectivePivotId = body.EffectivePivotId;
        if (effectivePivotId <= 0) return BadRequest(new { error = "PivotTransactionId or FromTransactionId is required" });
        if (string.IsNullOrWhiteSpace(body.ReversalReason)) return BadRequest(new { error = "ReversalReason is required" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var tableExists = await conn.QuerySingleAsync<bool>(@"
            SELECT EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'Asset_Reversal_Requests'
            )");
        if (!tableExists) return StatusCode(500, new { error = "Reversals table does not exist. Please restart the server." });

        // Support spec contract: derive assetId from transaction when AssetRegisterItemId not supplied
        dynamic? pivot;
        if (body.AssetRegisterItemId > 0)
        {
            pivot = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT ""ID"", ""AssetRegisterItem_ID"", ""FinancialYear"", ""FinancialPeriod""
                FROM ""Asset_Register_Transactions""
                WHERE ""ID"" = @id AND ""AssetRegisterItem_ID"" = @assetId",
                new { id = effectivePivotId, assetId = body.AssetRegisterItemId });
        }
        else
        {
            pivot = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT ""ID"", ""AssetRegisterItem_ID"", ""FinancialYear"", ""FinancialPeriod""
                FROM ""Asset_Register_Transactions""
                WHERE ""ID"" = @id",
                new { id = effectivePivotId });
        }
        if (pivot == null) return NotFound(new { error = "Transaction not found" });

        int resolvedAssetId = body.AssetRegisterItemId > 0 ? body.AssetRegisterItemId : (int)pivot.AssetRegisterItem_ID;

        var (currentYear, _) = _txnService.GetCurrentFinancialPeriod();
        string pivotYear = (string)(pivot.FinancialYear ?? "");
        if (pivotYear != currentYear)
            return BadRequest(new { error = $"Only transactions in the current financial year ({currentYear}) may be reversed. This transaction belongs to year {pivotYear}." });

        var existing = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""ReversalRequest_ID"" FROM ""Asset_Reversal_Requests""
            WHERE ""PivotTransactionID"" = @pivotId AND ""Status"" IN ('Pending','Approved')",
            new { pivotId = effectivePivotId });
        if (existing != null) return BadRequest(new { error = "A pending or approved reversal request already exists for this transaction" });

        int requestedBy = body.SubmittedBy > 0 ? body.SubmittedBy : 1;

        var newId = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Asset_Reversal_Requests""
                (""AssetRegisterItem_ID"", ""PivotTransactionID"", ""ReversalReason"", ""Status"",
                 ""RequestedBy"", ""RequestedDate"", ""FinancialYear"", ""FinancialPeriod"", ""Notes"")
            VALUES (@assetId, @pivotId, @reason, 'Pending', @requestedBy, NOW(), @finYear, @finPeriod, @notes)
            RETURNING ""ReversalRequest_ID""",
            new
            {
                assetId = resolvedAssetId,
                pivotId = effectivePivotId,
                reason = body.ReversalReason,
                requestedBy,
                finYear = (object?)(pivot.FinancialYear) ?? DBNull.Value,
                finPeriod = (object?)(pivot.FinancialPeriod) ?? DBNull.Value,
                notes = (object?)body.Notes ?? DBNull.Value
            });

        var workflowDef = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""id"" FROM ""Asset_WorkflowDefinitions""
            WHERE ""entity_type"" = 'Reversal' AND ""is_active"" = TRUE LIMIT 1");
        if (workflowDef != null)
        {
            int defId = (int)workflowDef.id;
            await conn.ExecuteAsync(@"
                INSERT INTO ""Asset_WorkflowInstances""
                    (""definition_id"", ""entity_type"", ""entity_id"", ""current_step"", ""status"", ""initiated_by"", ""data"", ""mssql_reference_id"")
                VALUES (@defId, 'Reversal', @entityId, 1, 'pending', 1, '{}'::jsonb, @refId)",
                new { defId, entityId = newId.ToString(), refId = newId.ToString() });
        }

        var created = await conn.QueryFirstAsync<dynamic>(@"SELECT * FROM ""Asset_Reversal_Requests"" WHERE ""ReversalRequest_ID"" = @id", new { id = newId });
        return CreatedAtAction(null, created);
    }

    // ── POST /api/transaction-reversals/approve/{id} ──────────────────────
    [HttpPost("approve/{id:int}")]
    public async Task<IActionResult> Approve(int id, [FromBody] ReversalActionBody? body = null)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var tableExists = await conn.QuerySingleAsync<bool>(@"
            SELECT EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'Asset_Reversal_Requests'
            )");
        if (!tableExists) return StatusCode(500, new { error = "Reversals table does not exist" });

        var req = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT * FROM ""Asset_Reversal_Requests"" WHERE ""ReversalRequest_ID"" = @id", new { id });
        if (req == null) return NotFound(new { error = "Reversal request not found" });
        if ((string)req.Status == "Approved") return BadRequest(new { error = "Reversal already approved" });
        if ((string)req.Status == "Rejected") return BadRequest(new { error = "Reversal was rejected and cannot be approved" });

        int assetId = (int)req.AssetRegisterItem_ID;
        int pivotId = (int)req.PivotTransactionID;
        string pivotFinYear = "";

        // Get current financial period for GL posting
        var (currentFinYear, currentFinPeriod) = _txnService.GetCurrentFinancialPeriod();
        var currentPostingDate = DateTime.Today;

        // Apply gl_posting_year override if set — matches the override applied by InsertGeneralLedgerEntryAsync
        try
        {
            var glPostingYear = await conn.QueryFirstOrDefaultAsync<string?>(
                @"SELECT COALESCE(""gl_posting_year"", ""financial_year"") FROM ""Asset_OrganisationSettings"" LIMIT 1");
            if (!string.IsNullOrEmpty(glPostingYear))
                currentFinYear = glPostingYear;
        }
        catch { }

        // Ensure IsReversed column exists on specialized transaction tables
        try
        {
            await conn.ExecuteAsync(@"ALTER TABLE ""Asset_Depreciation""  ADD COLUMN IF NOT EXISTS ""IsReversed"" SMALLINT NOT NULL DEFAULT 0");
            await conn.ExecuteAsync(@"ALTER TABLE ""Asset_Impairment""    ADD COLUMN IF NOT EXISTS ""IsReversed"" SMALLINT NOT NULL DEFAULT 0");
            await conn.ExecuteAsync(@"ALTER TABLE ""Asset_Revaluations""  ADD COLUMN IF NOT EXISTS ""IsReversed"" SMALLINT NOT NULL DEFAULT 0");
            await conn.ExecuteAsync(@"ALTER TABLE ""Asset_Disposal""      ADD COLUMN IF NOT EXISTS ""IsReversed"" SMALLINT NOT NULL DEFAULT 0");
        }
        catch { }

        var outboxId = Guid.Empty;
        await using var txn = await conn.BeginTransactionAsync();
        try
        {
            var pivotRow = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT ""ID"", ""FinancialYear"", ""FinancialPeriod"", ""GLGUID_ID""
                FROM ""Asset_Register_Transactions""
                WHERE ""ID"" = @pivotId AND ""AssetRegisterItem_ID"" = @assetId",
                new { pivotId, assetId }, txn);
            if (pivotRow == null)
            {
                await txn.RollbackAsync();
                return NotFound(new { error = "Pivot transaction not found" });
            }

            pivotFinYear = (string)(pivotRow.FinancialYear ?? "");

            var rowsToReverse = await conn.QueryAsync<dynamic>(@"
                SELECT ""ID"", ""GLGUID_ID"", ""FinancialYear"", ""FinancialPeriod"", ""DepreciationValue"", ""TransactionTypeID""
                FROM ""Asset_Register_Transactions""
                WHERE ""AssetRegisterItem_ID"" = @assetId
                  AND ""ID"" >= @pivotId
                  AND ""FinancialYear"" = @finYear
                  AND COALESCE(""IsReversed"", FALSE) = FALSE",
                new { assetId, pivotId, finYear = pivotFinYear }, txn);

            var rowList = rowsToReverse.ToList();
            if (rowList.Count == 0)
            {
                await txn.RollbackAsync();
                return BadRequest(new { error = "No eligible transactions found to reverse" });
            }

            var newReversalGuid = Guid.NewGuid();

            // Resolve the pivot transaction's original document number for the outbox header
            string? pivotGlDocNumber = null;
            var pivotGlGuidStr = (string?)(pivotRow.GLGUID_ID);
            if (!string.IsNullOrWhiteSpace(pivotGlGuidStr) && Guid.TryParse(pivotGlGuidStr, out var pivotOrigGuid))
            {
                pivotGlDocNumber = await conn.QueryFirstOrDefaultAsync<string?>(
                    @"SELECT ""DocumentNumber"" FROM ""Asset_GeneralLedger"" WHERE ""MatchTranGuid"" = @guid LIMIT 1",
                    new { guid = pivotOrigGuid }, txn);
            }
            var reversalDocNumber = (pivotGlDocNumber ?? "") + "R";

            // Create GL Outbox header (Guid.Empty returned when inbox is disabled → direct Led_GL path)
            outboxId = await _txnService.CreateGlOutboxHeaderAsync(conn, txn, "REVERSAL", reversalDocNumber);

            foreach (var row in rowList)
            {
                await conn.ExecuteAsync(@"
                    UPDATE ""Asset_Register_Transactions""
                    SET ""IsReversed"" = TRUE
                    WHERE ""ID"" = @artId",
                    new { artId = (int)row.ID }, txn);

                // GL reversal: mirror entries with Debit/Credit swapped, post in CURRENT period
                string? glGuidStr = row.GLGUID_ID as string;
                if (!string.IsNullOrWhiteSpace(glGuidStr) && Guid.TryParse(glGuidStr, out var originalGuid))
                {
                    var glRowCount = await conn.QuerySingleAsync<int>(@"
                        SELECT COUNT(*) FROM ""Asset_GeneralLedger"" WHERE ""MatchTranGuid"" = @guid",
                        new { guid = originalGuid }, txn);

                    if (glRowCount > 0)
                    {
                        // Depreciation is posted as a batch GL entry shared by all assets in the run.
                        // Use the ART DepreciationValue directly for the exact per-asset reversal amount.
                        decimal depValue = 0;
                        try { depValue = Math.Abs(Convert.ToDecimal(row.DepreciationValue ?? 0)); } catch { }

                        if (depValue > 0)
                        {
                            await conn.ExecuteAsync(@"
                                INSERT INTO ""Asset_GeneralLedger"" (
                                    ""PostingDate"", ""ProcessingMonth"", ""VoteID"", ""FinYear"",
                                    ""TransactionTypeID"",
                                    ""TransactionDetails"",
                                    ""DocumentNumber"",
                                    ""Debit"", ""Credit"", ""DateCaptured"", ""CapturerID"",
                                    ""MatchTranGuid"", ""JournalTransactionTypeID"", ""AssetLinkID"",
                                    ""SCOAFundsID"", ""SCOARegionID"", ""SCOACostingID"",
                                    ""SCOAProjectID"", ""SCOAFunctionID"", ""SCOAItemID"",
                                    ""DivisionID"", ""ProjectID"", ""PlanProjectItemID""
                                )
                                SELECT
                                    @postingDate, @processingMonth, ""VoteID"", @currentFinYear,
                                    ""TransactionTypeID"",
                                    SUBSTRING('Reversal – ' || COALESCE(""TransactionDetails"", ''), 1, 500),
                                    SUBSTRING(COALESCE(""DocumentNumber"", '') || 'R', 1, 50),
                                    CASE WHEN COALESCE(""Credit"", 0) > 0 THEN @depValue ELSE 0 END AS ""Debit"",
                                    CASE WHEN COALESCE(""Debit"",  0) > 0 THEN @depValue ELSE 0 END AS ""Credit"",
                                    NOW(), 1,
                                    @newGuid, ""JournalTransactionTypeID"", ""AssetLinkID"",
                                    ""SCOAFundsID"", ""SCOARegionID"", ""SCOACostingID"",
                                    ""SCOAProjectID"", ""SCOAFunctionID"", ""SCOAItemID"",
                                    ""DivisionID"", ""ProjectID"", ""PlanProjectItemID""
                                FROM ""Asset_GeneralLedger""
                                WHERE ""MatchTranGuid"" = @originalGuid",
                                new { postingDate = currentPostingDate, processingMonth = currentFinPeriod, currentFinYear, newGuid = newReversalGuid, originalGuid, depValue }, txn);
                        }
                        else
                        {
                            await conn.ExecuteAsync(@"
                                INSERT INTO ""Asset_GeneralLedger"" (
                                    ""PostingDate"", ""ProcessingMonth"", ""VoteID"", ""FinYear"",
                                    ""TransactionTypeID"",
                                    ""TransactionDetails"",
                                    ""DocumentNumber"",
                                    ""Debit"", ""Credit"", ""DateCaptured"", ""CapturerID"",
                                    ""MatchTranGuid"", ""JournalTransactionTypeID"", ""AssetLinkID"",
                                    ""SCOAFundsID"", ""SCOARegionID"", ""SCOACostingID"",
                                    ""SCOAProjectID"", ""SCOAFunctionID"", ""SCOAItemID"",
                                    ""DivisionID"", ""ProjectID"", ""PlanProjectItemID""
                                )
                                SELECT
                                    @postingDate, @processingMonth, ""VoteID"", @currentFinYear,
                                    ""TransactionTypeID"",
                                    SUBSTRING('Reversal – ' || COALESCE(""TransactionDetails"", ''), 1, 500),
                                    SUBSTRING(COALESCE(""DocumentNumber"", '') || 'R', 1, 50),
                                    ""Credit"" AS ""Debit"",
                                    ""Debit""  AS ""Credit"",
                                    NOW(), 1,
                                    @newGuid, ""JournalTransactionTypeID"", ""AssetLinkID"",
                                    ""SCOAFundsID"", ""SCOARegionID"", ""SCOACostingID"",
                                    ""SCOAProjectID"", ""SCOAFunctionID"", ""SCOAItemID"",
                                    ""DivisionID"", ""ProjectID"", ""PlanProjectItemID""
                                FROM ""Asset_GeneralLedger""
                                WHERE ""MatchTranGuid"" = @originalGuid",
                                new { postingDate = currentPostingDate, processingMonth = currentFinPeriod, currentFinYear, newGuid = newReversalGuid, originalGuid }, txn);
                        }

                        if (outboxId == Guid.Empty)
                        {
                            // Direct Led_GeneralLedger path (inbox disabled)
                            var ledCount = await conn.QuerySingleAsync<int>(@"
                                SELECT COUNT(*) FROM ""Led_GeneralLedger"" WHERE ""MatchTranGuid"" = @guid",
                                new { guid = originalGuid }, txn);
                            if (ledCount > 0)
                            {
                                if (depValue > 0)
                                {
                                    await conn.ExecuteAsync(@"
                                        INSERT INTO ""Led_GeneralLedger"" (
                                            ""PostingDate"", ""ProcessingMonth"", ""VoteID"", ""FinYear"",
                                            ""TransactionTypeID"",
                                            ""TransactionDetails"",
                                            ""DocumentNumber"",
                                            ""Debit"", ""Credit"", ""DateCaptured"", ""CapturerID"",
                                            ""MatchTranGuid"", ""JournalTransactionTypeID"", ""AssetLinkID"",
                                            ""SCOAFundsID"", ""SCOARegionID"", ""SCOACostingID"",
                                            ""SCOAProjectID"", ""SCOAFunctionID"", ""SCOAItemID"",
                                            ""DivisionID"", ""ProjectID"", ""PlanProjectItemID""
                                        )
                                        SELECT
                                            @postingDate, @processingMonth, ""VoteID"", @currentFinYear,
                                            ""TransactionTypeID"",
                                            SUBSTRING('Reversal – ' || COALESCE(""TransactionDetails"", ''), 1, 235),
                                            SUBSTRING(COALESCE(""DocumentNumber"", '') || 'R', 1, 50),
                                            CASE WHEN COALESCE(""Credit"", 0) > 0 THEN @depValue ELSE 0 END AS ""Debit"",
                                            CASE WHEN COALESCE(""Debit"",  0) > 0 THEN @depValue ELSE 0 END AS ""Credit"",
                                            NOW(), 1,
                                            @newGuid, ""JournalTransactionTypeID"", ""AssetLinkID"",
                                            ""SCOAFundsID"", ""SCOARegionID"", ""SCOACostingID"",
                                            ""SCOAProjectID"", ""SCOAFunctionID"", ""SCOAItemID"",
                                            ""DivisionID"", ""ProjectID"", ""PlanProjectItemID""
                                        FROM ""Led_GeneralLedger""
                                        WHERE ""MatchTranGuid"" = @originalGuid",
                                        new { postingDate = currentPostingDate, processingMonth = currentFinPeriod, currentFinYear, newGuid = newReversalGuid, originalGuid, depValue }, txn);
                                }
                                else
                                {
                                    await conn.ExecuteAsync(@"
                                        INSERT INTO ""Led_GeneralLedger"" (
                                            ""PostingDate"", ""ProcessingMonth"", ""VoteID"", ""FinYear"",
                                            ""TransactionTypeID"",
                                            ""TransactionDetails"",
                                            ""DocumentNumber"",
                                            ""Debit"", ""Credit"", ""DateCaptured"", ""CapturerID"",
                                            ""MatchTranGuid"", ""JournalTransactionTypeID"", ""AssetLinkID"",
                                            ""SCOAFundsID"", ""SCOARegionID"", ""SCOACostingID"",
                                            ""SCOAProjectID"", ""SCOAFunctionID"", ""SCOAItemID"",
                                            ""DivisionID"", ""ProjectID"", ""PlanProjectItemID""
                                        )
                                        SELECT
                                            @postingDate, @processingMonth, ""VoteID"", @currentFinYear,
                                            ""TransactionTypeID"",
                                            SUBSTRING('Reversal – ' || COALESCE(""TransactionDetails"", ''), 1, 235),
                                            SUBSTRING(COALESCE(""DocumentNumber"", '') || 'R', 1, 50),
                                            ""Credit"" AS ""Debit"",
                                            ""Debit""  AS ""Credit"",
                                            NOW(), 1,
                                            @newGuid, ""JournalTransactionTypeID"", ""AssetLinkID"",
                                            ""SCOAFundsID"", ""SCOARegionID"", ""SCOACostingID"",
                                            ""SCOAProjectID"", ""SCOAFunctionID"", ""SCOAItemID"",
                                            ""DivisionID"", ""ProjectID"", ""PlanProjectItemID""
                                        FROM ""Led_GeneralLedger""
                                        WHERE ""MatchTranGuid"" = @originalGuid",
                                        new { postingDate = currentPostingDate, processingMonth = currentFinPeriod, currentFinYear, newGuid = newReversalGuid, originalGuid }, txn);
                                }
                            }
                        }
                    }
                }
            }

            // Stamp specialized transaction tables so that reports and list views correctly
            // exclude reversed entries. Each table is only stamped when its corresponding
            // transaction type is present in the reversal batch.
            // IDs from Const_ReferenceData_sys (ReferenceTypeID=2):
            //   22 = Depreciation, 23 = Revaluation, 24 = Impairment, 26 = Disposal
            // Asset_Depreciation uses only periods from non-disposal ART rows so that a
            // disposal reversal does not incorrectly stamp unrelated catchup dep rows.
            //
            // Corrective query for any pre-existing incorrectly stamped catchup dep rows:
            // UPDATE "Asset_Depreciation" SET "IsReversed" = 0
            // WHERE "IsReversed" = 1 AND "DepRunType" = 'CatchUp'
            // AND NOT EXISTS (
            //   SELECT 1 FROM "Asset_Register_Transactions"
            //   WHERE "AssetRegisterItem_ID" = "Asset_Depreciation"."AssetRegisterItem_ID"
            //     AND COALESCE("IsReversed", 0) = 1
            //     AND "FinancialPeriod" = "Asset_Depreciation"."MonthID"
            // )

            bool hasImpairmentRow = rowList.Any(r => {
                try { return Convert.ToInt32(r.TransactionTypeID ?? 0) == 24; } catch { return false; }
            });
            bool hasRevaluationRow = rowList.Any(r => {
                try { return Convert.ToInt32(r.TransactionTypeID ?? 0) == 23; } catch { return false; }
            });

            // Dep stamp: derive periods only from non-disposal ART rows (type != 26)
            var reversedDepPeriods = rowList
                .Where(r => { try { return Convert.ToInt32(r.TransactionTypeID ?? 0) != 26; } catch { return true; } })
                .Select(r => { try { return (int?)(int)r.FinancialPeriod; } catch { return (int?)null; } })
                .Where(p => p.HasValue && p.Value > 0).Select(p => p!.Value).Distinct().ToArray();

            if (reversedDepPeriods.Length > 0)
            {
                await conn.ExecuteAsync(@"
                    UPDATE ""Asset_Depreciation""
                    SET ""IsReversed"" = 1
                    WHERE ""AssetRegisterItem_ID"" = @assetId
                      AND ""FinYear"" = @finYear
                      AND ""MonthID"" = ANY(@periods)
                      AND COALESCE(""IsReversed"", 0) = 0",
                    new { assetId, finYear = pivotFinYear, periods = reversedDepPeriods }, txn);
            }

            if (hasImpairmentRow)
            {
                await conn.ExecuteAsync(@"
                    UPDATE ""Asset_Impairment""
                    SET ""IsReversed"" = 1
                    WHERE ""Asset_ItemID"" = @assetId
                      AND ""FinYear"" = @finYear
                      AND COALESCE(""Approved"", 0) = 1
                      AND COALESCE(""IsReversed"", 0) = 0",
                    new { assetId, finYear = pivotFinYear }, txn);
            }

            if (hasRevaluationRow && pivotFinYear.Length >= 9)
            {
                await conn.ExecuteAsync(@"
                    UPDATE ""Asset_Revaluations""
                    SET ""IsReversed"" = 1
                    WHERE ""AssetRegisterID"" = @assetId
                      AND COALESCE(""Approved"", FALSE) = TRUE
                      AND COALESCE(""IsReversed"", 0) = 0
                      AND (
                          (EXTRACT(YEAR FROM ""RevalutionDate"") = @startYear AND EXTRACT(MONTH FROM ""RevalutionDate"") >= 7)
                          OR
                          (EXTRACT(YEAR FROM ""RevalutionDate"") = @endYear   AND EXTRACT(MONTH FROM ""RevalutionDate"") <= 6)
                      )",
                    new { assetId, startYear = int.Parse(pivotFinYear.Substring(0, 4)), endYear = int.Parse(pivotFinYear.Substring(5, 4)) }, txn);
            }

            // If any reversed ART row is a disposal (type 26), stamp Asset_Disposal.IsReversed and
            // clear the disposal fields on Asset_Register_Items so the FAR no longer shows them.
            bool hasDisposalRow = rowList.Any(r => {
                try { return Convert.ToInt32(r.TransactionTypeID ?? 0) == 26; } catch { return false; }
            });
            if (hasDisposalRow)
            {
                await conn.ExecuteAsync(@"
                    UPDATE ""Asset_Disposal""
                    SET ""IsReversed"" = 1
                    WHERE ""AssetItemID"" = @assetId
                      AND ""FinYear"" = @finYear
                      AND ""Status"" = 'Approved'
                      AND COALESCE(""IsReversed"", 0) = 0",
                    new { assetId, finYear = pivotFinYear }, txn);

                await conn.ExecuteAsync(@"
                    UPDATE ""Asset_Register_Items""
                    SET ""DateOfDisposal""                  = NULL,
                        ""DisposalAmountCost""              = NULL,
                        ""DisposalProceeds""                = NULL,
                        ""ProfitOrLossOnDisposal""          = NULL,
                        ""AccumulatedDepreciationDisposal"" = NULL,
                        ""AssetStatus_ID""                  = COALESCE(
                            (SELECT ""AssetStatus_ID""
                             FROM ""Const_AssetStatus_Sys""
                             WHERE ""AssetStatusDesc"" LIKE '%Active%'
                                OR ""AssetStatusDesc"" LIKE '%In Service%'
                                OR ""AssetStatusDesc"" LIKE '%In Use%'
                             ORDER BY ""AssetStatus_ID"" ASC
                             LIMIT 1),
                            ""AssetStatus_ID""
                        )
                    WHERE ""AssetRegisterItem_ID"" = @assetId",
                    new { assetId }, txn);
            }

            // Post all reversal GL lines to the outbox in one batch after the loop.
            // newReversalGuid is the shared MatchTranGuid for every reversal entry so a
            // single SELECT captures them all exactly once (avoids per-row duplication).
            if (outboxId != Guid.Empty)
            {
                await conn.ExecuteAsync(@"
                    INSERT INTO ""GL_Outbox_Lines"" (
                        ""OutboxId"", ""ProcessingMonth"", ""FinYear"", ""TransactionDetails"",
                        ""Debit"", ""Credit"", ""VATRate"", ""VATRateID"",
                        ""PlanProjectItemID"", ""SourceModuleId"", ""CapturerId""
                    )
                    SELECT
                        @outboxId, @processingMonth, @finYear,
                        SUBSTRING(COALESCE(""TransactionDetails"", ''), 1, 235),
                        ""Debit"", ""Credit"", 0, 0,
                        COALESCE(""PlanProjectItemID"", 0), 8, 1
                    FROM ""Asset_GeneralLedger""
                    WHERE ""MatchTranGuid"" = @newGuid",
                    new { outboxId, processingMonth = currentFinPeriod, finYear = currentFinYear, newGuid = newReversalGuid }, txn);
            }

            await conn.ExecuteAsync(@"
                UPDATE ""Asset_Reversal_Requests""
                SET ""Status"" = 'Approved', ""ApprovedBy"" = 1, ""ApprovedDate"" = NOW(),
                    ""ReversalGLGuid"" = @glGuid
                WHERE ""ReversalRequest_ID"" = @id",
                new { id, glGuid = newReversalGuid.ToString() }, txn);

            await txn.CommitAsync();
        }
        catch (Exception ex)
        {
            await txn.RollbackAsync();
            return StatusCode(500, new { error = "Reversal approval failed: " + ex.Message });
        }

        await _txnService.SyncGlOutboxToSqlServerIfNeededAsync(outboxId);

        // Sync workflow instance to 'approved'
        try
        {
            await conn.ExecuteAsync(@"
                UPDATE ""Asset_WorkflowInstances""
                SET ""status"" = 'approved', ""updated_at"" = NOW()
                WHERE ""entity_type"" = 'Reversal' AND ""entity_id"" = @entityId AND ""status"" = 'pending'",
                new { entityId = id.ToString() });
        }
        catch { }

        try
        {
            var yearForRebuild = string.IsNullOrWhiteSpace(pivotFinYear) ? currentFinYear : pivotFinYear;
            await _txnService.PopulateTransactionSummarySingle(assetId, yearForRebuild, 1);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[REVERSAL] ATS rebuild failed for asset {assetId}: {ex.Message}");
        }

        return Ok(new { success = true, reversalRequestId = id, message = "Reversal approved, GL entries posted, and ATS rebuilt" });
    }

    // ── POST /api/transaction-reversals/reject/{id} ───────────────────────
    [HttpPost("reject/{id:int}")]
    public async Task<IActionResult> Reject(int id, [FromBody] ReversalActionBody? body = null)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var tableExists = await conn.QuerySingleAsync<bool>(@"
            SELECT EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'Asset_Reversal_Requests'
            )");
        if (!tableExists) return StatusCode(500, new { error = "Reversals table does not exist" });

        var req = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT * FROM ""Asset_Reversal_Requests"" WHERE ""ReversalRequest_ID"" = @id", new { id });
        if (req == null) return NotFound(new { error = "Reversal request not found" });
        if ((string)req.Status != "Pending") return BadRequest(new { error = "Only pending reversals can be rejected" });

        await conn.ExecuteAsync(@"
            UPDATE ""Asset_Reversal_Requests""
            SET ""Status"" = 'Rejected', ""RejectedBy"" = 1, ""RejectedDate"" = NOW(), ""RejectionReason"" = @reason
            WHERE ""ReversalRequest_ID"" = @id",
            new { id, reason = body?.Reason ?? "" });

        // Sync workflow instance to 'rejected'
        try
        {
            await conn.ExecuteAsync(@"
                UPDATE ""Asset_WorkflowInstances""
                SET ""status"" = 'rejected', ""updated_at"" = NOW()
                WHERE ""entity_type"" = 'Reversal' AND ""entity_id"" = @entityId AND ""status"" = 'pending'",
                new { entityId = id.ToString() });
        }
        catch { }

        return Ok(new { success = true });
    }

    // ── POST /api/transaction-reversals/undo/{id} ─────────────────────────
    [HttpPost("undo/{id:int}")]
    public async Task<IActionResult> UndoReversal(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var req = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT * FROM ""Asset_Reversal_Requests"" WHERE ""ReversalRequest_ID"" = @id", new { id });
        if (req == null) return NotFound(new { error = "Reversal request not found" });
        if ((string)req.Status != "Approved") return BadRequest(new { error = "Only approved reversals can be undone" });

        int assetId = (int)req.AssetRegisterItem_ID;
        int pivotId = (int)req.PivotTransactionID;
        string finYear = (string)(req.FinancialYear ?? "");
        string? glGuidStr = req.ReversalGLGuid as string;

        await using var txn = await conn.BeginTransactionAsync();
        try
        {
            await conn.ExecuteAsync(@"
                UPDATE ""Asset_Register_Transactions""
                SET ""IsReversed"" = FALSE
                WHERE ""AssetRegisterItem_ID"" = @assetId
                  AND ""ID"" >= @pivotId
                  AND ""FinancialYear"" = @finYear
                  AND ""IsReversed"" = TRUE",
                new { assetId, pivotId, finYear }, txn);

            if (!string.IsNullOrWhiteSpace(glGuidStr) && Guid.TryParse(glGuidStr, out var reversalGuid))
            {
                await conn.ExecuteAsync(@"DELETE FROM ""Asset_GeneralLedger"" WHERE ""MatchTranGuid"" = @guid",
                    new { guid = reversalGuid }, txn);
                await conn.ExecuteAsync(@"DELETE FROM ""Led_GeneralLedger"" WHERE ""MatchTranGuid"" = @guid",
                    new { guid = reversalGuid }, txn);
            }

            await conn.ExecuteAsync(@"
                UPDATE ""Asset_Reversal_Requests""
                SET ""Status"" = 'Pending', ""ApprovedBy"" = NULL, ""ApprovedDate"" = NULL, ""ReversalGLGuid"" = NULL
                WHERE ""ReversalRequest_ID"" = @id", new { id }, txn);

            await txn.CommitAsync();
        }
        catch (Exception ex)
        {
            await txn.RollbackAsync();
            return StatusCode(500, new { error = "Undo failed: " + ex.Message });
        }

        try
        {
            await _txnService.PopulateTransactionSummarySingle(assetId, finYear, 1);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[REVERSAL UNDO] ATS rebuild failed for asset {assetId}: {ex.Message}");
        }

        return Ok(new { success = true });
    }
}

public class ReversalRequestBody
{
    public int AssetRegisterItemId { get; set; }
    public int PivotTransactionId { get; set; }
    public int FromTransactionId { get; set; }
    public int SubmittedBy { get; set; }
    public string ReversalReason { get; set; } = "";
    public string? Notes { get; set; }

    public int EffectivePivotId => PivotTransactionId > 0 ? PivotTransactionId : FromTransactionId;
}

public class ReversalActionBody
{
    public string? Reason { get; set; }
    public string? Comments { get; set; }
}
