using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using PlatinumBudget.Api.Integrations.ExternalBilling;
using PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

namespace PlatinumBudget.Api.Controllers;

/// <summary>
/// Backend for the Consumer Data / Consumer Categories page. Data is read directly from the EMS SQL Server through the app's
/// "EMSDatabase" connection string (Angular UI -> this controller -> EMS). The municipality is fixed server-side. Failures are
/// returned as problem+json; there is deliberately no fallback to the local ConsumerCategories tables.
/// </summary>
[ApiController]
[Route("api/billing-budget/external")]
public sealed class ExternalConsumerDataController(ExternalConsumerDataService service, ILogger<ExternalConsumerDataController> logger)
    : ControllerBase
{
    [HttpGet("financial-years")]
    public Task<IActionResult> FinancialYears(CancellationToken ct) =>
        Call(() => service.GetFinancialYearsAsync(ct));

    [HttpGet("consumer-reference-data")]
    public Task<IActionResult> ReferenceData([FromQuery] string financialYear, CancellationToken ct) =>
        Call(() => service.GetReferenceDataAsync(financialYear, ct));

    [HttpGet("consumer-capabilities")]
    public Task<IActionResult> Capabilities([FromQuery] string financialYear, CancellationToken ct) =>
        Call(() => service.GetCapabilitiesAsync(financialYear, ct));

    [HttpGet("consumer-snapshots/current")]
    public Task<IActionResult> CurrentSnapshot([FromQuery] string financialYear, [FromQuery] string? referencePeriodStart,
        [FromQuery] string? referencePeriodEnd, CancellationToken ct) =>
        Call(() => service.GetCurrentSnapshotAsync(financialYear, referencePeriodStart, referencePeriodEnd, ct));

    /// <summary>One page, ordered by category, with an opaque cursor.</summary>
    [HttpGet("consumer-categories")]
    public Task<IActionResult> Categories([FromQuery] string financialYear, [FromQuery] string snapshotId,
        [FromQuery] ConsumerCategoryFilter filter, [FromQuery] string? cursor, [FromQuery] int? pageSize, CancellationToken ct) =>
        Call(() => service.GetCategoriesAsync(financialYear, snapshotId, filter, cursor, pageSize, ct));

    /// <summary>Every row of the filtered list, for the current table UI.</summary>
    [HttpGet("consumer-categories/all")]
    public Task<IActionResult> AllCategories([FromQuery] string financialYear, [FromQuery] string snapshotId,
        [FromQuery] ConsumerCategoryFilter filter, CancellationToken ct) =>
        Call(() => service.GetAllCategoriesAsync(financialYear, snapshotId, filter, ct));

    [HttpGet("consumer-categories/{consumerCategoryId}")]
    public Task<IActionResult> Category(string consumerCategoryId, [FromQuery] string financialYear, [FromQuery] string snapshotId,
        CancellationToken ct) =>
        Call(() => service.GetCategoryAsync(financialYear, snapshotId, consumerCategoryId, ct));

    /// <summary>All service memberships and consumption for one category.</summary>
    [HttpGet("consumer-categories/{consumerCategoryId}/services")]
    public Task<IActionResult> CategoryServices(string consumerCategoryId, [FromQuery] string financialYear,
        [FromQuery] string snapshotId, [FromQuery] string? serviceCategoryId, CancellationToken ct) =>
        Call(() => service.GetAllCategoryServicesAsync(financialYear, snapshotId, consumerCategoryId, serviceCategoryId, ct));

    [HttpGet("consumer-summary")]
    public Task<IActionResult> Summary([FromQuery] string financialYear, [FromQuery] string snapshotId,
        [FromQuery] ConsumerCategoryFilter filter, CancellationToken ct) =>
        Call(() => service.GetSummaryAsync(financialYear, snapshotId, filter, ct));

    [HttpGet("consumer-categories/{consumerCategoryId}/projected-bills")]
    public Task<IActionResult> ProjectedBills(string consumerCategoryId, [FromQuery] string financialYear, [FromQuery] string snapshotId,
        [FromQuery] string? billingPeriodStart, [FromQuery] string? billingPeriodEnd,
        [FromQuery] string? tariffScenarioId, [FromQuery] string? tariffScenarioVersion, CancellationToken ct) =>
        Call(() => service.GetProjectedBillsAsync(financialYear, snapshotId, consumerCategoryId, ct));

    private async Task<IActionResult> Call<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (ApiProblemException ex)
        {
            return ProblemResult(ex.Status, ex.Code, ex.Title, ex.Message, ex.Errors);
        }
        catch (SqlException ex)
        {
            // The EMS database could not be queried: never fall back to empty or zero data (spec §1).
            logger.LogError(ex, "EMS consumer-data query failed. TraceId={TraceId}", HttpContext.TraceIdentifier);
            return ProblemResult(503, "SOURCE_UNAVAILABLE", "Source unavailable",
                "The EMS billing database could not be queried. Retry later.", null);
        }
    }

    private ObjectResult ProblemResult(int status, string code, string title, string detail, IReadOnlyList<FieldError>? errors)
    {
        if (status == 503) Response.Headers.RetryAfter = "30";
        var body = new Dictionary<string, object?>
        {
            ["type"] = $"https://platinum.inzalo/problems/{code.ToLowerInvariant().Replace('_', '-')}",
            ["title"] = title,
            ["status"] = status,
            ["detail"] = detail,
            ["code"] = code,
            ["correlationId"] = HttpContext.TraceIdentifier,
            ["source"] = "externalBilling",
        };
        if (errors is { Count: > 0 }) body["errors"] = errors;
        return new ObjectResult(body) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
