using Microsoft.AspNetCore.Mvc;
using Dapper;
using AssetManagement.Data;
using ClosedXML.Excel;
using System.Text.Json;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/metadata-update")]
public class MetadataUpdateController : ControllerBase
{
    private readonly DbConnectionFactory _db;

    public MetadataUpdateController(DbConnectionFactory db)
    {
        _db = db;
    }

    // ── Field mapping: ExcelHeader → StagingColumn ──────────────────────────
    private static readonly (string Excel, string Staging, string? AriColumn, string Type)[] FieldMap =
    {
        ("Parent Asset ID",                     "ParentAssetID",                  "ParentAssetRegisterItem_ID", "text"),
        ("Municipal Asset ID",                  "MunicipalAssetID",               "MunicipalAssetID",           "text"),
        ("Main Asset ID",                       "MainAssetID",                    "MainAssetID",                "text"),
        ("Main Asset Description",              "MainAssetDescription",           "MainAssetDescription",       "text"),
        ("Description",                         "Description",                    "Description",                "text"),
        ("Old Barcode",                         "OldBarcode",                     "OldBarCode",                 "text"),
        ("Barcode",                             "Barcode",                        "Barcode",                    "text"),
        ("Image Ref",                           "ImageRef",                       "ImageRef",                   "text"),
        ("CIDMS Sub Component Type",            "CIDMSSubComponentType",          "CIDMSSubComponentTypeID",    "fk"),
        ("CIDMS Component Type",                "CIDMSComponentType",             "CIDMSComponentType",         "fk"),
        ("CIDMS Account Group",                 "CIDMSAccountGroup",              "CIDMSAccountingGroup",       "fk"),
        ("CIDMS Account Sub Group",             "CIDMSAccountSubGroup",           "CIDMSSubAccountingGroup",    "fk"),
        ("CIDMS Class",                         "CIDMSClass",                     "CIDMSAssetClass",            "fk"),
        ("CIDMS Group Type",                    "CIDMSGroupType",                 "CIDMSAssetGroupType",        "fk"),
        ("CIDMS Asset Type",                    "CIDMSAssetType",                 "CIDMSAssetType",             "fk"),
        ("Nature of Addition",                  "NatureOfAddition",               "NatureOfAddition",           "text"),
        ("Infrastructure/Non-Infrastructure",   "InfrastructureNonInfrastructure","InfrastructurOrNonInfrastructure","text"),
        ("Cash/Non-Cash Generating Unit",       "CashNonCashGeneratingUnit",      "CashOrNoncashgeneratingunit","text"),
        ("Financial Status",                    "FinancialStatus",                "Financial_Status_ID",        "fk"),
        ("Disposal Reason",                     "DisposalReason",                 "DisposalReason",             "text"),
        ("Verification Date",                   "VerificationDate",               "VerificationDate",           "date"),
        ("Verification Done By",                "VerificationDoneBy",             "VerificationDoneBy",         "text"),
        ("Year Constructed",                    "YearConstructed",                "YearConstructed",            "int"),
        ("Construction Material",               "ConstructionMaterial",           "ConstructionMaterial",       "text"),
        ("Forecast Replacement Year",           "ForecastReplacementYear",        "ForecastReplacementYear",    "int"),
        ("Asset Condition",                     "AssetCondition",                 "AssetCondition_ID",          "fk"),
        ("Insurance Cover",                     "InsuranceCover",                 "InsuranceCover",             "text"),
        ("Insurance Policy No",                 "InsurancePolicyNo",              "InsurancePolicyNo",          "text"),
        ("Warranty",                            "Warranty",                       "Warranty",                   "text"),
        ("Annualised Maintenance CRC",          "AnnualisedMaintenanceCRC",       "AnnualisedMaintenanceCRC",   "decimal"),
        ("Annual Maintenance Budget Need",      "AnnualMaintenanceBudgetNeed",    "AnnualMaintenanceBudgetNeed","decimal"),
        ("Unit of Measure",                     "UnitOfMeasure",                  "UoM",                        "fk"),
        ("Dimension 1",                         "Dim1",                           "Dim1",                       "decimal"),
        ("Dimension 2",                         "Dim2",                           "Dim2",                       "decimal"),
        ("Dimension 3",                         "Dim3",                           "Dim3",                       "decimal"),
        ("Dimension Quantity",                  "DimensionQuantity",              "DimensionQuantity",          "decimal"),
        ("Quantity",                            "Quantity",                       "Quantity",                   "decimal"),
        ("Diameter",                            "Diameter",                       "Diameter",                   "text"),
        ("Capacity",                            "Capacity",                       "Capacity",                   "text"),
        ("SG Key",                              "SGKey",                          "SGNumberChange_ID",          "text"),
        ("Deed Number",                         "DeedNumber",                     "DeedNumber",                 "text"),
        ("ERF/Farm Number",                     "ErfFarmNumber",                  "ErfNumber",                  "text"),
        ("ERF Size (m2)",                       "ErfSizeM2",                      "ErfSizeM2",                  "decimal"),
        ("Portion Number",                      "PortionNumber",                  "PortionNumber",              "text"),
        ("Unit Number",                         "UnitNumber",                     "UnitNumber",                 "text"),
        ("Registration Number",                 "RegistrationNumber",             "RegistrationNumber",         "text"),
        ("Serial Number",                       "SerialNumber",                   "SerialNumber",               "text"),
        ("Custodian Name",                      "CustodianName",                  "Custodian_ID",               "fk-emp"),
        ("Custodian ID Number",                 "CustodianIDNumber",              "CustodianIdNumber",          "text"),
        ("Municipal Services",                  "MunicipalServices",              "BasicMunicipalityService",   "fk"),
        ("Criticality Grade",                   "CriticalityGrade",               "CriticalityGrade",           "fk"),
        ("Performance Grade",                   "PerformanceGrade",               "PerformanceGrade",           "fk"),
        ("Utilisation Grade",                   "UtilisationGrade",               "UtilisationGrade",           "fk"),
        ("Health Grade",                        "HealthGrade",                    "InfrastructureHealthGrade",  "fk"),
        ("Consequence of Failure",              "ConsequenceOfFailure",           "ConsequenceOfFailure",       "text"),
        ("Risk",                                "Risk",                           "Risk",                       "text"),
        ("Asset Ownership",                     "AssetOwnership",                 "AssetOwnershipName",         "text"),
        ("Department",                          "Department",                     "Department",                 "fk"),
        ("Division",                            "Division",                       "DivisionID",                 "fk"),
        ("Town",                                "Town",                           "Town_ID",                    "fk"),
        ("Street Address",                      "StreetAddress",                  "StreetAddress",              "text"),
        ("Building",                            "Building",                       "Building_ID",                "fk"),
        ("Ward",                                "Ward",                           "Ward_ID",                    "fk"),
        ("Zoning",                              "Zoning",                         "Zoning_ID",                  "fk"),
        ("Floor",                               "Floor",                          "FloorID",                    "fk"),
        ("Room",                                "Room",                           "Room_ID",                    "fk"),
        ("Suburb",                              "Suburb",                         "SuburbID",                   "fk"),
        ("WKT",                                 "WKT",                            "WellKnownTextWKT",           "text"),
        ("Latitude",                            "Latitude",                       "latitude",                   "text"),
        ("Longitude",                           "Longitude",                      "longitude",                  "text"),
        ("Reason for Asset Adjustment",         "ReasonForAssetAdjustment",       "ReasonForChange",            "text"),
        ("Donor ID/Registration/Parastatal Code","DonorID",                       "Donor_ID",                   "text"),
        ("Donor Name/Company/Parastatal",       "DonorName",                      "Donor_Name",                 "text"),
        ("Date Donated",                        "DateDonated",                    "Date_Donated",               "date"),
        ("RUL Change Reason",                   "RULChangeReason",                null,                         "text"),
        ("Make",                                "Make",                           "Make",                       "text"),
        ("Model",                               "Model",                          "Model",                      "text"),
        ("Custom 1",                            "Custom1",                        "Custom_1",                   "text"),
        ("Custom 2",                            "Custom2",                        "Custom_2",                   "text"),
        ("Custom 3",                            "Custom3",                        "Custom_3",                   "text"),
        ("Custom 4",                            "Custom4",                        "Custom_4",                   "text"),
        ("Custom 5",                            "Custom5",                        "Custom_5",                   "text"),
        ("Custom 6",                            "Custom6",                        "Custom_6",                   "text"),
        ("Custom 7",                            "Custom7",                        "Custom_7",                   "text"),
        ("Custom 8",                            "Custom8",                        "Custom_8",                   "text"),
        ("Custom 9",                            "Custom9",                        "Custom_9",                   "text"),
    };

