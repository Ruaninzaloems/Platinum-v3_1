using Microsoft.AspNetCore.Mvc;
using Dapper;
using AssetManagement.Data;
using AssetManagement.Models;
using AssetManagement.Services;
using ClosedXML.Excel;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/asset-sub-category-groups")]
public class AssetSubCategoryGroupController : ControllerBase
{
    private readonly DbConnectionFactory _db;

    public AssetSubCategoryGroupController(DbConnectionFactory db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var items = await conn.QueryAsync<dynamic>(@"
            SELECT ""Asset_SubCategory_Group_ID""          AS ""assetSubCategoryGroupId"",
                   ""Asset_SubCategory_Group_Description"" AS ""assetSubCategoryGroupDescription"",
                   ""Enabled""                             AS ""enabled"",
                   ""DateCaptured""                        AS ""dateCaptured""
            FROM ""Const_Asset_SubCategory_Group""
            ORDER BY ""Asset_SubCategory_Group_ID""");
        return Ok(items);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var item = await conn.QueryFirstOrDefaultAsync<AssetSubCategoryGroup>(
            @"SELECT * FROM ""Const_Asset_SubCategory_Group"" WHERE ""Asset_SubCategory_Group_ID"" = @id", new { id });
        return item is null ? NotFound(new { error = "Asset sub-category group not found" }) : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] AssetSubCategoryGroup model)
    {
        if (string.IsNullOrWhiteSpace(model.Asset_SubCategory_Group_Description))
            return BadRequest(new { error = "Group description is required" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var dup = await conn.ExecuteScalarAsync<int>(
            @"SELECT COUNT(1) FROM ""Const_Asset_SubCategory_Group""
              WHERE ""Asset_SubCategory_Group_Description"" ILIKE @desc",
            new { desc = model.Asset_SubCategory_Group_Description }) > 0;
        if (dup)
            return Conflict(new { error = $"Group '{model.Asset_SubCategory_Group_Description}' already exists" });

        var id = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Const_Asset_SubCategory_Group""
                (""Asset_SubCategory_Group_Description"", ""Enabled"", ""DateCaptured"", ""Capturer_ID"")
            VALUES (@Asset_SubCategory_Group_Description, @Enabled, NOW(), @Capturer_ID)
            RETURNING ""Asset_SubCategory_Group_ID""", model);
        model.Asset_SubCategory_Group_ID = id;
        return CreatedAtAction(nameof(GetById), new { id }, model);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] AssetSubCategoryGroup model)
    {
        if (string.IsNullOrWhiteSpace(model.Asset_SubCategory_Group_Description))
            return BadRequest(new { error = "Group description is required" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var dup = await conn.ExecuteScalarAsync<int>(
            @"SELECT COUNT(1) FROM ""Const_Asset_SubCategory_Group""
              WHERE ""Asset_SubCategory_Group_Description"" ILIKE @desc
                AND ""Asset_SubCategory_Group_ID"" <> @id",
            new { desc = model.Asset_SubCategory_Group_Description, id }) > 0;
        if (dup)
            return Conflict(new { error = $"Group '{model.Asset_SubCategory_Group_Description}' already exists" });

        var rows = await conn.ExecuteAsync(@"
            UPDATE ""Const_Asset_SubCategory_Group""
            SET ""Asset_SubCategory_Group_Description"" = @Asset_SubCategory_Group_Description,
                ""Enabled""      = @Enabled,
                ""DateModified"" = NOW(),
                ""Modifier_ID""  = @Modifier_ID
            WHERE ""Asset_SubCategory_Group_ID"" = @id",
            new { model.Asset_SubCategory_Group_Description, model.Enabled, model.Modifier_ID, id });
        return rows == 0 ? NotFound(new { error = "Asset sub-category group not found" }) : Ok(new { success = 1 });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var linkCount = await conn.ExecuteScalarAsync<int>(
            @"SELECT COUNT(1) FROM ""Const_Asset_SubCategory_Group_Link"" WHERE ""Asset_SubCategory_Group_ID"" = @id",
            new { id });
        if (linkCount > 0)
            return Conflict(new { error = $"Cannot delete — {linkCount} sub-categor{(linkCount == 1 ? "y is" : "ies are")} linked to this group. Remove the links first." });
        var rows = await conn.ExecuteAsync(
            @"DELETE FROM ""Const_Asset_SubCategory_Group"" WHERE ""Asset_SubCategory_Group_ID"" = @id", new { id });
        return rows == 0 ? NotFound(new { error = "Asset sub-category group not found" }) : Ok(new { success = 1 });
    }

    [HttpGet("export")]
    public async Task<IActionResult> Export()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var rows = await conn.QueryAsync<dynamic>(@"
            SELECT ""Asset_SubCategory_Group_ID""          AS ""gid"",
                   ""Asset_SubCategory_Group_Description"" AS ""gdesc"",
                   ""Enabled""                             AS ""enabled""
            FROM ""Const_Asset_SubCategory_Group""
            ORDER BY ""Asset_SubCategory_Group_ID""");

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Sub-Category Groups");
        ws.Cell(1, 1).Value = "ID";
        ws.Cell(1, 2).Value = "Group Description";
        ws.Cell(1, 3).Value = "Enabled";
        ws.Row(1).Style.Font.Bold = true;
        int r = 2;
        foreach (var row in rows)
        {
            ws.Cell(r, 1).Value = (int)row.gid;
            ws.Cell(r, 2).Value = (string?)row.gdesc ?? "";
            ws.Cell(r, 3).Value = (bool)row.enabled ? "Yes" : "No";
            r++;
        }
        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "AssetSubCategoryGroups_Export.xlsx");
    }

    [HttpGet("import-template")]
    public IActionResult GetTemplate()
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Sub-Category Groups");
        ws.Cell(1, 1).Value = "Group Description";
        ws.Cell(2, 1).Value = "Pump Stations";
        ws.Row(1).Style.Font.Bold = true;
        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "AssetSubCategoryGroups_Template.xlsx");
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
        var errors = new List<ImportError>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowData = new List<(int rowNum, string desc)>();

        for (int row = 2; row <= (ws.LastRowUsed()?.RowNumber() ?? 1); row++)
        {
            var desc = ws.Cell(row, 1).GetString().Trim();
            if (string.IsNullOrWhiteSpace(desc))
            {
                errors.Add(new ImportError { Row = row, Column = "Group Description", Value = desc, Message = "Required field 'Group Description' is empty" });
                continue;
            }
            if (!seen.Add(desc))
            {
                errors.Add(new ImportError { Row = row, Column = "Group Description", Value = desc, Message = $"Duplicate: '{desc}' appears more than once in the file" });
                continue;
            }
            rowData.Add((row, desc));
        }

        if (errors.Count > 0)
            return BadRequest(new ImportResult { Success = false, Errors = errors });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();

        var dbErrors = new List<ImportError>();
        await using var txn = await conn.BeginTransactionAsync();
        foreach (var (rowNum, desc) in rowData)
        {
            var exists = await conn.ExecuteScalarAsync<int>(
                @"SELECT COUNT(1) FROM ""Const_Asset_SubCategory_Group""
                  WHERE ""Asset_SubCategory_Group_Description"" ILIKE @desc",
                new { desc }, txn) > 0;
            if (exists)
            {
                dbErrors.Add(new ImportError { Row = rowNum, Column = "Group Description", Value = desc, Message = $"Duplicate: '{desc}' already exists in the database" });
                continue;
            }
            await conn.ExecuteAsync(@"
                INSERT INTO ""Const_Asset_SubCategory_Group""
                    (""Asset_SubCategory_Group_Description"", ""Enabled"", ""DateCaptured"", ""Capturer_ID"")
                VALUES (@desc, 1, NOW(), 1)", new { desc }, txn);
        }

        if (dbErrors.Count > 0)
        {
            await txn.RollbackAsync();
            return BadRequest(new ImportResult { Success = false, Errors = dbErrors });
        }
        await txn.CommitAsync();
        return Ok(new ImportResult { Success = true, Imported = rowData.Count });
    }
}
