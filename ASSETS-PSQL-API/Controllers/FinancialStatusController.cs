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
[Route("api/financial-statuses")]
[AdminAuthorize]
public class FinancialStatusController : ControllerBase
{
    private readonly DbConnectionFactory _db;

    public FinancialStatusController(DbConnectionFactory db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var items = await conn.QueryAsync<dynamic>(@"
            SELECT ""FinStatusID"" AS ""finStatusId"",
                   ""FinancialStatusDesc"" AS ""financialStatusDesc"",
                   ""Enabled"" AS ""enabled""
            FROM ""AssetConfig_FinancialStatus""
            ORDER BY ""FinancialStatusDesc""");
        return Ok(items);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var item = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""FinStatusID"" AS ""finStatusId"",
                   ""FinancialStatusDesc"" AS ""financialStatusDesc"",
                   ""Enabled"" AS ""enabled""
            FROM ""AssetConfig_FinancialStatus""
            WHERE ""FinStatusID"" = @id", new { id });
        return item is null ? NotFound(new { error = "Financial status not found" }) : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] FinancialStatus model)
    {
        var description = model.FinancialStatusDesc?.Trim();
        if (string.IsNullOrWhiteSpace(description))
            return BadRequest(new { error = "Financial Status is required" });
        if (description.Length > 50)
            return BadRequest(new { error = "Financial Status cannot exceed 50 characters" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        await using var transaction = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(@"LOCK TABLE ""AssetConfig_FinancialStatus"" IN EXCLUSIVE MODE", transaction: transaction);
        var duplicate = await conn.ExecuteScalarAsync<int>(
            @"SELECT COUNT(1) FROM ""AssetConfig_FinancialStatus"" WHERE ""FinancialStatusDesc"" ILIKE @description",
            new { description }, transaction) > 0;
        if (duplicate)
        {
            await transaction.RollbackAsync();
            return Conflict(new { error = $"Financial status '{description}' already exists" });
        }

        await PrepareSerialSequenceAsync(conn, transaction);
        var id = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""AssetConfig_FinancialStatus"" (""FinancialStatusDesc"", ""Enabled"", ""CreatedByID"", ""CreatedDate"")
            VALUES (@description, @enabled, @createdById, NOW())
            RETURNING ""FinStatusID""",
            new { description, enabled = model.Enabled, createdById = this.GetCapturerId() }, transaction);
        await transaction.CommitAsync();
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] FinancialStatus model)
    {
        var description = model.FinancialStatusDesc?.Trim();
        if (string.IsNullOrWhiteSpace(description))
            return BadRequest(new { error = "Financial Status is required" });
        if (description.Length > 50)
            return BadRequest(new { error = "Financial Status cannot exceed 50 characters" });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var duplicate = await conn.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM ""AssetConfig_FinancialStatus""
            WHERE ""FinancialStatusDesc"" ILIKE @description
              AND ""FinStatusID"" <> @id", new { description, id }) > 0;
        if (duplicate) return Conflict(new { error = $"Financial status '{description}' already exists" });

        var rows = await conn.ExecuteAsync(@"
            UPDATE ""AssetConfig_FinancialStatus""
            SET ""FinancialStatusDesc"" = @description,
                ""Enabled"" = @enabled,
                ""ModifiedByID"" = @modifiedById,
                ""ModiefiedDate"" = NOW()
            WHERE ""FinStatusID"" = @id",
            new { description, enabled = model.Enabled, modifiedById = model.ModifiedByID, id });
        return rows == 0 ? NotFound(new { error = "Financial status not found" }) : Ok(new { success = 1 });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var references = await conn.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM ""Asset_Register_Items""
            WHERE ""Financial_Status_ID"" = @id", new { id });
        if (references > 0)
            return Conflict(new { error = "Cannot delete this Financial Status because it is referenced by asset register items." });

        var rows = await conn.ExecuteAsync(
            @"DELETE FROM ""AssetConfig_FinancialStatus"" WHERE ""FinStatusID"" = @id", new { id });
        return rows == 0 ? NotFound(new { error = "Financial status not found" }) : Ok(new { success = 1 });
    }

    [HttpGet("export")]
    public async Task<IActionResult> Export()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var rows = await conn.QueryAsync<dynamic>(@"
            SELECT ""FinStatusID"" AS ""id"",
                   ""FinancialStatusDesc"" AS ""description"",
                   ""Enabled"" AS ""enabled""
            FROM ""AssetConfig_FinancialStatus""
            ORDER BY ""FinancialStatusDesc""");

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Financial Statuses");
        ws.Cell(1, 1).Value = "ID";
        ws.Cell(1, 2).Value = "Financial Status";
        ws.Cell(1, 3).Value = "Enabled";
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
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "FinancialStatuses_Export.xlsx");
    }

    [HttpGet("import-template")]
    public IActionResult GetTemplate()
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Financial Statuses");
        ws.Cell(1, 1).Value = "Financial Status";
        ws.Cell(2, 1).Value = "Under Depreciation";
        ws.Row(1).Style.Font.Bold = true;
        ws.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "FinancialStatuses_Template.xlsx");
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
        var rows = new List<(int rowNumber, string description)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var rowNumber = 2; rowNumber <= ws.LastRowUsed()?.RowNumber(); rowNumber++)
        {
            var description = ws.Cell(rowNumber, 1).GetString().Trim();
            if (string.IsNullOrWhiteSpace(description))
            {
                errors.Add(new ImportError { Row = rowNumber, Column = "Financial Status", Value = description, Message = "Required field 'Financial Status' is empty" });
            }
            else if (description.Length > 50)
            {
                errors.Add(new ImportError { Row = rowNumber, Column = "Financial Status", Value = description, Message = "Financial Status cannot exceed 50 characters" });
            }
            else if (!seen.Add(description))
            {
                errors.Add(new ImportError { Row = rowNumber, Column = "Financial Status", Value = description, Message = $"Duplicate: 'Financial Status' value in file: '{description}'" });
            }
            else
            {
                rows.Add((rowNumber, description));
            }
        }
        if (errors.Count > 0) return BadRequest(new ImportResult { Success = false, Errors = errors });

        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        await using var transaction = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(@"LOCK TABLE ""AssetConfig_FinancialStatus"" IN EXCLUSIVE MODE", transaction: transaction);
        foreach (var (rowNumber, description) in rows)
        {
            var exists = await conn.ExecuteScalarAsync<int>(
                @"SELECT COUNT(1) FROM ""AssetConfig_FinancialStatus"" WHERE ""FinancialStatusDesc"" ILIKE @description",
                new { description }, transaction) > 0;
            if (exists)
            {
                errors.Add(new ImportError { Row = rowNumber, Column = "Financial Status", Value = description, Message = $"Duplicate: Financial Status '{description}' already exists" });
            }
        }
        if (errors.Count > 0)
        {
            await transaction.RollbackAsync();
            return BadRequest(new ImportResult { Success = false, Errors = errors });
        }

        await PrepareSerialSequenceAsync(conn, transaction);
        foreach (var (_, description) in rows)
        {
            await conn.ExecuteAsync(@"
                INSERT INTO ""AssetConfig_FinancialStatus"" (""FinancialStatusDesc"", ""Enabled"", ""CreatedDate"")
                VALUES (@description, 1, NOW())", new { description }, transaction);
        }
        await transaction.CommitAsync();
        return Ok(new ImportResult { Success = true, Imported = rows.Count });
    }

    private static async Task PrepareSerialSequenceAsync(IDbConnection conn, IDbTransaction transaction)
    {
        const string sequenceSql = @"
            SELECT nextval(pg_get_serial_sequence('""AssetConfig_FinancialStatus""', 'FinStatusID'))";
        var candidateId = await conn.ExecuteScalarAsync<long>(sequenceSql, transaction: transaction);
        var highestExistingId = await conn.ExecuteScalarAsync<int>(
            @"SELECT COALESCE(MAX(""FinStatusID""), 0) FROM ""AssetConfig_FinancialStatus""",
            transaction: transaction);

        if (candidateId > highestExistingId) return;

        await conn.ExecuteAsync(@"
            SELECT setval(
                pg_get_serial_sequence('""AssetConfig_FinancialStatus""', 'FinStatusID'),
                @highestExistingId,
                true)",
            new { highestExistingId },
            transaction);
    }
}