using Microsoft.Extensions.Options;
using PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

namespace PlatinumBudget.Api.Integrations.ExternalBilling;

/// <summary>
/// Consumer data for the budget API, read straight from the EMS SQL Server through the app's own connection string
/// (<see cref="ExternalBillingOptions.ConnectionStringName"/>, "EMSDatabase" by default: an App Service connection string of type
/// SQLServer). There is no separate provider service and no HTTP hop. Everything is read-only, and failures are surfaced
/// as problems: there is deliberately no fallback to local or zero data.
/// </summary>
public sealed class ExternalConsumerDataService(
    EmsConsumerRepository repository,
    ConsumerSnapshotService snapshots,
    IOptions<ExternalBillingOptions> options,
    IConfiguration configuration)
{
    public async Task<DataEnvelope<FinancialYearDto>> GetFinancialYearsAsync(CancellationToken ct)
    {
        var muni = Municipality();
        var years = await repository.GetFinancialYearsAsync(muni, ct);
        return new DataEnvelope<FinancialYearDto>(years.Select(y =>
        {
            var start = Fmt.ParseFinancialYear(y);
            return new FinancialYearDto(y, $"{start}-07-01", $"{start + 1}-07-01", true);
        }).ToList());
    }

    public async Task<ConsumerReferenceDataDto> GetReferenceDataAsync(string financialYear, CancellationToken ct)
    {
        var (muni, _) = Scope(financialYear);
        var serviceTypes = await repository.GetServiceTypesAsync(muni, ct);
        var services = serviceTypes.OrderBy(s => s.ServiceTypeId).Select(s =>
        {
            var d = snapshots.DescribeService(s.ServiceTypeId, s.Description);
            return new ServiceReferenceDto(ConsumerSnapshotService.ServiceId(s.ServiceTypeId), d.Code, d.Name, d.Unit, d.Metered);
        }).ToList();

        return new ConsumerReferenceDataDto(
            ConsumerSnapshotService.ConsumerTypes,
            ["account"],
            [new CodeNameDto("MUNICIPALITY", "Municipality-wide")],
            ["marketValue"],
            services,
            ["measured", "estimated", "mixed", "unclassified", "noObservations", "notApplicable", "unitNotMapped"],
            ConsumerQueries.Capabilities());
    }

    public Task<ConsumerCapabilitiesDto> GetCapabilitiesAsync(string financialYear, CancellationToken ct)
    {
        Scope(financialYear);
        return Task.FromResult(ConsumerQueries.Capabilities());
    }

    public async Task<ConsumerSnapshotDto> GetCurrentSnapshotAsync(string financialYear, string? referencePeriodStart,
        string? referencePeriodEnd, CancellationToken ct)
    {
        var (muni, fy) = Scope(financialYear);
        var s = await snapshots.GetOrCreateCurrentAsync(muni, fy,
            Fmt.ParseDate(referencePeriodStart, "referencePeriodStart"),
            Fmt.ParseDate(referencePeriodEnd, "referencePeriodEnd"), ct);
        return new ConsumerSnapshotDto(s.SnapshotId, s.MunicipalityCode, s.FinancialYear,
            Fmt.Timestamp(s.AsOf), Fmt.Timestamp(s.ExpiresAt), Fmt.Date(s.ReferenceStart), Fmt.Date(s.ReferenceEnd),
            s.BillingPeriodCount, snapshots.SourceVersions(muni));
    }

    public Task<ListEnvelope<ConsumerCategoryDto>> GetCategoriesAsync(string financialYear, string snapshotId,
        ConsumerCategoryFilter? filter, string? cursor, int? pageSize, CancellationToken ct)
    {
        var snapshot = Snapshot(financialYear, snapshotId);
        var (rows, filters) = ConsumerQueries.FilterCategories(snapshot, filter);
        var page = ConsumerQueries.Page(snapshot, filters, rows, c => c.SortKey, cursor, pageSize);
        return Task.FromResult(new ListEnvelope<ConsumerCategoryDto>(page.Items.Select(c => c.Dto).ToList(), page.Meta));
    }

    /// <summary>The whole filtered list in one response so the UI never shows a partial list or derives totals from one page (spec §11).</summary>
    public Task<ListEnvelope<ConsumerCategoryDto>> GetAllCategoriesAsync(string financialYear, string snapshotId,
        ConsumerCategoryFilter? filter, CancellationToken ct)
    {
        var snapshot = Snapshot(financialYear, snapshotId);
        var (rows, _) = ConsumerQueries.FilterCategories(snapshot, filter);
        return Task.FromResult(ConsumerQueries.Everything(snapshot, rows.Select(c => c.Dto).ToList()));
    }

    public Task<ConsumerCategoryDetailDto> GetCategoryAsync(string financialYear, string snapshotId, string consumerCategoryId,
        CancellationToken ct)
    {
        var snapshot = Snapshot(financialYear, snapshotId);
        var c = ConsumerQueries.FindCategory(snapshot, consumerCategoryId);
        return Task.FromResult(new ConsumerCategoryDetailDto(c.Dto, c.Classification, snapshot.SnapshotId, c.SourceUpdatedAt));
    }

    public Task<ListEnvelope<ConsumerServiceDto>> GetAllCategoryServicesAsync(string financialYear, string snapshotId,
        string consumerCategoryId, string? serviceCategoryId, CancellationToken ct)
    {
        var snapshot = Snapshot(financialYear, snapshotId);
        var category = ConsumerQueries.FindCategory(snapshot, consumerCategoryId);
        var rows = ConsumerQueries.FilterServices(category, serviceCategoryId);
        return Task.FromResult(ConsumerQueries.Everything(snapshot, rows.Select(r => r.Dto).ToList()));
    }

    public Task<ConsumerSummaryDto> GetSummaryAsync(string financialYear, string snapshotId, ConsumerCategoryFilter? filter,
        CancellationToken ct)
    {
        var snapshot = Snapshot(financialYear, snapshotId);
        var (rows, filters) = ConsumerQueries.FilterCategories(snapshot, filter);
        return Task.FromResult(ConsumerQueries.Summarize(snapshot, rows, filters));
    }

    /// <summary>Bill projection depends on the tariff and rebate contracts, which don't exist yet; no bill is returned rather than a zero or estimate.</summary>
    public Task<object> GetProjectedBillsAsync(string financialYear, string snapshotId, string consumerCategoryId, CancellationToken ct)
    {
        ConsumerQueries.FindCategory(Snapshot(financialYear, snapshotId), consumerCategoryId);
        throw new ApiProblemException(501, "BILL_CALCULATION_NOT_AVAILABLE", "Not implemented",
            "Projected bills depend on the Service Categories & Tariffs and Rebates contracts, which are not implemented yet. " +
            "No bill is returned rather than a zero or estimated one.");
    }

    private ConsumerSnapshot Snapshot(string financialYear, string snapshotId)
    {
        var (muni, fy) = Scope(financialYear);
        return snapshots.Get(snapshotId, muni, fy);
    }

    private (string Municipality, string FinancialYear) Scope(string? financialYear)
    {
        var muni = Municipality();
        var fy = financialYear?.Trim() ?? string.Empty;
        if (fy.Length == 0)
            throw ApiProblemException.BadRequest("FINANCIAL_YEAR_REQUIRED", "financialYear is required.",
                new FieldError("financialYear", "Required, e.g. 2026/2027."));
        Fmt.ParseFinancialYear(fy);
        return (muni, fy);
    }

    /// <summary>The configured municipality, after confirming the EMS connection string exists, so a missing setting is a clear 503 and not a stack trace.</summary>
    private string Municipality()
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.MunicipalityCode))
            throw NotConfigured("Set ExternalBilling__MunicipalityCode (for example GRG).");
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(o.ConnectionStringName)))
            throw NotConfigured($"The connection string '{o.ConnectionStringName}' is not set on this app. " +
                                "Add it under Environment variables > Connection strings (type SQLServer).");
        return o.MunicipalityCode.Trim();
    }

    private static ApiProblemException NotConfigured(string detail) =>
        new(503, "PROVIDER_NOT_CONFIGURED", "Consumer data source not configured", detail);
}
