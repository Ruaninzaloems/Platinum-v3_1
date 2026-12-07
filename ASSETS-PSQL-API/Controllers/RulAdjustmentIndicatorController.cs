using Microsoft.AspNetCore.Mvc;
using Dapper;
using AssetManagement.Data;
using AssetManagement.Models;
using AssetManagement.Services;
using ClosedXML.Excel;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/rul-adjustment-indicators")]
public class RulAdjustmentIndicatorController : ControllerBase
{
    private readonly DbConnectionFactory _db;

    public RulAdjustmentIndicatorController(DbConnectionFactory db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var items = await conn.QueryAsync<RulAdjustmentIndicator>(
            @"SELECT * FROM ""Const_Asset_RULAdjustmentIndicators"" ORDER BY ""RULAdjustmentIndicator_ID""");
        return Ok(items);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var item = await conn.QueryFirstOrDefaultAsync<RulAdjustmentIndicator>(
            @"SELECT * FROM ""Const_Asset_RULAdjustmentIndicators"" WHERE ""RULAdjustmentIndicator_ID"" = @id", new { id });
        return item is null ? NotFound(new { error = "RUL Adjustment Indicator not found" }) : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] RulAdjustmentIndicator model)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var dup = await conn.ExecuteScalarAsync<int>(
            @"SELECT COUNT(1) FROM ""Const_Asset_RULAdjustmentIndicators"" WHERE ""Description"" ILIKE @Description",
            new { model.Description }) > 0;
        if (dup) return Conflict(new { error = $"RUL Adjustment Indicator '{model.Description}' already exists" });
        var id = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Const_Asset_RULAdjustmentIndicators"" (""Description"", ""Enabled"", ""DateCaptured"", ""CapturerID"")
            VALUES (@Description, @Enabled, NOW(), @CapturerID)
            RETURNING ""RULAdjustmentIndicator_ID""", model);
        model.RULAdjustmentIndicator_ID = id;
        return CreatedAtAction(nameof(GetById), new { id }, model);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] RulAdjustmentIndicator model)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var dup = await conn.ExecuteScalarAsync<int>(
            @"SELECT COUNT(1) FROM ""Const_Asset_RULAdjustmentIndicators"" WHERE ""Description"" ILIKE @Description AND ""RULAdjustmentIndicator_ID"" <> @id",
            new { model.Description, id }) > 0;
        if (dup) return Conflict(new { error = $"RUL Adjustment Indicator '{model.Description}' already exists" });
        var rows = await conn.ExecuteAsync(@"
            UPDATE ""Const_Asset_RULAdjustmentIndicators""
            SET ""Description"" = @Description, ""Enabled"" = @Enabled
            WHERE ""RULAdjustmentIndicator_ID"" = @id",
            new { model.Description, model.Enabled, id });
        return rows == 0 ? NotFound(new { error = "RUL Adjustment Indicator not found" }) : Ok(new { success = 1 });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var rows = await conn.ExecuteAsync(
            @"DELETE FROM ""Const_Asset_RULAdjustmentIndicators"" WHERE ""RULAdjustmentIndicator_ID"" = @id", new { id });
        return rows == 0 ? NotFound(new { error = "RUL Adjustment Indicator not found" }) : Ok(new { success = 1 });
    }

    [HttpGet("import-template")]
    public IActionResult GetTemplate()
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("RUL Adjustment Indicators");
        ws.Cell(1, 1).Value = "Description";
        ws.Cell(2, 1).Value = "Example Indicator";
        ws.Row(1).Style.Font.Bold = true;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "RULAdjustmentIndicators_Template.xlsx");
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
        var rowNums = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int r = 2; r <= ws.LastRowUsed()?.RowNumber(); r++)
        {
            var val = ws.Cell(r, 1).GetString().Trim();
            if (string.IsNullOrWhiteSpace(val))
            {
                errors.Add(new ImportError { Row = r, Column = "Description", Value = val, Message = "Required field is empty" });
                continue;
            }
            if (!seen.Add(val))
            {
                errors.Add(new ImportError { Row = r, Column = "Description", Value = val, Message = $"Duplicate: 'Description' value '{val}' in file" });
                continue;
            }
            rows.Add(val);
            rowNums[val] = r;
        }

        if (errors.Count > 0)
            return BadRequest(new ImportResult { Success = false, Errors = errors });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var dbErrors = new List<ImportError>();
        await using var txn = await conn.BeginTransactionAsync();

        foreach (var val in rows)
        {
            var exists = await conn.ExecuteScalarAsync<int>(
                @"SELECT COUNT(1) FROM ""Const_Asset_RULAdjustmentIndicators"" WHERE ""Description"" ILIKE @val",
                new { val }, txn) > 0;
            if (exists)
            {
                dbErrors.Add(new ImportError { Row = rowNums.TryGetValue(val, out var rn) ? rn : 0, Column = "Description", Value = val, Message = $"Duplicate: '{val}' already exists in the database" });
                continue;
            }
            await conn.ExecuteAsync(@"
                INSERT INTO ""Const_Asset_RULAdjustmentIndicators"" (""Description"", ""Enabled"", ""DateCaptured"", ""CapturerID"")
                VALUES (@val, 1, NOW(), 1)", new { val }, txn);
        }

        if (dbErrors.Count > 0)
        {
            await txn.RollbackAsync();
            return BadRequest(new ImportResult { Success = false, Errors = dbErrors });
        }
        await txn.CommitAsync();
        return Ok(new ImportResult { Success = true, Imported = rows.Count });
    }

    [HttpGet("export")]
    public async Task<IActionResult> Export()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var items = (await conn.QueryAsync<RulAdjustmentIndicator>(
            @"SELECT * FROM ""Const_Asset_RULAdjustmentIndicators"" ORDER BY ""RULAdjustmentIndicator_ID""")).ToList();

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("RUL Adjustment Indicators");
        ws.Cell(1, 1).Value = "ID";
        ws.Cell(1, 2).Value = "Description";
        ws.Cell(1, 3).Value = "Enabled";
        ws.Row(1).Style.Font.Bold = true;
        for (int i = 0; i < items.Count; i++)
        {
            ws.Cell(i + 2, 1).Value = items[i].RULAdjustmentIndicator_ID;
            ws.Cell(i + 2, 2).Value = items[i].Description ?? "";
            ws.Cell(i + 2, 3).Value = items[i].Enabled == 1 ? "Active" : "Inactive";
        }
        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "RULAdjustmentIndicators_Export.xlsx");
    }
}
