using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Api.Export;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.PublicHolidays;
using Platinum.Leave.Domain.Configuration.PublicHolidays;
using static Platinum.Leave.Application.Configuration.PublicHolidays.PublicHolidayLabels;

namespace Platinum.Leave.Api.Endpoints;

internal static class PublicHolidayEndpoints
{
    /// <summary>Largest range the calendar endpoint resolves in one call (about ten years).</summary>
    private const int MaxCalendarDays = 3_700;

    public static IEndpointRouteBuilder MapPublicHolidayEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/public-holidays").WithTags("Public Holidays").RequireAuthorization(LeavePolicies.For(LeavePermissions.PublicHolidays));

        // Every record (including disabled and invalid ones) with its date in the selected year, plus the Mondays
        // observed in that year for Sunday holidays.
        group.MapGet("", async Task<IResult> (int? year, PublicHolidayService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var selected = year ?? service.Today.Year;
                if (!ValidYear(selected))
                {
                    return BadRequest($"Choose a year between {HolidayYearRange.MinYear} and {HolidayYearRange.MaxYear}.");
                }

                var holidays = await service.GetAllAsync(cancellationToken);
                var names = await users.GetDisplayNamesAsync(holidays.Select(h => h.LastChangedBy).Distinct(), cancellationToken);
                return TypedResults.Ok(new PublicHolidayListResponse(
                    selected,
                    service.Today,
                    [.. holidays
                        .OrderBy(h => h.Month)
                        .ThenBy(h => h.Day)
                        .ThenBy(h => h.Description, StringComparer.OrdinalIgnoreCase)
                        .Select(h => PublicHolidayListItem.From(h, selected, names))],
                    ObservedHolidayItem.ForYear(holidays, selected)));
            })
            .WithName("ListPublicHolidays");

        // The shared V2 resolution (configured + observed Mondays) for an inclusive date range.
        group.MapGet("/calendar", async Task<IResult> (DateOnly? from, DateOnly? to, PublicHolidayCalendar calendar, CancellationToken cancellationToken) =>
            {
                if (from is not DateOnly start || to is not DateOnly end || end < start)
                {
                    return BadRequest("Provide from and to dates (yyyy-MM-dd), with to on or after from.");
                }

                if (end.DayNumber - start.DayNumber > MaxCalendarDays)
                {
                    return BadRequest($"Request at most {MaxCalendarDays} days at a time.");
                }

                return TypedResults.Ok((await calendar.GetHolidaysAsync(start, end, cancellationToken)).Select(ResolvedHolidayResponse.From).ToList());
            })
            .WithName("ResolvePublicHolidays");

        group.MapGet("/export", async Task<IResult> (int? year, string? view, string? format, PublicHolidayService service, CancellationToken cancellationToken) =>
            {
                var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
                if (!pdf && !string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    return BadRequest("Choose an export format of xlsx or pdf.");
                }

                var selected = year ?? service.Today.Year;
                if (!ValidYear(selected))
                {
                    return BadRequest($"Choose a year between {HolidayYearRange.MinYear} and {HolidayYearRange.MaxYear}.");
                }

                var all = string.Equals(view, "all", StringComparison.OrdinalIgnoreCase);
                var holidays = await service.GetAllAsync(cancellationToken);
                var table = all
                    ? PublicHolidayExport.AllRecords(holidays, selected, service.Today)
                    : PublicHolidayExport.Year(holidays, selected, service.Today);
                var fileName = $"public-holidays-{(all ? "all-records" : selected.ToString(CultureInfo.InvariantCulture))}.{(pdf ? "pdf" : "xlsx")}";
                return pdf
                    ? TypedResults.File(PdfTableWriter.Write(table), PdfTableWriter.ContentType, fileName)
                    : TypedResults.File(XlsxWriter.Write(table), XlsxWriter.ContentType, fileName);
            })
            .WithName("ExportPublicHolidays");

