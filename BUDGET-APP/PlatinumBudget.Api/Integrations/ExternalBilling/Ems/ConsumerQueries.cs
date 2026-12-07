namespace PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

public sealed record DataEnvelope<T>(IReadOnlyList<T> Data);

public sealed record PageResult<T>(List<T> Items, ListMeta Meta);

/// <summary>
/// Filtering, paging and summary rules for the consumer-data snapshot. Ported unchanged in behaviour from the External
/// Billing provider's endpoint handlers (consumer-data-categories-external-api-spec.md) so that results match what the
/// provider returned, but without any HTTP types so they can run in-process and be tested directly.
/// </summary>
public static class ConsumerQueries
{
    /// <summary>Applies the category filters in the provider's order and returns the filters that were applied (sorted, for cursor binding).</summary>
    public static (List<CategoryEntry> Rows, SortedDictionary<string, string> Filters) FilterCategories(
        ConsumerSnapshot snapshot, ConsumerCategoryFilter? f)
    {
        IEnumerable<CategoryEntry> rows = snapshot.Categories;
        var filters = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (f is null) return (rows.ToList(), filters);

        if (!string.IsNullOrWhiteSpace(f.ConsumerType))
        {
            var value = f.ConsumerType.Trim();
            var type = ConsumerSnapshotService.ConsumerTypes.FirstOrDefault(t => t.Equals(value, StringComparison.OrdinalIgnoreCase))
                ?? throw ApiProblemException.BadRequest("INVALID_FILTER", $"consumerType '{value}' is not supported.",
                    new FieldError("consumerType", string.Join(", ", ConsumerSnapshotService.ConsumerTypes)));
            rows = rows.Where(c => c.Dto.Type == type);
            filters["consumerType"] = type;
        }
        if (f.IsActive is { } active)
        {
            rows = rows.Where(c => c.Dto.IsActive == active);
            filters["isActive"] = active ? "true" : "false";
        }
        if (f.IsFlagged is { } flagged)
        {
            rows = rows.Where(c => c.Dto.IsFlagged == flagged);
            filters["isFlagged"] = flagged ? "true" : "false";
        }
        if (!string.IsNullOrWhiteSpace(f.GeographicAreaCode))
        {
            var value = f.GeographicAreaCode.Trim();
            rows = rows.Where(c => string.Equals(c.Dto.GeographicAreaCode, value, StringComparison.OrdinalIgnoreCase));
            filters["geographicAreaCode"] = value;
        }
        if (!string.IsNullOrWhiteSpace(f.ServiceCategoryId))
        {
            var value = f.ServiceCategoryId.Trim();
            if (!ConsumerSnapshotService.TryParseServiceId(value, out var st))
                throw ApiProblemException.BadRequest("INVALID_FILTER", "serviceCategoryId is not a known service ID format.",
                    new FieldError("serviceCategoryId", "Expected svc-{id}."));
            rows = rows.Where(c => c.Services.Any(s => s.ServiceTypeId == st));
            filters["serviceCategoryId"] = value;
        }
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var value = f.Search.Trim();
            rows = rows.Where(c => c.Dto.Name.Contains(value, StringComparison.OrdinalIgnoreCase)
                                || c.Dto.Code.Contains(value, StringComparison.OrdinalIgnoreCase));
            filters["search"] = value;
        }
        return (rows.ToList(), filters);
    }

    /// <summary>One page, ordered by sort key, with an opaque cursor bound to the snapshot and filter set.</summary>
    public static PageResult<T> Page<T>(ConsumerSnapshot snapshot, IReadOnlyDictionary<string, string> filters, List<T> all,
        Func<T, int> sortKey, string? cursor, int? requestedPageSize, string? parent = null)
    {
        var pageSize = Cursor.PageSize(requestedPageSize);
        var filterHash = Fmt.ShortHash((parent ?? "") + "|" + string.Join("&", filters.Select(kv => $"{kv.Key}={kv.Value}")));
        var after = Cursor.Decode(cursor, snapshot.SnapshotId, filterHash);

        var remaining = after is null ? all : all.Where(x => sortKey(x) > after.Value).ToList();
        var items = remaining.Take(pageSize).ToList();
        var next = remaining.Count > pageSize ? Cursor.Encode(snapshot.SnapshotId, filterHash, sortKey(items[^1])) : null;
        return new PageResult<T>(items, new ListMeta(snapshot.SnapshotId, Fmt.Timestamp(snapshot.AsOf), pageSize, next, all.Count));
    }

    /// <summary>Every row in one envelope (no paging): what the UI's table needs, so totals are never derived from a partial page.</summary>
    public static ListEnvelope<T> Everything<T>(ConsumerSnapshot snapshot, IReadOnlyList<T> all) =>
        new(all, new ListMeta(snapshot.SnapshotId, Fmt.Timestamp(snapshot.AsOf), all.Count, null, all.Count));

    public static CategoryEntry FindCategory(ConsumerSnapshot snapshot, string id) =>
        snapshot.Categories.FirstOrDefault(c => c.Dto.ConsumerCategoryId == id)
        ?? throw ApiProblemException.NotFound("CONSUMER_CATEGORY_NOT_FOUND",
            $"Consumer category '{id}' is not in snapshot {snapshot.SnapshotId}.");

    /// <summary>The service rows of one category, optionally narrowed to a single service.</summary>
    public static List<ServiceEntry> FilterServices(CategoryEntry category, string? serviceCategoryId)
    {
        IEnumerable<ServiceEntry> rows = category.Services;
        if (!string.IsNullOrWhiteSpace(serviceCategoryId))
        {
            var id = serviceCategoryId.Trim();
            if (!ConsumerSnapshotService.TryParseServiceId(id, out var st))
                throw ApiProblemException.BadRequest("INVALID_FILTER", "serviceCategoryId is not a known service ID format.",
                    new FieldError("serviceCategoryId", "Expected svc-{id}."));
            rows = rows.Where(r => r.ServiceTypeId == st);
        }
        return rows.ToList();
    }

    public static ConsumerSummaryDto Summarize(ConsumerSnapshot snapshot, IReadOnlyList<CategoryEntry> filtered,
        IReadOnlyDictionary<string, string> filters)
    {
        var serviceFilter = filters.TryGetValue("serviceCategoryId", out var sf) ? sf : null;

        // Weighted from totals and observation counts within one service/unit group (spec §7).
        var consumption = filtered
            .SelectMany(c => c.Services)
            .Where(s => s.Dto.MeasurementUnit is not null && s.Total is not null && s.Dto.ObservationCount > 0)
            .Where(s => serviceFilter is null || s.Dto.ServiceCategoryId == serviceFilter)
            .GroupBy(s => (s.Dto.ServiceCategoryId, s.Dto.MeasurementUnit))
            .OrderBy(grp => grp.First().ServiceTypeId)
            .Select(grp =>
            {
                var first = grp.First().Dto;
                var obs = grp.Sum(s => s.Dto.ObservationCount);
                var total = grp.Sum(s => s.Total!.Value);
                return new ConsumptionSummaryDto(first.ServiceCategoryId, first.ServiceCode, first.ServiceCategoryName,
                    first.MeasurementUnit!, "monthly", obs, Fmt.Quantity(total)!, Fmt.Quantity(total / obs)!, "accountMonths");
            }).ToList();

        // Membership is exclusive (one NT category per account), so summing filtered categories is a distinct count.
        return new ConsumerSummaryDto(
            CategoryCount: filtered.Count,
            ActiveCategoryCount: filtered.Count(c => c.Dto.IsActive),
            FlaggedCategoryCount: filtered.Count(c => c.Dto.IsFlagged),
            DistinctConsumerCount: filters.Count == 0 ? snapshot.DistinctConsumerCount : filtered.Sum(c => c.Dto.ConsumerCount),
            DistinctConsumerCountReason: null,
            CountingUnit: filtered.FirstOrDefault()?.Dto.CountingUnit ?? "account",
            MembershipPolicy: ConsumerSnapshotService.MembershipPolicy,
            ConsumptionSummaries: consumption,
            SnapshotId: snapshot.SnapshotId,
            AsOf: Fmt.Timestamp(snapshot.AsOf),
            ReferencePeriodStart: Fmt.Date(snapshot.ReferenceStart),
            ReferencePeriodEnd: Fmt.Date(snapshot.ReferenceEnd),
            AppliedFilters: filters);
    }

    public static ConsumerCapabilitiesDto Capabilities() => new(
        CanCreateCategory: false,
        CanEditCategory: false,
        CanSetFlags: false,
        CanEditAssumptions: false,
        CanEditServiceMemberships: false,
        CanCalculateBills: false,
        Reason: "Categories, counts and consumption are derived from EMS and are read-only. Bill calculation awaits the tariff and rebate contracts.");
}