    private static Dictionary<string, T> ToDict<T>(IEnumerable<dynamic> rows, Func<dynamic, string> keyFn, Func<dynamic, T> valFn)
    {
        var d = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            var k = keyFn(r);
            if (!string.IsNullOrWhiteSpace(k) && !d.ContainsKey(k))
                d[k] = valFn(r);
        }
        return d;
    }

    // ── GET /api/metadata-update/template ───────────────────────────────────
    [HttpGet("template")]
    public async Task<IActionResult> DownloadTemplate()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var assets = (await conn.QueryAsync(@"SELECT * FROM ""Asset_Register_Items"" ORDER BY ""AssetRegisterItem_ID""")).ToList();
        var lkp = await LoadLookups(conn);

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Asset Metadata Update");
        ws.Cell(1, 1).Value = "Update Date";
        ws.Cell(1, 2).Value = "Asset Register Item ID";
        for (int i = 0; i < FieldMap.Length; i++)
            ws.Cell(1, i + 3).Value = FieldMap[i].Excel;
        var hdrRange = ws.Range(1, 1, 1, FieldMap.Length + 2);
        hdrRange.Style.Font.Bold = true;
        hdrRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e3a5f");
        hdrRange.Style.Font.FontColor = XLColor.White;

        int rowN = 2;
        foreach (var asset in assets)
        {
            var ariDict = (IDictionary<string, object>)asset;
            ws.Cell(rowN, 1).Value = "";
            ws.Cell(rowN, 2).Value = (int)asset.AssetRegisterItem_ID;
            for (int i = 0; i < FieldMap.Length; i++)
            {
                var (_, _, ariCol, _) = FieldMap[i];
                ws.Cell(rowN, i + 3).Value = ariCol != null ? (GetAriDisplayValue(ariCol, ariDict, lkp) ?? "") : "";
            }
            rowN++;
        }

        AddLookupDropdowns(wb, ws, lkp, rowN - 1);
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Asset_Metadata_Update_Template.xlsx");
    }

    // ── POST /api/metadata-update/upload ────────────────────────────────────
    [HttpPost("upload")]
    [RequestSizeLimit(50_000_000)]
    public async Task<IActionResult> Upload(IFormFile file)
    {
        if (file == null || file.Length == 0) return BadRequest(new { error = "No file uploaded" });
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext != ".xlsx" && ext != ".xls") return BadRequest(new { error = "Only .xlsx/.xls files are supported" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var jobId = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Asset_MetadataUpdateJob"" (""Filename"", ""Status"")
            VALUES (@fn, 'Processing') RETURNING ""ID""", new { fn = file.FileName });

        // Parse Excel
        List<Dictionary<string, string>> rows;
        try
        {
            rows = ParseExcel(file);
        }
        catch (Exception ex)
        {
            await conn.ExecuteAsync(@"UPDATE ""Asset_MetadataUpdateJob"" SET ""Status""='Error' WHERE ""ID""=@id", new { id = jobId });
            return BadRequest(new { error = "Error reading file: " + ex.Message });
        }

        if (rows.Count == 0)
        {
            await conn.ExecuteAsync(@"UPDATE ""Asset_MetadataUpdateJob"" SET ""Status""='Empty',""TotalRows""=0 WHERE ""ID""=@id", new { id = jobId });
            return Ok(new { jobId, status = "empty", totalRows = 0 });
        }

        // Load all FK lookups in one pass
        var lkp = await LoadLookups(conn);

        // Load existing asset IDs for validation
        var existingAssetIds = new HashSet<int>(
            await conn.QueryAsync<int>(@"SELECT ""AssetRegisterItem_ID"" FROM ""Asset_Register_Items"""));

        int totalRows = rows.Count, validRows = 0, invalidRows = 0;
        await using var txn = await conn.BeginTransactionAsync();

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var rowNum = i + 2;
            var errors = new Dictionary<string, string>();

            // Validate AssetRegisterItem_ID
            var assetIdStr = row.TryGetValue("Asset Register Item ID", out var aid) ? aid?.Trim() : "";
            if (string.IsNullOrWhiteSpace(assetIdStr))
            {
                errors["AssetRegisterItem_ID"] = "Asset Register Item ID is required";
            }
            else if (!int.TryParse(assetIdStr, out var assetId) || !existingAssetIds.Contains(assetId))
            {
                errors["AssetRegisterItem_ID"] = $"Asset Register Item ID '{assetIdStr}' not found";
            }

            // Validate UpdateDate (required and must be a valid date)
            var updateDateStr = row.TryGetValue("Update Date", out var ud) ? ud?.Trim() : "";
            if (string.IsNullOrWhiteSpace(updateDateStr))
            {
                errors["UpdateDate"] = "Update Date is required";
            }
            else if (!DateTime.TryParse(updateDateStr, out _))
            {
                errors["UpdateDate"] = $"'{updateDateStr}' is not a valid date for Update Date";
            }

            // Per-field validation
            foreach (var (excel, staging, ariCol, type) in FieldMap)
            {
                if (!row.TryGetValue(excel, out var rawVal) || string.IsNullOrWhiteSpace(rawVal)) continue;
                rawVal = rawVal.Trim();

                switch (type)
                {
                    case "fk":
                        if (ariCol != null && !ResolveFk(ariCol, rawVal, lkp, out _))
                            errors[staging] = $"'{rawVal}' not found in {excel} lookup";
                        break;
                    case "fk-emp":
                        if (!lkp.Employees.ContainsKey(rawVal))
                            errors[staging] = $"Custodian '{rawVal}' not found";
                        break;
                    case "date":
                        if (!DateTime.TryParse(rawVal, out _))
                            errors[staging] = $"'{rawVal}' is not a valid date";
                        break;
                    case "decimal":
                        if (!decimal.TryParse(rawVal, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out _))
                            errors[staging] = $"'{rawVal}' is not a valid number";
                        break;
                    case "int":
                        if (!int.TryParse(rawVal, out _))
                            errors[staging] = $"'{rawVal}' is not a valid integer";
                        break;
                }
            }

            var isValid = errors.Count == 0 ? (short)1 : (short)0;
            if (isValid == 1) validRows++; else invalidRows++;

            var parms = new DynamicParameters();
            parms.Add("JobID", jobId);
            parms.Add("RowNumber", rowNum);
            parms.Add("AssetRegisterItem_ID", assetIdStr);
            parms.Add("UpdateDate", updateDateStr);
            parms.Add("IsValid", isValid);
            parms.Add("ValidationErrors", errors.Count > 0 ? JsonSerializer.Serialize(errors) : null);

            foreach (var (_, staging, _, _) in FieldMap)
            {
                var excel2 = FieldMap.First(f => f.Staging == staging).Excel;
                parms.Add(staging, row.TryGetValue(excel2, out var fv) && !string.IsNullOrWhiteSpace(fv) ? fv.Trim() : null);
            }

            var cols = new List<string> { @"""JobID""", @"""RowNumber""", @"""AssetRegisterItem_ID""", @"""UpdateDate""", @"""IsValid""", @"""ValidationErrors""" };
            var vals = new List<string> { "@JobID", "@RowNumber", "@AssetRegisterItem_ID", "@UpdateDate", "@IsValid", "@ValidationErrors" };
            foreach (var (_, staging, _, _) in FieldMap)
            {
                cols.Add(@"""" + staging + @"""");
                vals.Add("@" + staging);
            }

            var sql = $"INSERT INTO \"Asset_MetadataUpdateStaging\" ({string.Join(",", cols)}) VALUES ({string.Join(",", vals)})";
            await conn.ExecuteAsync(sql, parms, txn);
        }

        await conn.ExecuteAsync(@"
            UPDATE ""Asset_MetadataUpdateJob""
            SET ""Status""=@s, ""TotalRows""=@t, ""ValidRows""=@v, ""InvalidRows""=@inv
            WHERE ""ID""=@id",
            new { s = invalidRows > 0 ? "Invalid" : "Valid", t = totalRows, v = validRows, inv = invalidRows, id = jobId }, txn);

        await txn.CommitAsync();
        return Ok(new { jobId, status = invalidRows > 0 ? "invalid" : "valid", totalRows, validRows, invalidRows });
    }

    // ── GET /api/metadata-update/jobs ───────────────────────────────────────
    [HttpGet("jobs")]
    public async Task<IActionResult> GetJobs()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var jobs = await conn.QueryAsync(@"
            SELECT ""ID"", ""Filename"", ""Status"", ""DateCreated"", ""ApprovedDate"", ""TotalRows"", ""ValidRows"", ""InvalidRows""
            FROM ""Asset_MetadataUpdateJob""
            ORDER BY ""DateCreated"" DESC");
        return Ok(jobs.Select(j => new {
            id          = (int)j.ID,
            filename    = (string)j.Filename,
            status      = (string)j.Status,
            dateCreated = (DateTime?)j.DateCreated,
            approvedDate= (DateTime?)j.ApprovedDate,
            totalRows   = (int?)j.TotalRows,
            validRows   = (int?)j.ValidRows,
            invalidRows = (int?)j.InvalidRows
        }));
    }

    // ── GET /api/metadata-update/jobs/{id} ──────────────────────────────────
    [HttpGet("jobs/{id:int}")]
    public async Task<IActionResult> GetJob(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var j = await conn.QueryFirstOrDefaultAsync(@"
            SELECT ""ID"", ""Filename"", ""Status"", ""DateCreated"", ""ApprovedDate"", ""TotalRows"", ""ValidRows"", ""InvalidRows""
            FROM ""Asset_MetadataUpdateJob"" WHERE ""ID""=@id", new { id });
        if (j == null) return NotFound();

        var stagingRaw = await conn.QueryAsync(@"
            SELECT ""ID"", ""RowNumber"", ""AssetRegisterItem_ID"", ""UpdateDate"", ""IsValid"", ""ValidationErrors"", ""IsApproved""
            FROM ""Asset_MetadataUpdateStaging"" WHERE ""JobID""=@id ORDER BY ""RowNumber""", new { id });

        var job = new {
            id          = (int)j.ID,
            filename    = (string)j.Filename,
            status      = (string)j.Status,
            dateCreated = (DateTime?)j.DateCreated,
            approvedDate= (DateTime?)j.ApprovedDate,
            totalRows   = (int?)j.TotalRows,
            validRows   = (int?)j.ValidRows,
            invalidRows = (int?)j.InvalidRows
        };
        var staging = stagingRaw.Select(s => new {
            id                   = (int)s.ID,
            rowNumber            = (int?)s.RowNumber,
            assetRegisterItem_ID = (string?)s.AssetRegisterItem_ID,
            updateDate           = (string?)s.UpdateDate,
            isValid              = (short?)s.IsValid,
            validationErrors     = (string?)s.ValidationErrors,
            isApproved           = (short?)s.IsApproved
        });
        return Ok(new { job, staging });
    }

    // ── GET /api/metadata-update/jobs/{id}/staging ──────────────────────────
    [HttpGet("jobs/{id:int}/staging")]
    public async Task<IActionResult> GetStaging(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var staging = await conn.QueryAsync(@"SELECT * FROM ""Asset_MetadataUpdateStaging"" WHERE ""JobID""=@id ORDER BY ""RowNumber""", new { id });
        return Ok(staging);
    }

    // ── GET /api/metadata-update/jobs/{id}/diff ─────────────────────────────
    [HttpGet("jobs/{id:int}/diff")]
    public async Task<IActionResult> GetDiff(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var stagingRows = (await conn.QueryAsync(@"
            SELECT * FROM ""Asset_MetadataUpdateStaging""
            WHERE ""JobID""=@id AND ""IsValid""=1
            ORDER BY ""RowNumber""", new { id })).ToList();

        if (!stagingRows.Any()) return Ok(new List<object>());

        var assetIds = stagingRows.Select(r => (int)int.Parse(r.AssetRegisterItem_ID?.ToString() ?? "0")).Distinct().ToList();

        // Fetch current ARI values for all assets in one query
        var ariRows = (await conn.QueryAsync($@"
            SELECT * FROM ""Asset_Register_Items""
            WHERE ""AssetRegisterItem_ID"" = ANY(@ids)",
            new { ids = assetIds.ToArray() })).ToDictionary(r => (int)r.AssetRegisterItem_ID);

        var lkp = await LoadLookups(conn);
        var result = new List<object>();

        foreach (var sRow in stagingRows)
        {
            var sDict = (IDictionary<string, object>)sRow;
            if (!int.TryParse(sRow.AssetRegisterItem_ID?.ToString(), out int assetId)) continue;
            if (!ariRows.TryGetValue(assetId, out var ari)) continue;
            var ariDict = (IDictionary<string, object>)ari;

            var changes = new List<object>();
            foreach (var (excel, staging, ariCol, type) in FieldMap)
            {
                if (ariCol == null) continue;
                var stagingVal = sDict.TryGetValue(staging, out var sv) ? sv?.ToString() : null;
                if (string.IsNullOrWhiteSpace(stagingVal)) continue;

                var currentRaw = GetAriDisplayValue(ariCol, ariDict, lkp);
                var newDisplay = stagingVal.Trim();

                if (!string.Equals(currentRaw, newDisplay, StringComparison.OrdinalIgnoreCase))
                {
                    changes.Add(new { field = excel, stagingColumn = staging, ariColumn = ariCol, oldValue = currentRaw, newValue = newDisplay });
                }
            }

            if (changes.Any())
                result.Add(new { assetId, rowNumber = sRow.RowNumber, description = GetAriString("Description", ariDict), changes });
        }

        return Ok(result);
    }

    // ── POST /api/metadata-update/jobs/{id}/approve ─────────────────────────
    [HttpPost("jobs/{id:int}/approve")]
    public async Task<IActionResult> Approve(int id, [FromBody] ApproveRequest? req)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var job = await conn.QueryFirstOrDefaultAsync(@"
            SELECT ""ID"", ""Status"" FROM ""Asset_MetadataUpdateJob"" WHERE ""ID""=@id", new { id });
        if (job == null) return NotFound();
        if (job.Status == "Approved") return BadRequest(new { error = "Job is already approved" });

        var stagingRows = (await conn.QueryAsync(@"
            SELECT * FROM ""Asset_MetadataUpdateStaging""
            WHERE ""JobID""=@id AND ""IsValid""=1
            ORDER BY ""RowNumber""", new { id })).ToList();

        if (!stagingRows.Any()) return BadRequest(new { error = "No valid rows to approve" });

        var lkp = await LoadLookups(conn);
        await using var txn = await conn.BeginTransactionAsync();

        int userId = req?.UserId ?? 1;
        int applied = 0;
        int auditRows = 0;

        foreach (var sRow in stagingRows)
        {
            var sDict = (IDictionary<string, object>)sRow;
            if (!int.TryParse(sRow.AssetRegisterItem_ID?.ToString(), out int assetId)) continue;

            var ari = await conn.QueryFirstOrDefaultAsync(@"
                SELECT * FROM ""Asset_Register_Items"" WHERE ""AssetRegisterItem_ID""=@id",
                new { id = assetId }, txn);
            if (ari == null) continue;
            var ariDict = (IDictionary<string, object>)ari;

            var setClauses = new List<string>();
            var updateParms = new DynamicParameters();
            updateParms.Add("assetId", assetId);

            foreach (var (excel, staging, ariCol, type) in FieldMap)
            {
                if (ariCol == null) continue;
                var stagingVal = sDict.TryGetValue(staging, out var sv) ? sv?.ToString() : null;
                if (string.IsNullOrWhiteSpace(stagingVal)) continue;
                stagingVal = stagingVal.Trim();

                var (ariValue, ariDisplay) = ResolveAriValue(ariCol, stagingVal, type, lkp);
                if (ariValue == null) continue;

                var currentRaw = GetAriDisplayValue(ariCol, ariDict, lkp);
                if (!string.Equals(currentRaw, stagingVal, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(currentRaw, ariDisplay, StringComparison.OrdinalIgnoreCase))
                {
                    await conn.ExecuteAsync(@"
                        INSERT INTO ""Asset_MetadataUpdateAuditTrail"" (""JobID"",""AssetRegisterItem_ID"",""FieldName"",""OldValue"",""NewValue"",""ChangedByID"")
                        VALUES (@jobId, @assetId, @field, @oldVal, @newVal, @userId)",
                        new { jobId = id, assetId, field = excel, oldVal = currentRaw, newVal = ariDisplay ?? stagingVal, userId }, txn);
                    auditRows++;
                }

                var paramKey = "p_" + ariCol.Replace("_", "").Replace(" ", "");
                setClauses.Add($@"""{ariCol}""=@{paramKey}");
                updateParms.Add(paramKey, ariValue);

                // For Suburb and Street: also update the text column
                if (ariCol == "SuburbID" && int.TryParse(ariValue?.ToString(), out var suburbIdVal))
                {
                    setClauses.Add(@"""Suburb""=@p_SuburbText");
                    updateParms.Add("p_SuburbText", stagingVal);
                }
                if (ariCol == "Street_ID" || ariCol == "StreetAddress")
                {
                    // StreetAddress is handled as text directly
                }
            }

            if (setClauses.Any())
            {
                var updateSql = $@"UPDATE ""Asset_Register_Items"" SET {string.Join(",", setClauses)}, ""DateModified""=NOW() WHERE ""AssetRegisterItem_ID""=@assetId";
                await conn.ExecuteAsync(updateSql, updateParms, txn);
                applied++;
            }

            await conn.ExecuteAsync(@"UPDATE ""Asset_MetadataUpdateStaging"" SET ""IsApproved""=1 WHERE ""ID""=@sid",
                new { sid = (int)sRow.ID }, txn);
        }

        await conn.ExecuteAsync(@"
            UPDATE ""Asset_MetadataUpdateJob""
            SET ""Status""='Approved', ""ApprovedByID""=@uid, ""ApprovedDate""=NOW()
            WHERE ""ID""=@id",
            new { uid = userId, id }, txn);

        await txn.CommitAsync();
        return Ok(new { applied, auditRows });
    }

    // ── DELETE /api/metadata-update/jobs/{id} ───────────────────────────────
    [HttpDelete("jobs/{id:int}")]
    public async Task<IActionResult> DeleteJob(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var job = await conn.QueryFirstOrDefaultAsync(@"SELECT ""Status"" FROM ""Asset_MetadataUpdateJob"" WHERE ""ID""=@id", new { id });
        if (job == null) return NotFound();
        if (job.Status == "Approved") return BadRequest(new { error = "Cannot delete an approved job" });
        await conn.ExecuteAsync(@"DELETE FROM ""Asset_MetadataUpdateJob"" WHERE ""ID""=@id", new { id });
        return Ok();
    }

    // ── GET /api/metadata-update/jobs/{id}/export ───────────────────────────
    [HttpGet("jobs/{id:int}/export")]
    public async Task<IActionResult> Export(int id, [FromQuery] string format = "xlsx")
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var stagingRows = (await conn.QueryAsync(@"
            SELECT * FROM ""Asset_MetadataUpdateStaging""
            WHERE ""JobID""=@id AND ""IsValid""=1
            ORDER BY ""RowNumber""", new { id })).ToList();

        var assetIds = stagingRows
            .Select(r => { int.TryParse(r.AssetRegisterItem_ID?.ToString(), out int n); return n; })
            .Where(n => n > 0).Distinct().ToList();

        var ariRows = (await conn.QueryAsync($@"
            SELECT * FROM ""Asset_Register_Items"" WHERE ""AssetRegisterItem_ID"" = ANY(@ids)",
            new { ids = assetIds.ToArray() })).ToDictionary(r => (int)r.AssetRegisterItem_ID);

        var lkp = await LoadLookups(conn);

        // Build diff rows
        var diffRows = new List<(int AssetId, string Description, string Field, string OldValue, string NewValue)>();
        foreach (var sRow in stagingRows)
        {
            var sDict = (IDictionary<string, object>)sRow;
            if (!int.TryParse(sRow.AssetRegisterItem_ID?.ToString(), out int assetId)) continue;
            if (!ariRows.TryGetValue(assetId, out var ari)) continue;
            var ariDict = (IDictionary<string, object>)ari;
            var desc = GetAriString("Description", ariDict);

            foreach (var (excel, staging, ariCol, type) in FieldMap)
            {
                if (ariCol == null) continue;
                var stagingVal = sDict.TryGetValue(staging, out var sv) ? sv?.ToString() : null;
                if (string.IsNullOrWhiteSpace(stagingVal)) continue;
                var oldVal = GetAriDisplayValue(ariCol, ariDict, lkp);
                if (!string.Equals(oldVal, stagingVal.Trim(), StringComparison.OrdinalIgnoreCase))
                    diffRows.Add((assetId, desc ?? "", excel, oldVal, stagingVal.Trim()));
            }
        }

        if (format.Equals("csv", StringComparison.OrdinalIgnoreCase))
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Asset ID,Asset Description,Field,Current Value,New Value");
            foreach (var (assetId, desc, field, oldVal, newVal) in diffRows)
                sb.AppendLine($"{assetId},\"{desc?.Replace("\"", "\"\"")}\",\"{field}\",\"{oldVal?.Replace("\"", "\"\"")}\",\"{newVal?.Replace("\"", "\"\"")}\"");
            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"metadata_update_{id}_diff.csv");
        }

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Before-After");
        ws.Cell(1, 1).Value = "Asset ID"; ws.Cell(1, 2).Value = "Asset Description";
        ws.Cell(1, 3).Value = "Field"; ws.Cell(1, 4).Value = "Current Value"; ws.Cell(1, 5).Value = "New Value";
        ws.Range(1, 1, 1, 5).Style.Font.Bold = true;
        ws.Range(1, 1, 1, 5).Style.Fill.BackgroundColor = XLColor.FromHtml("#1e3a5f");
        ws.Range(1, 1, 1, 5).Style.Font.FontColor = XLColor.White;
        int rowN = 2;
        foreach (var (assetId, desc, field, oldVal, newVal) in diffRows)
        {
            ws.Cell(rowN, 1).Value = assetId;
            ws.Cell(rowN, 2).Value = desc ?? "";
            ws.Cell(rowN, 3).Value = field;
            ws.Cell(rowN, 4).Value = oldVal ?? "";
            ws.Cell(rowN, 5).Value = newVal;
            rowN++;
        }
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"metadata_update_{id}_diff.xlsx");
    }

    [HttpGet("jobs/{id:int}/export/excel")]
    public Task<IActionResult> ExportExcel(int id) => Export(id, "xlsx");

    [HttpGet("jobs/{id:int}/export/csv")]
    public Task<IActionResult> ExportCsv(int id) => Export(id, "csv");

    // ── GET /api/metadata-update/jobs/{id}/audit ────────────────────────────
    [HttpGet("jobs/{id:int}/audit")]
    public async Task<IActionResult> GetAudit(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var rows = await conn.QueryAsync(@"
            SELECT a.*, r.""Description"" AS ""AssetDescription""
            FROM ""Asset_MetadataUpdateAuditTrail"" a
            LEFT JOIN ""Asset_Register_Items"" r ON r.""AssetRegisterItem_ID"" = a.""AssetRegisterItem_ID""
            WHERE a.""JobID""=@id ORDER BY a.""AssetRegisterItem_ID"", a.""FieldName""", new { id });
        return Ok(rows);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private List<Dictionary<string, string>> ParseExcel(IFormFile file)
    {
        var rows = new List<Dictionary<string, string>>();
        using var stream = file.OpenReadStream();
        using var wb = new XLWorkbook(stream);
        var ws = wb.Worksheets.First();
        var headers = new Dictionary<int, string>();
        var lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
        for (int c = 1; c <= lastCol; c++)
        {
            var h = ws.Cell(1, c).GetString().Trim();
            if (!string.IsNullOrWhiteSpace(h)) headers[c] = h;
        }
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool hasData = false;
            foreach (var (col, hdr) in headers)
            {
                var cell = ws.Cell(r, col);
                string val;
                if (cell.DataType == XLDataType.Number) val = cell.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture);
                else val = cell.GetString().Trim();
                row[hdr] = val;
                if (!string.IsNullOrWhiteSpace(val)) hasData = true;
            }
            if (hasData) rows.Add(row);
        }
        return rows;
    }

    private record Lookups(
        Dictionary<string, int> FinancialStatuses,
        Dictionary<string, int> AssetConditions,
        Dictionary<string, int> Uom,
        Dictionary<string, int> Departments,
        Dictionary<string, int> Divisions,
        Dictionary<string, int> Towns,
        Dictionary<string, int> Buildings,
        Dictionary<string, int> Wards,
        Dictionary<string, int> Zones,
        Dictionary<string, int> Floors,
        Dictionary<string, int> Rooms,
        Dictionary<string, int> Suburbs,
        Dictionary<string, int> CidmsAccountingGroups,
        Dictionary<string, int> CidmsSubGroups,
        Dictionary<string, int> CidmsClasses,
        Dictionary<string, int> CidmsGroupTypes,
        Dictionary<string, int> CidmsAssetTypes,
        Dictionary<string, int> CidmsComponentTypes,
        Dictionary<string, int> CidmsSubComponentTypes,
        Dictionary<string, int> MunicipalServices,
        Dictionary<string, int> CriticalityGrades,
        Dictionary<string, int> PerformanceGrades,
        Dictionary<string, int> UtilisationGrades,
        Dictionary<string, int> HealthGrades,
        Dictionary<string, int> Employees,
        Dictionary<int, string> FinancialStatusById,
        Dictionary<int, string> AssetConditionById,
        Dictionary<int, string> UomById,
        Dictionary<int, string> DepartmentById,
        Dictionary<int, string> DivisionById,
        Dictionary<int, string> TownById,
        Dictionary<int, string> BuildingById,
        Dictionary<int, string> WardById,
        Dictionary<int, string> ZoneById,
        Dictionary<int, string> FloorById,
        Dictionary<int, string> RoomById,
        Dictionary<int, string> SuburbById,
        Dictionary<int, string> CidmsAccountingGroupById,
        Dictionary<int, string> CidmsSubGroupById,
        Dictionary<int, string> CidmsClassById,
        Dictionary<int, string> CidmsGroupTypeById,
        Dictionary<int, string> CidmsAssetTypeById,
        Dictionary<int, string> CidmsComponentTypeById,
        Dictionary<int, string> CidmsSubComponentTypeById,
        Dictionary<int, string> MunicipalServicesById,
        Dictionary<int, string> CriticalityGradeById,
        Dictionary<int, string> PerformanceGradeById,
        Dictionary<int, string> UtilisationGradeById,
        Dictionary<int, string> HealthGradeById,
        Dictionary<int, string> EmployeeById
    );

    private static Dictionary<string, int> D(IEnumerable<dynamic> rows, string descCol, string idCol)
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (IDictionary<string, object> r in rows)
        {
            var k = r.TryGetValue(descCol, out var kv) ? kv?.ToString() : null;
            if (string.IsNullOrWhiteSpace(k)) continue;
            if (r.TryGetValue(idCol, out var iv) && iv != null && int.TryParse(iv.ToString(), out var idv))
                d.TryAdd(k, idv);
        }
        return d;
    }

    private static Dictionary<int, string> Inv(Dictionary<string, int> src)
        => src.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);

    private static void AddLookupDropdowns(XLWorkbook wb, IXLWorksheet dataSheet, Lookups lkp, int lastDataRow)
    {
        var lookupSets = new (string Header, Dictionary<string, int> Values)[]
        {
            ("Financial Status", lkp.FinancialStatuses),
            ("Asset Condition", lkp.AssetConditions),
            ("Unit of Measure", lkp.Uom),
            ("Custodian Name", lkp.Employees),
            ("Municipal Services", lkp.MunicipalServices),
            ("Criticality Grade", lkp.CriticalityGrades),
            ("Performance Grade", lkp.PerformanceGrades),
            ("Utilisation Grade", lkp.UtilisationGrades),
            ("Health Grade", lkp.HealthGrades),
            ("Department", lkp.Departments),
            ("Division", lkp.Divisions),
            ("Town", lkp.Towns),
            ("Building", lkp.Buildings),
            ("Ward", lkp.Wards),
            ("Floor", lkp.Floors),
            ("Room", lkp.Rooms),
            ("Suburb", lkp.Suburbs),
            ("CIDMS Account Group", lkp.CidmsAccountingGroups),
            ("CIDMS Account Sub Group", lkp.CidmsSubGroups),
            ("CIDMS Class", lkp.CidmsClasses),
            ("CIDMS Group Type", lkp.CidmsGroupTypes),
            ("CIDMS Asset Type", lkp.CidmsAssetTypes),
            ("CIDMS Component Type", lkp.CidmsComponentTypes),
            ("CIDMS Sub Component Type", lkp.CidmsSubComponentTypes)
        };

        var lookupSheet = wb.Worksheets.Add("Lookup Values");
        lookupSheet.SheetView.FreezeRows(1);

        for (var i = 0; i < lookupSets.Length; i++)
        {
            var (header, values) = lookupSets[i];
            var column = i + 1;
            lookupSheet.Cell(1, column).Value = header;

            var options = values.Keys
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (var row = 0; row < options.Count; row++)
                lookupSheet.Cell(row + 2, column).Value = options[row];

            if (options.Count == 0 || lastDataRow < 2) continue;

            var fieldIndex = Array.FindIndex(FieldMap, field => field.Excel == header);
            if (fieldIndex < 0) continue;

            var definedName = $"MetadataLookup{i + 1}";
            wb.DefinedNames.Add(definedName, lookupSheet.Range(2, column, options.Count + 1, column));

            var validation = dataSheet.Range(2, fieldIndex + 3, lastDataRow, fieldIndex + 3).CreateDataValidation();
            validation.List(definedName, true);
            validation.IgnoreBlanks = true;
            validation.ShowErrorMessage = true;
            validation.ErrorTitle = "Select a valid value";
            validation.ErrorMessage = $"Choose a value from the {header} dropdown.";
        }

        var headerRange = lookupSheet.Range(1, 1, 1, lookupSets.Length);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#e2e8f0");
        lookupSheet.Columns().AdjustToContents();
    }

    private async Task<Lookups> LoadLookups(System.Data.Common.DbConnection conn)
    {
        var fs     = D(await conn.QueryAsync(@"SELECT ""FinancialStatusDesc"" AS ""Description"", ""FinStatusID"" AS ""ID"" FROM ""AssetConfig_FinancialStatus"" WHERE ""Enabled""=1"), "Description", "ID");
        var ac     = D(await conn.QueryAsync(@"SELECT ""Description"", ""Asset_Condition_ID"" FROM ""Const_Asset_Condition"" WHERE ""Enabled""=1"), "Description", "Asset_Condition_ID");
        var uom    = D(await conn.QueryAsync(@"SELECT ""UnitOfIssueDesc"" AS ""Description"", ""UnitOfIssue_ID"" AS ""ID"" FROM ""Const_UnitOfIssue"" WHERE ""Enabled""=1"), "Description", "ID");
        var dept   = D(await conn.QueryAsync(@"SELECT ""DepartmentDesc"", ""Department_ID"" FROM ""Const_Department"" WHERE ""Enabled""=1"), "DepartmentDesc", "Department_ID");
        var div    = D(await conn.QueryAsync(@"SELECT ""DivisionDesc"", ""Division_ID"" FROM ""Const_Division"" WHERE ""Enabled""=1"), "DivisionDesc", "Division_ID");
        var towns  = D(await conn.QueryAsync(@"SELECT ""Town"" AS ""Description"", ""Town_ID"" AS ""ID"" FROM ""Const_Town"" WHERE ""Enabled""=1"), "Description", "ID");
        var bldgs  = D(await conn.QueryAsync(@"SELECT ""BuildingDesc"", ""Building_ID"" FROM ""Const_Building"" WHERE ""Enabled""=1"), "BuildingDesc", "Building_ID");
        var wards  = D(await conn.QueryAsync(@"SELECT ""WardDescription"" AS ""Description"", ""Ward_Id"" AS ""ID"" FROM ""Const_Ward"" WHERE ""Enabled""=1"), "Description", "ID");
        // No Const_Zoning lookup table exists in the canonical asset schema.
        // Keep numeric Zoning_ID values in the template rather than failing the whole download.
        var zones  = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var floors = D(await conn.QueryAsync(@"SELECT ""FloorDesc"", ""Floor_ID"" FROM ""Const_Floor"" WHERE ""Enabled""=1"), "FloorDesc", "Floor_ID");
        var rooms  = D(await conn.QueryAsync(@"SELECT ""RoomDesc"", ""Room_ID"" FROM ""Const_Room"" WHERE ""Enabled""=1"), "RoomDesc", "Room_ID");
        var subbs  = D(await conn.QueryAsync(@"SELECT ""SuburbName"" AS ""Description"", ""Suburb_ID"" AS ""ID"" FROM ""Const_Suburb"" WHERE ""Enabled""=1"), "Description", "ID");
        var cag    = D(await conn.QueryAsync(@"SELECT ""AssetAccountGroupDesc"" AS ""Description"", ""AssetAccountGroupID"" AS ""ID"" FROM ""Const_Asset_CIDMS_Accounting_Group"""), "Description", "ID");
        var csg    = D(await conn.QueryAsync(@"SELECT ""AssetAccountSubGroupDesc"" AS ""Description"", ""AssetAccountSubGroupID"" AS ""ID"" FROM ""Const_Asset_CIDMS_Accounting_Sub_Group"""), "Description", "ID");
        var ccl    = D(await conn.QueryAsync(@"SELECT ""AssetCIDMSClassDesc"" AS ""Description"", ""AssetCIDMSClassID"" AS ""ID"" FROM ""Const_Asset_CIDMS_Class"""), "Description", "ID");
        var cgt    = D(await conn.QueryAsync(@"SELECT ""AssetCIDMSGroupTypeDesc"" AS ""Description"", ""AssetCIDMSGroupTypeID"" AS ""ID"" FROM ""Const_Asset_CIDMS_Group_Type"""), "Description", "ID");
        var cat2   = D(await conn.QueryAsync(@"SELECT ""AssetCIDMSAssetTypeDesc"" AS ""Description"", ""AssetCIDMSAssetTypeID"" AS ""ID"" FROM ""Const_Asset_CIDMS_Asset_Type"""), "Description", "ID");
        var cct    = D(await conn.QueryAsync(@"SELECT ""AssetCIDMSComponentTypeDesc"" AS ""Description"", ""AssetCIDMSComponentTypeID"" AS ""ID"" FROM ""Const_Asset_CIDMS_Component_Type"""), "Description", "ID");
        var csct   = D(await conn.QueryAsync(@"SELECT ""AssetCIDMSSubComponentTypeDesc"" AS ""Description"", ""AssetCIDMSSubComponentTypeID"" AS ""ID"" FROM ""Const_Asset_CIDMS_SubComponent_Type"""), "Description", "ID");
        var ms     = D(await conn.QueryAsync(@"SELECT ""AssetMunicipalServicesDesc"" AS ""Description"", ""AssetMunicipalServicesID"" AS ""ID"" FROM ""Const_Asset_CIDMS_Municipal_Services"""), "Description", "ID");
        var crg    = D(await conn.QueryAsync(@"SELECT ""AssetCriticalityGradeDesc"" AS ""Description"", ""AssetCriticalityGradeID"" AS ""ID"" FROM ""Const_Asset_Criticality_Grade"""), "Description", "ID");
        var prg    = D(await conn.QueryAsync(@"SELECT ""AssetPerformanceGradeDesc"" AS ""Description"", ""AssetPerformanceGradeID"" AS ""ID"" FROM ""Const_Asset_Performance_Grade"""), "Description", "ID");
        var utg    = D(await conn.QueryAsync(@"SELECT ""AssetUtilisationGradeDesc"" AS ""Description"", ""AssetUtilisationGradeID"" AS ""ID"" FROM ""Const_Asset_Utilisation_Grade"""), "Description", "ID");
        var hg     = D(await conn.QueryAsync(@"SELECT ""AssetHealthGradeDesc"" AS ""Description"", ""AssetHealthGradeID"" AS ""ID"" FROM ""Const_Asset_Health_Grade"""), "Description", "ID");
        var emp    = D(await conn.QueryAsync(@"SELECT TRIM(COALESCE(""FirstName"",'')||' '||COALESCE(""Surname"",'''')) AS ""EmpName"", ""Employee_ID"" FROM ""Payroll_Employee"""), "EmpName", "Employee_ID");

        return new Lookups(fs, ac, uom, dept, div, towns, bldgs, wards, zones, floors, rooms, subbs,
            cag, csg, ccl, cgt, cat2, cct, csct, ms, crg, prg, utg, hg, emp,
            Inv(fs), Inv(ac), Inv(uom), Inv(dept), Inv(div), Inv(towns), Inv(bldgs), Inv(wards), Inv(zones),
            Inv(floors), Inv(rooms), Inv(subbs), Inv(cag), Inv(csg), Inv(ccl), Inv(cgt), Inv(cat2), Inv(cct),
            Inv(csct), Inv(ms), Inv(crg), Inv(prg), Inv(utg), Inv(hg), Inv(emp));
    }

    private bool ResolveFk(string ariCol, string val, Lookups lkp, out int id)
    {
        id = 0;
        return ariCol switch
        {
            "Financial_Status_ID"      => lkp.FinancialStatuses.TryGetValue(val, out id),
            "AssetCondition_ID"        => lkp.AssetConditions.TryGetValue(val, out id),
            "UoM"                      => lkp.Uom.TryGetValue(val, out id),
            "Department"               => lkp.Departments.TryGetValue(val, out id),
            "DivisionID"               => lkp.Divisions.TryGetValue(val, out id),
            "Town_ID"                  => lkp.Towns.TryGetValue(val, out id),
            "Building_ID"              => lkp.Buildings.TryGetValue(val, out id),
            "Ward_ID"                  => lkp.Wards.TryGetValue(val, out id),
            "Zoning_ID"                => lkp.Zones.TryGetValue(val, out id),
            "FloorID"                  => lkp.Floors.TryGetValue(val, out id),
            "Room_ID"                  => lkp.Rooms.TryGetValue(val, out id),
            "SuburbID"                 => lkp.Suburbs.TryGetValue(val, out id),
            "CIDMSAccountingGroup"     => lkp.CidmsAccountingGroups.TryGetValue(val, out id),
            "CIDMSSubAccountingGroup"  => lkp.CidmsSubGroups.TryGetValue(val, out id),
            "CIDMSAssetClass"          => lkp.CidmsClasses.TryGetValue(val, out id),
            "CIDMSAssetGroupType"      => lkp.CidmsGroupTypes.TryGetValue(val, out id),
            "CIDMSAssetType"           => lkp.CidmsAssetTypes.TryGetValue(val, out id),
            "CIDMSComponentType"       => lkp.CidmsComponentTypes.TryGetValue(val, out id),
            "CIDMSSubComponentTypeID"  => lkp.CidmsSubComponentTypes.TryGetValue(val, out id),
            "BasicMunicipalityService" => lkp.MunicipalServices.TryGetValue(val, out id),
            "CriticalityGrade"         => lkp.CriticalityGrades.TryGetValue(val, out id),
            "PerformanceGrade"         => lkp.PerformanceGrades.TryGetValue(val, out id),
            "UtilisationGrade"         => lkp.UtilisationGrades.TryGetValue(val, out id),
            "InfrastructureHealthGrade"=> lkp.HealthGrades.TryGetValue(val, out id),
            _ => false
        };
    }

    private (object? Value, string? Display) ResolveAriValue(string ariCol, string val, string type, Lookups lkp)
    {
        if (type == "fk")
        {
            if (ResolveFk(ariCol, val, lkp, out var fkId)) return (fkId, val);
            return (null, null);
        }
        if (type == "fk-emp")
        {
            if (lkp.Employees.TryGetValue(val, out var empId)) return (empId, val);
            return (null, null);
        }
        if (type == "date")
        {
            if (DateTime.TryParse(val, out var dt)) return (dt, dt.ToString("yyyy-MM-dd"));
            return (null, null);
        }
        if (type == "decimal")
        {
            if (decimal.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var dec)) return (dec, val);
            return (null, null);
        }
        if (type == "int")
        {
            if (int.TryParse(val, out var iv)) return (iv, val);
            return (null, null);
        }
        return (val, val);
    }

    private string GetAriDisplayValue(string ariCol, IDictionary<string, object> ari, Lookups lkp)
    {
        if (!ari.TryGetValue(ariCol, out var raw) || raw == null) return "";
        var rawStr = raw.ToString() ?? "";
        if (!int.TryParse(rawStr, out var idVal)) return rawStr;
        return ariCol switch
        {
            "Financial_Status_ID"      => lkp.FinancialStatusById.TryGetValue(idVal, out var v) ? v : rawStr,
            "AssetCondition_ID"        => lkp.AssetConditionById.TryGetValue(idVal, out var v) ? v : rawStr,
            "UoM"                      => lkp.UomById.TryGetValue(idVal, out var v) ? v : rawStr,
            "Department"               => lkp.DepartmentById.TryGetValue(idVal, out var v) ? v : rawStr,
            "DivisionID"               => lkp.DivisionById.TryGetValue(idVal, out var v) ? v : rawStr,
            "Town_ID"                  => lkp.TownById.TryGetValue(idVal, out var v) ? v : rawStr,
            "Building_ID"              => lkp.BuildingById.TryGetValue(idVal, out var v) ? v : rawStr,
            "Ward_ID"                  => lkp.WardById.TryGetValue(idVal, out var v) ? v : rawStr,
            "Zoning_ID"                => lkp.ZoneById.TryGetValue(idVal, out var v) ? v : rawStr,
            "FloorID"                  => lkp.FloorById.TryGetValue(idVal, out var v) ? v : rawStr,
            "Room_ID"                  => lkp.RoomById.TryGetValue(idVal, out var v) ? v : rawStr,
            "SuburbID"                 => lkp.SuburbById.TryGetValue(idVal, out var v) ? v : rawStr,
            "CIDMSAccountingGroup"     => lkp.CidmsAccountingGroupById.TryGetValue(idVal, out var v) ? v : rawStr,
            "CIDMSSubAccountingGroup"  => lkp.CidmsSubGroupById.TryGetValue(idVal, out var v) ? v : rawStr,
            "CIDMSAssetClass"          => lkp.CidmsClassById.TryGetValue(idVal, out var v) ? v : rawStr,
            "CIDMSAssetGroupType"      => lkp.CidmsGroupTypeById.TryGetValue(idVal, out var v) ? v : rawStr,
            "CIDMSAssetType"           => lkp.CidmsAssetTypeById.TryGetValue(idVal, out var v) ? v : rawStr,
            "CIDMSComponentType"       => lkp.CidmsComponentTypeById.TryGetValue(idVal, out var v) ? v : rawStr,
            "CIDMSSubComponentTypeID"  => lkp.CidmsSubComponentTypeById.TryGetValue(idVal, out var v) ? v : rawStr,
            "BasicMunicipalityService" => lkp.MunicipalServicesById.TryGetValue(idVal, out var v) ? v : rawStr,
            "CriticalityGrade"         => lkp.CriticalityGradeById.TryGetValue(idVal, out var v) ? v : rawStr,
            "PerformanceGrade"         => lkp.PerformanceGradeById.TryGetValue(idVal, out var v) ? v : rawStr,
            "UtilisationGrade"         => lkp.UtilisationGradeById.TryGetValue(idVal, out var v) ? v : rawStr,
            "InfrastructureHealthGrade"=> lkp.HealthGradeById.TryGetValue(idVal, out var v) ? v : rawStr,
            "Custodian_ID"             => lkp.EmployeeById.TryGetValue(idVal, out var v) ? v : rawStr,
            _ => rawStr
        };
    }

    private static string GetAriString(string col, IDictionary<string, object> ari)
        => ari.TryGetValue(col, out var v) ? v?.ToString() ?? "" : "";

    public class ApproveRequest
    {
        public int UserId { get; set; } = 1;
    }
}
