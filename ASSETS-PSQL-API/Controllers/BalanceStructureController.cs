using Microsoft.AspNetCore.Mvc;
using Dapper;
using AssetManagement.Data;
using AssetManagement.Helpers;
using AssetManagement.Models;
using AssetManagement.Services;
using ClosedXML.Excel;

namespace AssetManagement.Controllers;

public class BalanceStructureDto
{
    public string FinYear { get; set; } = string.Empty;
    public int TypeID { get; set; }
    public int? AssetCategoryID { get; set; }
    public int? Asset_SubCategory_ID { get; set; }
    public int? AssetClass_ID { get; set; }
    public int? Asset_SubCategory_Group_ID { get; set; }
    public int? PlanProjectItem_ID { get; set; }
    public int Enabled { get; set; } = 1;
    public int CapturerID { get; set; }
}

[ApiController]
[Route("api/balance-structure")]
public class BalanceStructureController : ControllerBase
{
    private readonly DbConnectionFactory _db;

    public BalanceStructureController(DbConnectionFactory db) => _db = db;

    private const string SelectListSql = @"
        SELECT bs.""BalanceStructure_ID""          AS ""balanceStructure_ID"",
               bs.""FinYear""                      AS ""finYear"",
               bs.""TypeID""                       AS ""typeID"",
               bs.""AssetCategoryID""              AS ""assetCategoryID"",
               bs.""Asset_SubCategory_ID""         AS ""asset_SubCategory_ID"",
               bs.""AssetClass_ID""                AS ""assetClass_ID"",
               bs.""Asset_SubCategory_Group_ID""   AS ""asset_SubCategory_Group_ID"",
               bs.""PlanProjectItem_ID""           AS ""planProjectItem_ID"",
               bs.""Enabled""                      AS ""enabled"",
               bs.""DateCaptured""                 AS ""dateCaptured"",
               at.""AssetTypeDesc""                AS ""assetTypeDesc"",
               cat.""AssetCategoryDesc""           AS ""assetCategoryDesc"",
               sub.""Asset_SubCategoryDescription"" AS ""asset_SubCategoryDescription"",
               cls.""AssetClassDesc""              AS ""assetClassDesc"",
               grp.""Asset_SubCategory_Group_Description"" AS ""groupDesc""
        FROM ""Asset_Config_BalanceStructure"" bs
        LEFT JOIN ""Const_AssetType_Sys"" at ON at.""AssetType_ID"" = bs.""TypeID""
        LEFT JOIN ""Const_AssetCategory_sys"" cat ON cat.""AssetCategoryID"" = bs.""AssetCategoryID""
        LEFT JOIN ""Const_Asset_SubCategory"" sub ON sub.""Asset_SubCategory_ID"" = bs.""Asset_SubCategory_ID""
        LEFT JOIN ""Const_AssetClass_sys"" cls ON cls.""AssetClass_ID"" = bs.""AssetClass_ID""
        LEFT JOIN ""Const_Asset_SubCategory_Group"" grp ON grp.""Asset_SubCategory_Group_ID"" = bs.""Asset_SubCategory_Group_ID""";

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? finYear, [FromQuery] int? typeId)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var where = "WHERE 1=1";
        var p = new DynamicParameters();
        if (!string.IsNullOrWhiteSpace(finYear)) { where += @" AND bs.""FinYear"" = @finYear"; p.Add("finYear", finYear); }
        if (typeId.HasValue) { where += @" AND bs.""TypeID"" = @typeId"; p.Add("typeId", typeId); }
        var sql = $@"{SelectListSql} {where} ORDER BY bs.""FinYear"" DESC, bs.""BalanceStructure_ID""";
        var items = await conn.QueryAsync<dynamic>(sql, p);
        return Ok(items);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var item = await conn.QueryFirstOrDefaultAsync<dynamic>($@"{SelectListSql} WHERE bs.""BalanceStructure_ID"" = @id", new { id });
        return item is null ? NotFound(new { error = "Balance Structure record not found" }) : Ok(item);
    }

    private static async Task<bool> DuplicateExistsAsync(System.Data.Common.DbConnection conn, BalanceStructureDto dto, int? excludeId = null)
    {
        var sql = @"SELECT COUNT(1) FROM ""Asset_Config_BalanceStructure""
                     WHERE ""FinYear"" = @FinYear AND ""TypeID"" = @TypeID
                       AND ""AssetCategoryID"" IS NOT DISTINCT FROM @AssetCategoryID
                       AND ""Asset_SubCategory_ID"" IS NOT DISTINCT FROM @Asset_SubCategory_ID
                       AND ""AssetClass_ID"" IS NOT DISTINCT FROM @AssetClass_ID
                       AND ""Asset_SubCategory_Group_ID"" IS NOT DISTINCT FROM @Asset_SubCategory_Group_ID";
        if (excludeId.HasValue) sql += @" AND ""BalanceStructure_ID"" <> @excludeId";
        var count = await conn.ExecuteScalarAsync<int>(sql, new { dto.FinYear, dto.TypeID, dto.AssetCategoryID, dto.Asset_SubCategory_ID, dto.AssetClass_ID, dto.Asset_SubCategory_Group_ID, excludeId });
        return count > 0;
    }

    private static async Task<string?> ValidateHierarchyAsync(System.Data.Common.DbConnection conn, BalanceStructureDto dto)
    {
        if (dto.Asset_SubCategory_Group_ID.HasValue && dto.Asset_SubCategory_ID.HasValue)
            return "Sub Category Group and Sub Category cannot both be specified; they are mutually exclusive";
        if (dto.Asset_SubCategory_Group_ID.HasValue && dto.AssetClass_ID.HasValue)
            return "Sub Category Group and Class cannot both be specified; they are mutually exclusive";

        if (dto.AssetCategoryID.HasValue)
        {
            var catTypeId = await conn.ExecuteScalarAsync<int?>(
                @"SELECT ""TypeID"" FROM ""Const_AssetCategory_sys"" WHERE ""AssetCategoryID"" = @id", new { id = dto.AssetCategoryID });
            if (catTypeId is null) return "The selected Category does not exist";
            if (catTypeId != dto.TypeID) return "The selected Category does not belong to the selected Asset Type";
        }

        if (dto.Asset_SubCategory_ID.HasValue)
        {
            if (!dto.AssetCategoryID.HasValue) return "A Category must be selected before selecting a Sub Category";
            var subCatId = await conn.ExecuteScalarAsync<int?>(
                @"SELECT ""AssetCategoryID"" FROM ""Const_Asset_SubCategory"" WHERE ""Asset_SubCategory_ID"" = @id", new { id = dto.Asset_SubCategory_ID });
            if (subCatId is null) return "The selected Sub Category does not exist";
            if (subCatId != dto.AssetCategoryID) return "The selected Sub Category does not belong to the selected Category";
        }

        if (dto.Asset_SubCategory_Group_ID.HasValue)
        {
            var grpExists = await conn.ExecuteScalarAsync<int>(
                @"SELECT COUNT(1) FROM ""Const_Asset_SubCategory_Group"" WHERE ""Asset_SubCategory_Group_ID"" = @id", new { id = dto.Asset_SubCategory_Group_ID });
            if (grpExists == 0) return "The selected Sub Category Group does not exist";
        }

        if (dto.AssetClass_ID.HasValue)
        {
            var cls = await conn.QueryFirstOrDefaultAsync<dynamic>(
                @"SELECT ""TypeID"", ""AssetCategoryID"", ""Asset_SubCategory_ID"" FROM ""Const_AssetClass_sys"" WHERE ""AssetClass_ID"" = @id", new { id = dto.AssetClass_ID });
            if (cls is null) return "The selected Class does not exist";
            if ((int)cls.TypeID != dto.TypeID) return "The selected Class does not belong to the selected Asset Type";
            if (cls.AssetCategoryID != null && dto.AssetCategoryID.HasValue && (int)cls.AssetCategoryID != dto.AssetCategoryID) return "The selected Class does not belong to the selected Category";
            if (cls.Asset_SubCategory_ID != null && dto.Asset_SubCategory_ID.HasValue && (int)cls.Asset_SubCategory_ID != dto.Asset_SubCategory_ID) return "The selected Class does not belong to the selected Sub Category";
        }

        if (dto.PlanProjectItem_ID.HasValue)
        {
            var exists = await conn.ExecuteScalarAsync<int>(
                @"SELECT COUNT(1) FROM ""Plan_ProjectItem"" WHERE ""PlanProjectItem_ID"" = @id", new { id = dto.PlanProjectItem_ID });
            if (exists == 0) return "The specified Plan/Project Item ID does not exist";
        }

        return null;
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] BalanceStructureDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.FinYear)) return BadRequest(new { error = "Financial Year is required" });
        if (dto.TypeID <= 0) return BadRequest(new { error = "Asset Type is required" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var hierarchyError = await ValidateHierarchyAsync(conn, dto);
        if (hierarchyError != null) return BadRequest(new { error = hierarchyError });

        if (await DuplicateExistsAsync(conn, dto))
            return Conflict(new { error = "A Balance Structure record already exists for this Financial Year / Type / Category / SubCategory / Class / Group combination" });

        dto.CapturerID = this.GetCapturerId();
        var id = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Asset_Config_BalanceStructure""
                (""FinYear"", ""TypeID"", ""AssetCategoryID"", ""Asset_SubCategory_ID"", ""AssetClass_ID"", ""Asset_SubCategory_Group_ID"", ""PlanProjectItem_ID"", ""Enabled"", ""DateCaptured"", ""CapturerID"")
            VALUES (@FinYear, @TypeID, @AssetCategoryID, @Asset_SubCategory_ID, @AssetClass_ID, @Asset_SubCategory_Group_ID, @PlanProjectItem_ID, @Enabled, NOW(), @CapturerID)
            RETURNING ""BalanceStructure_ID""", dto);
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] BalanceStructureDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.FinYear)) return BadRequest(new { error = "Financial Year is required" });
        if (dto.TypeID <= 0) return BadRequest(new { error = "Asset Type is required" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var hierarchyError = await ValidateHierarchyAsync(conn, dto);
        if (hierarchyError != null) return BadRequest(new { error = hierarchyError });

        if (await DuplicateExistsAsync(conn, dto, id))
            return Conflict(new { error = "A Balance Structure record already exists for this Financial Year / Type / Category / SubCategory / Class / Group combination" });

        var rows = await conn.ExecuteAsync(@"
            UPDATE ""Asset_Config_BalanceStructure""
            SET ""FinYear"" = @FinYear, ""TypeID"" = @TypeID, ""AssetCategoryID"" = @AssetCategoryID,
                ""Asset_SubCategory_ID"" = @Asset_SubCategory_ID, ""AssetClass_ID"" = @AssetClass_ID,
                ""Asset_SubCategory_Group_ID"" = @Asset_SubCategory_Group_ID,
                ""PlanProjectItem_ID"" = @PlanProjectItem_ID, ""Enabled"" = @Enabled, ""DateModified"" = NOW()
            WHERE ""BalanceStructure_ID"" = @id",
            new { dto.FinYear, dto.TypeID, dto.AssetCategoryID, dto.Asset_SubCategory_ID, dto.AssetClass_ID, dto.Asset_SubCategory_Group_ID, dto.PlanProjectItem_ID, dto.Enabled, id });
        return rows == 0 ? NotFound(new { error = "Balance Structure record not found" }) : Ok(new { success = 1 });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var rows = await conn.ExecuteAsync(@"DELETE FROM ""Asset_Config_BalanceStructure"" WHERE ""BalanceStructure_ID"" = @id", new { id });
        return rows == 0 ? NotFound(new { error = "Balance Structure record not found" }) : Ok(new { success = 1 });
    }

    private static readonly string[] Headers =
    {
        "ID", "Financial Year", "Asset Type", "Category", "Sub Category", "Class", "Sub Category Group", "Plan/Project Item ID"
    };

    private static void WriteHeader(IXLWorksheet ws)
    {
        for (int i = 0; i < Headers.Length; i++) ws.Cell(1, i + 1).Value = Headers[i];
        ws.Row(1).Style.Font.Bold = true;
    }

    [HttpGet("export")]
    public async Task<IActionResult> Export()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var rows = await conn.QueryAsync<dynamic>($@"{SelectListSql} ORDER BY bs.""FinYear"" DESC, bs.""BalanceStructure_ID""");

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Balance Structure");
        WriteHeader(ws);

        int row = 2;
        foreach (var r in rows)
        {
            ws.Cell(row, 1).Value = (int)r.balanceStructure_ID;
            ws.Cell(row, 2).Value = (string?)r.finYear ?? "";
            ws.Cell(row, 3).Value = (string?)r.assetTypeDesc ?? "";
            ws.Cell(row, 4).Value = (string?)r.assetCategoryDesc ?? "";
            ws.Cell(row, 5).Value = (string?)r.asset_SubCategoryDescription ?? "";
            ws.Cell(row, 6).Value = (string?)r.assetClassDesc ?? "";
            ws.Cell(row, 7).Value = (string?)r.groupDesc ?? "";
            if (r.planProjectItem_ID != null)
                ws.Cell(row, 8).Value = (int)r.planProjectItem_ID;
            else
                ws.Cell(row, 8).Value = "";
            row++;
        }
        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "BalanceStructure_Export.xlsx");
    }

    [HttpGet("import-template")]
    public IActionResult GetTemplate()
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Balance Structure");
        WriteHeader(ws);
        ws.Cell(2, 1).Value = "2024/2025";
        ws.Cell(2, 2).Value = "Property, Plant and Equipment";
        ws.Cell(2, 3).Value = "Community Assets";
        ws.Cell(2, 4).Value = "Community Halls";
        ws.Cell(2, 5).Value = "";
        ws.Cell(2, 6).Value = "";
        ws.Cell(2, 7).Value = "";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "BalanceStructure_Template.xlsx");
    }

    private static async Task<(List<BalanceStructureDto> RowData, List<ImportError> Errors)> ParseImportRowsAsync(
        IXLWorksheet ws, System.Data.Common.DbConnection conn)
    {
        var errors = new List<ImportError>();

        var typeLookup = (await conn.QueryAsync<dynamic>(@"SELECT ""AssetType_ID"", ""AssetTypeDesc"" FROM ""Const_AssetType_Sys"""))
            .ToDictionary(t => ((string)(t.AssetTypeDesc ?? "")).Trim(), t => (int)t.AssetType_ID, StringComparer.OrdinalIgnoreCase);
        var catList = (await conn.QueryAsync<dynamic>(@"SELECT ""AssetCategoryID"", ""AssetCategoryDesc"", ""TypeID"" FROM ""Const_AssetCategory_sys""")).ToList();
        var subCatList = (await conn.QueryAsync<dynamic>(@"SELECT ""Asset_SubCategory_ID"", ""Asset_SubCategoryDescription"", ""AssetCategoryID"" FROM ""Const_Asset_SubCategory""")).ToList();
        var classList = (await conn.QueryAsync<dynamic>(@"SELECT ""AssetClass_ID"", ""AssetClassDesc"", ""TypeID"", ""AssetCategoryID"", ""Asset_SubCategory_ID"" FROM ""Const_AssetClass_sys""")).ToList();
        var groupList = (await conn.QueryAsync<dynamic>(@"SELECT ""Asset_SubCategory_Group_ID"", ""Asset_SubCategory_Group_Description"" FROM ""Const_Asset_SubCategory_Group"" WHERE ""Enabled"" = TRUE")).ToList();
        var planProjectItemIds = (await conn.QueryAsync<int>(@"SELECT ""PlanProjectItem_ID"" FROM ""Plan_ProjectItem""")).ToHashSet();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowData = new List<BalanceStructureDto>();

        for (int r = 2; r <= ws.LastRowUsed()?.RowNumber(); r++)
        {
            var finYear = ws.Cell(r, 1).GetString().Trim();
            var typeDesc = ws.Cell(r, 2).GetString().Trim();
            var catDesc = ws.Cell(r, 3).GetString().Trim();
            var subCatDesc = ws.Cell(r, 4).GetString().Trim();
            var classDesc = ws.Cell(r, 5).GetString().Trim();
            var groupDesc = ws.Cell(r, 6).GetString().Trim();
            var planProjectItemRaw = ws.Cell(r, 7).GetString().Trim();

            bool rowHasError = false;

            if (string.IsNullOrWhiteSpace(finYear))
            { errors.Add(new ImportError { Row = r, Column = "Financial Year", Value = finYear, Message = "Required field 'Financial Year' is empty" }); rowHasError = true; }

            if (!typeLookup.TryGetValue(typeDesc, out var typeId))
            { errors.Add(new ImportError { Row = r, Column = "Asset Type", Value = typeDesc, Message = $"No matching Asset Type found for '{typeDesc}'" }); rowHasError = true; }

            if (!string.IsNullOrWhiteSpace(groupDesc) && !string.IsNullOrWhiteSpace(subCatDesc))
            { errors.Add(new ImportError { Row = r, Column = "Sub Category Group", Value = groupDesc, Message = "Sub Category Group and Sub Category cannot both be specified; they are mutually exclusive" }); rowHasError = true; }

            if (!string.IsNullOrWhiteSpace(groupDesc) && !string.IsNullOrWhiteSpace(classDesc))
            { errors.Add(new ImportError { Row = r, Column = "Sub Category Group", Value = groupDesc, Message = "Sub Category Group and Class cannot both be specified; they are mutually exclusive" }); rowHasError = true; }

            int? planProjectItemId = null;
            if (!string.IsNullOrWhiteSpace(planProjectItemRaw))
            {
                if (!int.TryParse(planProjectItemRaw, out var ppId))
                { errors.Add(new ImportError { Row = r, Column = "Plan/Project Item ID", Value = planProjectItemRaw, Message = "'Plan/Project Item ID' must be a whole number" }); rowHasError = true; }
                else if (!planProjectItemIds.Contains(ppId))
                { errors.Add(new ImportError { Row = r, Column = "Plan/Project Item ID", Value = planProjectItemRaw, Message = $"No matching Plan/Project Item found for ID '{ppId}'" }); rowHasError = true; }
                else planProjectItemId = ppId;
            }

            if (rowHasError) continue;

            int? catId = null;
            if (!string.IsNullOrWhiteSpace(catDesc))
            {
                var matchedCat = catList.FirstOrDefault(c =>
                    string.Equals(((string)(c.AssetCategoryDesc ?? "")).Trim(), catDesc, StringComparison.OrdinalIgnoreCase)
                    && (int)c.TypeID == typeId);
                if (matchedCat == null)
                { errors.Add(new ImportError { Row = r, Column = "Category", Value = catDesc, Message = $"No matching Category found for '{catDesc}' under Asset Type '{typeDesc}'" }); continue; }
                catId = (int)matchedCat.AssetCategoryID;
            }

            int? subCatId = null;
            if (!string.IsNullOrWhiteSpace(subCatDesc))
            {
                var matchedSub = subCatList.FirstOrDefault(s =>
                    string.Equals(((string)(s.Asset_SubCategoryDescription ?? "")).Trim(), subCatDesc, StringComparison.OrdinalIgnoreCase)
                    && (catId == null || (int)s.AssetCategoryID == catId));
                if (matchedSub == null)
                { errors.Add(new ImportError { Row = r, Column = "Sub Category", Value = subCatDesc, Message = $"No matching Sub Category found for '{subCatDesc}'" }); continue; }
                subCatId = (int)matchedSub.Asset_SubCategory_ID;
            }

            int? groupId = null;
            if (!string.IsNullOrWhiteSpace(groupDesc))
            {
                var matchedGrp = groupList.FirstOrDefault(g =>
                    string.Equals(((string)(g.Asset_SubCategory_Group_Description ?? "")).Trim(), groupDesc, StringComparison.OrdinalIgnoreCase));
                if (matchedGrp == null)
                { errors.Add(new ImportError { Row = r, Column = "Sub Category Group", Value = groupDesc, Message = $"No matching Sub Category Group found for '{groupDesc}'" }); continue; }
                groupId = (int)matchedGrp.Asset_SubCategory_Group_ID;
            }

            int? classId = null;
            if (!string.IsNullOrWhiteSpace(classDesc))
            {
                var matchedClass = classList.FirstOrDefault(c =>
                    string.Equals(((string)(c.AssetClassDesc ?? "")).Trim(), classDesc, StringComparison.OrdinalIgnoreCase)
                    && (int)c.TypeID == typeId
                    && (catId == null || c.AssetCategoryID == null || (int)c.AssetCategoryID == catId)
                    && (subCatId == null || c.Asset_SubCategory_ID == null || (int)c.Asset_SubCategory_ID == subCatId));
                if (matchedClass == null)
                { errors.Add(new ImportError { Row = r, Column = "Class", Value = classDesc, Message = $"No matching Class found for '{classDesc}'" }); continue; }
                classId = (int)matchedClass.AssetClass_ID;
            }

            var key = $"{finYear}|{typeId}|{catId}|{subCatId}|{classId}|{groupId}";
            if (!seen.Add(key))
            { errors.Add(new ImportError { Row = r, Column = "Financial Year", Value = finYear, Message = "Duplicate: this Financial Year / Type / Category / SubCategory / Class / Group combination appears more than once in file" }); continue; }

            rowData.Add(new BalanceStructureDto
            {
                FinYear = finYear,
                TypeID = typeId,
                AssetCategoryID = catId,
                Asset_SubCategory_ID = subCatId,
                AssetClass_ID = classId,
                Asset_SubCategory_Group_ID = groupId,
                PlanProjectItem_ID = planProjectItemId,
                Enabled = 1
            });
        }

        return (rowData, errors);
    }

    private static async Task<int?> FindExistingIdAsync(System.Data.Common.DbConnection conn, BalanceStructureDto item, System.Data.Common.DbTransaction? txn = null)
    {
        return await conn.ExecuteScalarAsync<int?>(
            @"SELECT ""BalanceStructure_ID"" FROM ""Asset_Config_BalanceStructure""
              WHERE ""FinYear"" = @FinYear AND ""TypeID"" = @TypeID
                AND ""AssetCategoryID"" IS NOT DISTINCT FROM @AssetCategoryID
                AND ""Asset_SubCategory_ID"" IS NOT DISTINCT FROM @Asset_SubCategory_ID
                AND ""AssetClass_ID"" IS NOT DISTINCT FROM @AssetClass_ID
                AND ""Asset_SubCategory_Group_ID"" IS NOT DISTINCT FROM @Asset_SubCategory_Group_ID",
            new { item.FinYear, item.TypeID, item.AssetCategoryID, item.Asset_SubCategory_ID, item.AssetClass_ID, item.Asset_SubCategory_Group_ID }, txn);
    }

    [HttpPost("import/preview")]
    public async Task<IActionResult> ImportPreview(IFormFile file)
    {
        var validation = ImportHelper.ValidateFile(file);
        if (validation != null) return BadRequest(validation);

        using var stream = new MemoryStream();
        await file.CopyToAsync(stream);
        stream.Position = 0;
        using var workbook = new XLWorkbook(stream);
        var ws = workbook.Worksheets.First();

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var (rowData, errors) = await ParseImportRowsAsync(ws, conn);
        if (errors.Count > 0)
            return BadRequest(new ImportResult { Success = false, Errors = errors });

        int inserted = 0, updated = 0;
        foreach (var item in rowData)
        {
            var existingId = await FindExistingIdAsync(conn, item);
            if (existingId.HasValue) updated++; else inserted++;
        }

        return Ok(new ImportResult { Success = true, Imported = inserted + updated, Inserted = inserted, Updated = updated });
    }

    [HttpPost("import")]
    public async Task<IActionResult> Import(IFormFile file)
    {
        var validation = ImportHelper.ValidateFile(file);
        if (validation != null) return BadRequest(validation);

        using var stream = new MemoryStream();
        await file.CopyToAsync(stream);
        stream.Position = 0;
        using var workbook = new XLWorkbook(stream);
        var ws = workbook.Worksheets.First();

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var (rowData, errors) = await ParseImportRowsAsync(ws, conn);
        if (errors.Count > 0)
            return BadRequest(new ImportResult { Success = false, Errors = errors });

        var capturerId = this.GetCapturerId();
        await using var txn = await conn.BeginTransactionAsync();
        int inserted = 0, updated = 0;
        foreach (var item in rowData)
        {
            var existingId = await FindExistingIdAsync(conn, item, txn);
            if (existingId.HasValue)
            {
                await conn.ExecuteAsync(@"
                    UPDATE ""Asset_Config_BalanceStructure""
                    SET ""PlanProjectItem_ID"" = @PlanProjectItem_ID,
                        ""Asset_SubCategory_Group_ID"" = @Asset_SubCategory_Group_ID,
                        ""DateModified"" = NOW()
                    WHERE ""BalanceStructure_ID"" = @existingId",
                    new { item.PlanProjectItem_ID, item.Asset_SubCategory_Group_ID, existingId = existingId.Value }, txn);
                updated++;
            }
            else
            {
                await conn.ExecuteAsync(@"
                    INSERT INTO ""Asset_Config_BalanceStructure""
                        (""FinYear"", ""TypeID"", ""AssetCategoryID"", ""Asset_SubCategory_ID"", ""AssetClass_ID"", ""Asset_SubCategory_Group_ID"", ""PlanProjectItem_ID"", ""Enabled"", ""DateCaptured"", ""CapturerID"")
                    VALUES (@FinYear, @TypeID, @AssetCategoryID, @Asset_SubCategory_ID, @AssetClass_ID, @Asset_SubCategory_Group_ID, @PlanProjectItem_ID, 1, NOW(), @capturerId)",
                    new { item.FinYear, item.TypeID, item.AssetCategoryID, item.Asset_SubCategory_ID, item.AssetClass_ID, item.Asset_SubCategory_Group_ID, item.PlanProjectItem_ID, capturerId }, txn);
                inserted++;
            }
        }
        await txn.CommitAsync();
        return Ok(new ImportResult { Success = true, Imported = inserted + updated, Inserted = inserted, Updated = updated });
    }
}
