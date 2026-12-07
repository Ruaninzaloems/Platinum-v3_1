using AssetManagement.Data;
using AssetManagement.Filters;
using AssetManagement.Helpers;
using AssetManagement.Models;
using AssetManagement.Services;
using ClosedXML.Excel;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using System.Data;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/asset-found-statuses")]
public class AssetFoundStatusController : ControllerBase
{
    private readonly DbConnectionFactory _db;
    public AssetFoundStatusController(DbConnectionFactory db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] bool? activeOnly)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var sql = @"
            SELECT ""AssetFoundStatus_ID"" AS ""assetFoundStatusId"",
                   ""AssetFoundStatusDesc"" AS ""assetFoundStatusDesc"",
                   ""Enabled"" AS ""enabled"",
                   ""DateCaptured"" AS ""dateCaptured"",
                   ""DateModified"" AS ""dateModified""
            FROM ""Const_AssetFoundStatus""
            WHERE (@activeOnly = FALSE OR ""Enabled"" = 1)
            ORDER BY ""AssetFoundStatusDesc""";
        return Ok(await conn.QueryAsync<dynamic>(sql, new { activeOnly = activeOnly == true }));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var item = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""AssetFoundStatus_ID"" AS ""assetFoundStatusId"",
                   ""AssetFoundStatusDesc"" AS ""assetFoundStatusDesc"",
                   ""Enabled"" AS ""enabled"",
                   ""DateCaptured"" AS ""dateCaptured"",
                   ""DateModified"" AS ""dateModified""
            FROM ""Const_AssetFoundStatus"" WHERE ""AssetFoundStatus_ID"" = @id", new { id });
        return item is null ? NotFound(new { error = "Asset found status not found" }) : Ok(item);
    }

    [HttpPost]
    [AdminAuthorize]
    public async Task<IActionResult> Create([FromBody] AssetFoundStatus model)
    {
        var description = model.AssetFoundStatusDesc?.Trim();
        var validation = ValidateDescription(description);
        if (validation != null) return BadRequest(new { error = validation });
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        await using var transaction = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(@"LOCK TABLE ""Const_AssetFoundStatus"" IN EXCLUSIVE MODE", transaction: transaction);
        if (await Exists(conn, description!, null, transaction))
        {
            await transaction.RollbackAsync();
            return Conflict(new { error = $"Asset found status '{description}' already exists" });
        }
        var id = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Const_AssetFoundStatus"" (""AssetFoundStatusDesc"", ""Enabled"", ""CapturerID"", ""DateCaptured"")
            VALUES (@description, @enabled, @capturerId, NOW())
            RETURNING ""AssetFoundStatus_ID""",
            new { description, enabled = model.Enabled == 0 ? 0 : 1, capturerId = this.GetCapturerId() }, transaction);
        await transaction.CommitAsync();
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPut("{id:int}")]
    [AdminAuthorize]
    public async Task<IActionResult> Update(int id, [FromBody] AssetFoundStatus model)
    {
        var description = model.AssetFoundStatusDesc?.Trim();
        var validation = ValidateDescription(description);
        if (validation != null) return BadRequest(new { error = validation });
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        await using var transaction = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(@"LOCK TABLE ""Const_AssetFoundStatus"" IN EXCLUSIVE MODE", transaction: transaction);
        if (await Exists(conn, description!, id, transaction))
        {
            await transaction.RollbackAsync();
            return Conflict(new { error = $"Asset found status '{description}' already exists" });
        }
        var oldDescription = await conn.ExecuteScalarAsync<string?>(@"
            SELECT ""AssetFoundStatusDesc"" FROM ""Const_AssetFoundStatus""
            WHERE ""AssetFoundStatus_ID"" = @id", new { id }, transaction);
        if (oldDescription is null)
        {
            await transaction.RollbackAsync();
            return NotFound(new { error = "Asset found status not found" });
        }
        await conn.ExecuteAsync(@"
            UPDATE ""Const_AssetFoundStatus""
            SET ""AssetFoundStatusDesc"" = @description, ""Enabled"" = @enabled,
                ""ModifierID"" = @modifiedById, ""DateModified"" = NOW()
            WHERE ""AssetFoundStatus_ID"" = @id",
            new { description, enabled = model.Enabled == 0 ? 0 : 1, modifiedById = model.ModifiedByID, id }, transaction);
        await conn.ExecuteAsync(@"
            UPDATE ""Asset_VerificationRegisterItem""
            SET ""Asset_Found"" = @description
            WHERE ""Asset_Found"" = @oldDescription",
            new { description, oldDescription }, transaction);
        await transaction.CommitAsync();
        return Ok(new { success = 1 });
    }

    [HttpDelete("{id:int}")]
    [AdminAuthorize]
    public async Task<IActionResult> Delete(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var item = await conn.QueryFirstOrDefaultAsync<AssetFoundStatusDeleteRow>(
            @"SELECT ""AssetFoundStatusDesc"" AS ""Description"", ""SystemCode""
              FROM ""Const_AssetFoundStatus""
              WHERE ""AssetFoundStatus_ID"" = @id", new { id });
        if (item is null) return NotFound(new { error = "Asset found status not found" });
        if (!string.IsNullOrWhiteSpace(item.SystemCode))
            return Conflict(new { error = "Built-in Asset Found Status values cannot be deleted. They can be renamed or made inactive." });
        var references = await conn.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1) FROM ""Asset_VerificationRegisterItem""
            WHERE ""Asset_Found"" = @description", new { description = item.Description });
        if (references > 0)
            return Conflict(new { error = "Cannot delete this Asset Found Status because it is referenced by verification items." });
        await conn.ExecuteAsync(@"DELETE FROM ""Const_AssetFoundStatus"" WHERE ""AssetFoundStatus_ID"" = @id", new { id });
        return Ok(new { success = 1 });
    }

    private sealed class AssetFoundStatusDeleteRow
    {
        public string Description { get; set; } = string.Empty;
        public string? SystemCode { get; set; }
    }

    [HttpGet("export")]
    [AdminAuthorize]
    public async Task<IActionResult> Export()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var rows = await conn.QueryAsync<dynamic>(@"
            SELECT ""AssetFoundStatus_ID"" AS ""id"", ""AssetFoundStatusDesc"" AS ""description"", ""Enabled"" AS ""enabled""
            FROM ""Const_AssetFoundStatus"" ORDER BY ""AssetFoundStatusDesc""");
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Asset Found Statuses");
        ws.Cell(1, 1).Value = "ID"; ws.Cell(1, 2).Value = "Asset Found Status"; ws.Cell(1, 3).Value = "Enabled";
        ws.Row(1).Style.Font.Bold = true;
        var rowNumber = 2;
        foreach (var row in rows)
        {
            ws.Cell(rowNumber, 1).Value = (int)row.id;
            ws.Cell(rowNumber, 2).Value = (string?)row.description ?? "";
            ws.Cell(rowNumber, 3).Value = (int)row.enabled == 1 ? "Yes" : "No";
            rowNumber++;
        }
        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream(); workbook.SaveAs(stream); stream.Position = 0;
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "AssetFoundStatuses_Export.xlsx");
    }

    [HttpGet("import-template")]
    [AdminAuthorize]
    public IActionResult GetTemplate()
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Asset Found Statuses");
        ws.Cell(1, 1).Value = "Asset Found Status"; ws.Cell(1, 2).Value = "Enabled";
        ws.Cell(2, 1).Value = "Newly Added Asset"; ws.Cell(2, 2).Value = "Yes";
        ws.Row(1).Style.Font.Bold = true; ws.Columns().AdjustToContents();
        using var stream = new MemoryStream(); workbook.SaveAs(stream); stream.Position = 0;
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "AssetFoundStatuses_Template.xlsx");
    }

    [HttpPost("import")]
    [AdminAuthorize]
    public async Task<IActionResult> Import(IFormFile file)
    {
        var validation = ImportHelper.ValidateFile(file);
        if (validation != null) return BadRequest(validation);
        using var stream = new MemoryStream(); await file.CopyToAsync(stream); stream.Position = 0;
        using var workbook = new XLWorkbook(stream); var ws = workbook.Worksheets.First();
        var errors = new List<ImportError>();
        var rows = new List<(int row, string description, int enabled)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (var row = 2; row <= lastRow; row++)
        {
            var description = ws.Cell(row, 1).GetString().Trim();
            var enabledText = ws.Cell(row, 2).GetString().Trim();
            var enabled = ParseEnabled(enabledText, out var enabledValid);
            if (string.IsNullOrWhiteSpace(description))
                errors.Add(new ImportError { Row = row, Column = "Asset Found Status", Value = description, Message = "Required field 'Asset Found Status' is empty" });
            else if (description.Length > 50)
                errors.Add(new ImportError { Row = row, Column = "Asset Found Status", Value = description, Message = "Asset Found Status cannot exceed 50 characters" });
            else if (!seen.Add(description))
                errors.Add(new ImportError { Row = row, Column = "Asset Found Status", Value = description, Message = $"Duplicate value in file: '{description}'" });
            else if (!enabledValid)
                errors.Add(new ImportError { Row = row, Column = "Enabled", Value = enabledText, Message = "Enabled must be Yes, No, Active, Inactive, 1, or 0" });
            else rows.Add((row, description, enabled));
        }
        if (errors.Count > 0) return BadRequest(new ImportResult { Success = false, Errors = errors });
        await using var conn = _db.CreateConnection(); await conn.OpenAsync();
        await using var transaction = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(@"LOCK TABLE ""Const_AssetFoundStatus"" IN EXCLUSIVE MODE", transaction: transaction);
        foreach (var (row, description, _) in rows)
            if (await Exists(conn, description, null, transaction))
                errors.Add(new ImportError { Row = row, Column = "Asset Found Status", Value = description, Message = $"Duplicate: Asset Found Status '{description}' already exists" });
        if (errors.Count > 0) { await transaction.RollbackAsync(); return BadRequest(new ImportResult { Success = false, Errors = errors }); }
        foreach (var (_, description, enabled) in rows)
            await conn.ExecuteAsync(@"INSERT INTO ""Const_AssetFoundStatus"" (""AssetFoundStatusDesc"", ""Enabled"", ""DateCaptured"") VALUES (@description, @enabled, NOW())",
                new { description, enabled }, transaction);
        await transaction.CommitAsync();
        return Ok(new ImportResult { Success = true, Imported = rows.Count });
    }

    private static string? ValidateDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? "Asset Found Status is required" :
        description.Length > 50 ? "Asset Found Status cannot exceed 50 characters" : null;

    private static Task<bool> Exists(IDbConnection conn, string description, int? id, IDbTransaction transaction) =>
        conn.ExecuteScalarAsync<int>(@"SELECT COUNT(1) FROM ""Const_AssetFoundStatus"" WHERE ""AssetFoundStatusDesc"" ILIKE @description AND (@id IS NULL OR ""AssetFoundStatus_ID"" <> @id)",
            new { description, id }, transaction).ContinueWith(t => t.Result > 0);

    private static int ParseEnabled(string value, out bool valid)
    {
        if (string.IsNullOrWhiteSpace(value)) { valid = true; return 1; }
        if (value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value.Equals("active", StringComparison.OrdinalIgnoreCase) || value == "1") { valid = true; return 1; }
        if (value.Equals("no", StringComparison.OrdinalIgnoreCase) || value.Equals("inactive", StringComparison.OrdinalIgnoreCase) || value == "0") { valid = true; return 0; }
        valid = false; return 1;
    }
}