        group.MapGet("/{id:int}", async Task<IResult> (int id, PublicHolidayService service, IUserDirectory users, CancellationToken cancellationToken) =>
                await service.GetAsync(id, cancellationToken) is { } holiday
                    ? TypedResults.Ok(await PublicHolidayResponse.FromAsync(holiday, service, users, cancellationToken))
                    : NotFound("The public holiday does not exist."))
            .WithName("GetPublicHoliday");

        group.MapPost("", async Task<IResult> (PublicHolidayRequest request, PublicHolidayService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var result = await service.CreateAsync(request.ToDetails(), request.ConfirmHistoricalChange == true, cancellationToken);
                return await ToResultAsync(result, service, users, created: true, cancellationToken);
            })
            .WithName("CreatePublicHoliday");

        group.MapPut("/{id:int}", async Task<IResult> (int id, PublicHolidayRequest request, PublicHolidayService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return BadRequest("The record version is missing. Reload the page and try again.");
                }

                var result = await service.UpdateAsync(id, version, request.ToDetails(), request.ConfirmHistoricalChange == true, cancellationToken);
                return await ToResultAsync(result, service, users, created: false, cancellationToken);
            })
            .WithName("UpdatePublicHoliday");

        group.MapGet("/{id:int}/history", async Task<IResult> (int id, PublicHolidayService service, CancellationToken cancellationToken) =>
                await service.GetHistoryAsync(id, cancellationToken) is { } entries
                    ? TypedResults.Ok(entries)
                    : NotFound("The public holiday does not exist."))
            .WithName("GetPublicHolidayHistory");

        return endpoints;
    }

    private static async Task<IResult> ToResultAsync(
        OperationResult<PublicHoliday> result,
        PublicHolidayService service,
        IUserDirectory users,
        bool created,
        CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                var response = await PublicHolidayResponse.FromAsync(result.Value!, service, users, cancellationToken);
                return created
                    ? TypedResults.Created($"/api/leave/public-holidays/{response.Id.ToString(CultureInfo.InvariantCulture)}", response)
                    : TypedResults.Ok(response);
            case OperationStatus.Invalid:
                return TypedResults.ValidationProblem(result.Errors
                    .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
                    .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray()));
            case OperationStatus.Conflict:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
            default:
                return NotFound(result.Message ?? "The public holiday does not exist.");
        }
    }

    private static bool ValidYear(int year) => year is >= HolidayYearRange.MinYear and <= HolidayYearRange.MaxYear;

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);

    private static ProblemHttpResult BadRequest(string message) => TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: message);
}

// JSON contracts of /api/leave/public-holidays. Dates are yyyy-MM-dd. Year values are returned exactly as stored
// (four-digit text, possibly missing or invalid on legacy rows).

/// <summary>Create/update values; <see cref="Version"/> is required for updates.</summary>
/// <param name="ConfirmHistoricalChange">The user confirmed a change that alters past holiday dates.</param>
internal sealed record PublicHolidayRequest(
    long? Version,
    string? Description,
    int? Month,
    int? Day,
    int? YearFrom,
    int? YearTo,
    bool? Enabled,
    bool? ConfirmHistoricalChange)
{
    public PublicHolidayDetails ToDetails() => new(Description, Month, Day, YearFrom, YearTo, Enabled ?? true);
}

internal sealed record PublicHolidayListResponse(
    int Year,
    DateOnly Today,
    IReadOnlyList<PublicHolidayListItem> Records,
    IReadOnlyList<ObservedHolidayItem> Observed);

/// <param name="DateInYear">The holiday's date in the selected year when its range covers that year (even if disabled).</param>
/// <param name="AppliesInYear">Enabled with a valid range covering the selected year.</param>
/// <param name="RangeIssue">Why the year range needs correction; such records never apply.</param>
/// <param name="LastChanged">The source row's DateModified (else DateCaptured) as stored; legacy rows hold local time.</param>
internal sealed record PublicHolidayListItem(
    int Id,
    long Version,
    string Description,
    int Month,
    int Day,
    string? YearFrom,
    string? YearTo,
    string Applicability,
    string? RangeIssue,
    bool Enabled,
    DateOnly? DateInYear,
    bool AppliesInYear,
    DateTime LastChanged,
    int LastChangedBy,
    string? LastChangedByName)
{
    public static PublicHolidayListItem From(PublicHoliday holiday, int year, IReadOnlyDictionary<int, string> names)
    {
        var range = holiday.YearRange;
        var date = holiday.OccurrenceIn(year);
        return new(
            holiday.Id,
            holiday.Version,
            holiday.Description,
            holiday.Month,
            holiday.Day,
            holiday.CalendarYearFrom,
            holiday.CalendarYearTo,
            PublicHolidayLabels.Applicability(range),
            range.Issue,
            holiday.Enabled,
            date,
            holiday.Enabled && date is not null,
            holiday.LastChanged,
            holiday.LastChangedBy,
            names.GetValueOrDefault(holiday.LastChangedBy));
    }
}

