using Assets.PermissionCatalogue;
using Microsoft.AspNetCore.Mvc;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/permission-catalogue")]
public sealed class PermissionCatalogueController(PermissionCatalogueService catalogue) : ControllerBase
{
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    [HttpGet]
    public Task<IActionResult> GetPermissions(
        [FromQuery] int? moduleId = null,
        [FromQuery] int? roleId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25)
    {
        if (!ModelState.IsValid) return Task.FromResult<IActionResult>(InvalidQuery());
        return Run(() => catalogue.GetPermissionsAsync(moduleId, roleId, page, pageSize));
    }

    [HttpGet("modules")]
    public Task<IActionResult> GetModules() => Run(() => catalogue.GetModulesAsync());

    [HttpGet("roles")]
    public Task<IActionResult> GetRoles() => Run(() => catalogue.GetRolesAsync());

    [HttpGet("export")]
    public Task<IActionResult> Export([FromQuery] int? moduleId = null, [FromQuery] int? roleId = null)
    {
        if (!ModelState.IsValid) return Task.FromResult<IActionResult>(InvalidQuery());
        return Run(() => catalogue.ExportAsync(moduleId, roleId),
            bytes => File(bytes, ExcelContentType, "PermissionCatalogue_Export.xlsx"));
    }

    [HttpGet("import-template")]
    public Task<IActionResult> GetImportTemplate() =>
        Run(() => catalogue.CreateTemplateAsync(),
            bytes => File(bytes, ExcelContentType, "PermissionCatalogue_Template.xlsx"));

    [HttpPost("import")]
    [RequestSizeLimit(PermissionCatalogueWorkbookFormat.MaximumFileBytes + 1024 * 1024)]
    public Task<IActionResult> Import([FromForm] IFormFile? file)
    {
        if (file is null || file.Length == 0)
            return Task.FromResult<IActionResult>(BadRequest(new
            {
                error = "A permission catalogue .xlsx file is required.",
                errors = new[] { "Select a non-empty .xlsx workbook." }
            }));
        if (!string.Equals(Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult<IActionResult>(BadRequest(new
            {
                error = "The uploaded file must be a permission catalogue .xlsx workbook.",
                errors = new[] { "Only .xlsx files are accepted." }
            }));
        if (file.Length > PermissionCatalogueWorkbookFormat.MaximumFileBytes)
            return Task.FromResult<IActionResult>(BadRequest(new
            {
                error = "The uploaded workbook exceeds the permitted file size.",
                errors = new[] { $"The file cannot exceed {PermissionCatalogueWorkbookFormat.MaximumFileBytes / (1024 * 1024)} MB." }
            }));

        return Run(async () =>
        {
            await using var stream = new MemoryStream((int)file.Length);
            await file.CopyToAsync(stream);
            return await catalogue.ImportAsync(stream.ToArray());
        });
    }

    private Task<IActionResult> Run<T>(Func<Task<T>> operation, Func<T, IActionResult>? response = null) =>
        ExecuteAsync(operation, response);

    private async Task<IActionResult> ExecuteAsync<T>(Func<Task<T>> operation, Func<T, IActionResult>? response)
    {
        try
        {
            var result = await operation();
            return response is null ? Ok(result) : response(result);
        }
        catch (PermissionCatalogueException ex)
        {
            return StatusCode(ex.StatusCode, new { error = ex.Message, errors = ex.Errors });
        }
        catch
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Permission catalogue is temporarily unavailable.",
                errors = new[] { "The catalogue database operation could not be completed." }
            });
        }
    }

    private IActionResult InvalidQuery() => BadRequest(new
    {
        error = "The permission catalogue query is invalid.",
        errors = ModelState.Values.SelectMany(value => value.Errors)
            .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage) ? "A query parameter is invalid." : error.ErrorMessage)
            .ToArray()
    });
}