/// <summary>A Monday that is a public holiday because a holiday falls on the Sunday before it (derived, not editable).</summary>
/// <param name="AlsoConfigured">Configured holidays that fall on the same Monday (the date still counts once).</param>
internal sealed record ObservedHolidayItem(
    DateOnly Date,
    int SourceHolidayId,
    string SourceDescription,
    DateOnly SourceDate,
    IReadOnlyList<string> AlsoConfigured)
{
    public static IReadOnlyList<ObservedHolidayItem> ForYear(IReadOnlyList<PublicHoliday> holidays, int year)
    {
        var resolved = PublicHolidayResolver.Resolve(holidays, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        return [.. resolved.SelectMany(day => day.Sources
            .Where(source => source.IsObserved)
            .Select(source => new ObservedHolidayItem(
                day.Date,
                source.HolidayId,
                source.Description,
                source.ConfiguredDate,
                [.. day.Sources.Where(other => !other.IsObserved).Select(other => other.Description)])))];
    }
}

internal sealed record HolidaySourceResponse(int HolidayId, string Description, DateOnly ConfiguredDate, bool IsObserved);

internal sealed record ResolvedHolidayResponse(DateOnly Date, bool IsObservedOnly, IReadOnlyList<HolidaySourceResponse> Sources)
{
    public static ResolvedHolidayResponse From(ResolvedHoliday holiday) => new(
        holiday.Date,
        holiday.IsObservedOnly,
        [.. holiday.Sources.Select(s => new HolidaySourceResponse(s.HolidayId, s.Description, s.ConfiguredDate, s.IsObserved))]);
}

/// <param name="ObservedFor">Set on an observed Monday: the Sunday occurrence it follows.</param>
internal sealed record HolidayOccurrenceResponse(DateOnly Date, DateOnly? ObservedFor);

/// <param name="YearFromValue">Parsed Year From when the stored range is valid; null otherwise (see RangeIssue).</param>
/// <param name="Upcoming">This holiday's dates (and observed Mondays) in the current and next two years.</param>
/// <param name="Today">Effective date the server records for changes made now.</param>
internal sealed record PublicHolidayResponse(
    int Id,
    long Version,
    string Description,
    int Month,
    int Day,
    string? YearFrom,
    string? YearTo,
    int? YearFromValue,
    int? YearToValue,
    string Applicability,
    string? RangeIssue,
    bool Enabled,
    IReadOnlyList<HolidayOccurrenceResponse> Upcoming,
    DateOnly Today,
    int CapturedBy,
    string? CapturedByName,
    DateTime DateCaptured,
    int? ModifiedBy,
    string? ModifiedByName,
    DateTime? DateModified)
{
    public static async Task<PublicHolidayResponse> FromAsync(
        PublicHoliday holiday,
        PublicHolidayService service,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        var today = service.Today;
        var names = await users.GetDisplayNamesAsync(new[] { holiday.CapturerId, holiday.ModifierId }.OfType<int>(), cancellationToken);
        var range = holiday.YearRange;

        var upcoming = new List<HolidayOccurrenceResponse>();
        for (var year = today.Year; year <= Math.Min(today.Year + 2, HolidayYearRange.MaxYear); year++)
        {
            if (holiday.OccurrenceIn(year) is not DateOnly date)
            {
                continue;
            }

            upcoming.Add(new(date, null));
            if (date.DayOfWeek == DayOfWeek.Sunday && date < DateOnly.MaxValue)
            {
                upcoming.Add(new(date.AddDays(1), date));
            }
        }

        return new PublicHolidayResponse(
            holiday.Id,
            holiday.Version,
            holiday.Description,
            holiday.Month,
            holiday.Day,
            holiday.CalendarYearFrom,
            holiday.CalendarYearTo,
            range.IsValid ? range.From : null,
            range.IsValid ? range.To : null,
            PublicHolidayLabels.Applicability(range),
            range.Issue,
            holiday.Enabled,
            upcoming,
            today,
            holiday.CapturerId,
            names.GetValueOrDefault(holiday.CapturerId),
            holiday.DateCaptured,
            holiday.ModifierId,
            holiday.ModifierId is int modifier ? names.GetValueOrDefault(modifier) : null,
            holiday.DateModified);
    }
}

internal static class PublicHolidayExport
{
    private static readonly double[] YearWeights = [1.2, 1.1, 3, 2.2, 1.2, 3];
    private static readonly double[] AllWeights = [0.7, 3, 1.3, 1.2, 1.2, 2, 1.2, 1.3, 2.6];

    /// <summary>Dates that are public holidays in <paramref name="year"/>, including observed Mondays.</summary>
    public static TableExport Year(IReadOnlyList<PublicHoliday> holidays, int year, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(holidays);
        var resolved = PublicHolidayResolver.Resolve(holidays, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        var byId = holidays.ToDictionary(h => h.Id);
        var rows = resolved
            .SelectMany(day => day.Sources.Select(source => (IReadOnlyList<string>)
            [
                Date(day.Date),
                Weekday(day.Date),
                source.Description,
                source.IsObserved
                    ? $"Observed Monday (holiday on Sunday {Date(source.ConfiguredDate)})"
                    : Applicability(byId[source.HolidayId].YearRange),
                source.IsObserved ? "Derived" : "Configured",
                day.Sources.Count > 1 ? "Counts once: " + string.Join("; ", day.Sources.Where(s => s != source).Select(s => s.Description)) : string.Empty,
            ]))
            .ToList();

        return new TableExport(
            $"Public Holidays {year.ToString(CultureInfo.InvariantCulture)}",
            [$"Enabled holidays applying in {year.ToString(CultureInfo.InvariantCulture)}, with Mondays observed for Sunday holidays   |   Exported: {Date(today)}"],
            ["Date", "Weekday", "Holiday", "Applies", "Source", "Same Date"],
            YearWeights,
            rows);
    }

    /// <summary>Every configured record, including disabled and invalid ones.</summary>
    public static TableExport AllRecords(IReadOnlyList<PublicHoliday> holidays, int year, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(holidays);
        var rows = holidays
            .OrderBy(h => h.Month)
            .ThenBy(h => h.Day)
            .ThenBy(h => h.Description, StringComparer.OrdinalIgnoreCase)
            .Select(h =>
            {
                var date = h.OccurrenceIn(year);
                return (IReadOnlyList<string>)
                [
                    h.Id.ToString(CultureInfo.InvariantCulture),
                    h.Description,
                    DayMonth(h.Month, h.Day),
                    h.CalendarYearFrom ?? string.Empty,
                    h.CalendarYearTo ?? string.Empty,
                    h.YearRange.IsValid ? Applicability(h.YearRange) : $"Needs correction: {h.YearRange.Issue}",
                    Status(h.Enabled),
                    date is DateOnly d ? $"{Date(d)} ({Weekday(d)})" : "—",
                    Stored(h.LastChanged),
                ];
            })
            .ToList();

        return new TableExport(
            "Public Holidays – All Records",
            [$"Every configured record including disabled and invalid ones   |   Date column for {year.ToString(CultureInfo.InvariantCulture)}   |   Exported: {Date(today)}"],
            ["ID", "Holiday", "Day / Month", "Year From", "Year To", "Applies", "Status", $"Date in {year.ToString(CultureInfo.InvariantCulture)}", "Last Changed (as stored)"],
            AllWeights,
            rows);
    }
}
