using System.Globalization;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Api.Export;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LegacyConversion;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Leave Management › Bulk Upload › Legacy opening balances: check (nothing saved), export and load the legacy balances
/// as V2 opening balances, as one opening-balance bulk upload batch. Needs the same permissions as an opening-balance
/// bulk upload: Leave Adjustments and Capture Opening Balances. Preview and export are POSTs because they carry HR's
/// decisions on negative balances.
/// </summary>
internal static class OpeningBalanceConversionEndpoints
{
    public static IEndpointRouteBuilder MapOpeningBalanceConversionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/legacy-conversion/opening-balances").WithTags("Legacy Conversion")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveAdjustments))
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.OpeningBalances));

        group.MapPost("/preview", async Task<IResult> (OpeningBalanceChoicesRequest request, OpeningBalanceConversionService service, CancellationToken cancellationToken) =>
            {
                var result = await service.PreviewAsync(request.Choices(), cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Ok(OpeningBalancePreviewResponse.From(result.Value!))
                    : TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
            })
            .WithName("PreviewLegacyOpeningBalances");

        group.MapPost("/export", async Task<IResult> (OpeningBalanceChoicesRequest request, OpeningBalanceConversionService service, CancellationToken cancellationToken) =>
            {
                var result = await service.PreviewAsync(request.Choices(), cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
                }

                var fileName = $"legacy-opening-balances-{service.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
                return TypedResults.File(XlsxWriter.Write(ExportTable(result.Value!, request.Filter)), XlsxWriter.ContentType, fileName);
            })
            .WithName("ExportLegacyOpeningBalances");

        group.MapPost("", async Task<IResult> (OpeningBalanceConvertRequest request, OpeningBalanceConversionService service, CancellationToken cancellationToken) =>
            {
                var result = await service.ConvertAsync(request.Token, OpeningBalanceChoicesRequest.Map(request.Decisions), cancellationToken);
                return result.Status switch
                {
                    OperationStatus.Succeeded => TypedResults.Ok(new OpeningBalanceResultResponse(
                        result.Value!.Loaded,
                        result.Value.UploadBatchId,
                        result.Value.UploadBatchId is int id ? $"BU-{id.ToString(CultureInfo.InvariantCulture)}" : null,
                        result.Value.ApprovedAutomatically,
                        OpeningBalancePreviewResponse.From(result.Value.Preview))),
                    OperationStatus.Conflict => TypedResults.Problem(
                        statusCode: StatusCodes.Status409Conflict,
                        title: result.Message,
                        extensions: result.Value is { } value
                            ? new Dictionary<string, object?> { ["preview"] = OpeningBalancePreviewResponse.From(value.Preview) }
                            : null),
                    _ => TypedResults.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: result.Errors.Count > 0 ? string.Join(" ", result.Errors.Select(e => e.Message)) : result.Message),
                };
            })
            .WithName("ConvertLegacyOpeningBalances");

        return endpoints;
    }

    /// <summary>The check results as Excel; filter: ready, decision, leftOut or notConverted (blank = every balance).</summary>
    internal static TableExport ExportTable(OpeningBalancePreview preview, string? filter)
    {
        static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        var (rows, title) = filter?.Trim().ToLowerInvariant() switch
        {
            "ready" => (preview.Rows.Where(r => r.Status == OpeningBalanceStatus.Ready), "Ready to load"),
            "decision" => (preview.Rows.Where(r => r.Status == OpeningBalanceStatus.NeedsDecision), "Negative balances needing a decision"),
            "leftout" => (preview.Rows.Where(r => r.Status == OpeningBalanceStatus.LeftOut), "Left out by HR"),
            "notconverted" => (preview.Rows.Where(r => r.Status == OpeningBalanceStatus.NotConverted), "Not converted"),
            _ => (preview.Rows, "All balances"),
        };
        var asAt = preview.AsAt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        return new TableExport(
            "Legacy Opening Balances",
            [
                $"{title}. Balances at the close of {asAt} (Leave Register method), loaded on the Leave Start Date " +
                    $"{preview.LeaveStartDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}. Checked {DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}.",
                $"{preview.Ready} ready, {preview.NeedsDecision} needing a decision, {preview.LeftOut} left out, {preview.NotConverted} not converted. " +
                    $"Not listed: {preview.ZeroBalances} zero balances, {preview.GenderExcluded} Maternity/Paternity balances for the other gender, {preview.Left} of employees who left.",
            ],
            ["Employee Number", "Employee", "Legacy Leave Type", "Leave Type", "Deduction Priority", "Balance (days)", "By Start Date", "Status", "Notes"],
            [2.5, 4, 4, 4, 4, 2, 2, 2.5, 8],
            [.. rows.Select(row => (IReadOnlyList<string>)
            [
                row.EmployeeNumber,
                row.FullName,
                row.LegacyLeaveType,
                row.LeaveType ?? string.Empty,
                row.Rule ?? string.Empty,
                Number(row.Units),
                Number(row.StartDateUnits),
                StatusText(row.Status),
                string.Join(" ", row.Messages),
            ])]);
    }

    internal static string StatusText(OpeningBalanceStatus status) => status switch
    {
        OpeningBalanceStatus.Ready => "Ready",
        OpeningBalanceStatus.NeedsDecision => "Needs decision",
        OpeningBalanceStatus.LeftOut => "Left out",
        _ => "Not converted",
    };
}

internal sealed record NegativeChoiceRequest(int EmployeeId, int LegacyLeaveTypeId, NegativeBalanceDecision Decision);

internal sealed record OpeningBalanceChoicesRequest(IReadOnlyList<NegativeChoiceRequest>? Decisions, string? Filter)
{
    public IReadOnlyList<NegativeBalanceChoice> Choices() => Map(Decisions);

    public static IReadOnlyList<NegativeBalanceChoice> Map(IReadOnlyList<NegativeChoiceRequest>? decisions) =>
        [.. (decisions ?? []).Select(d => new NegativeBalanceChoice(d.EmployeeId, d.LegacyLeaveTypeId, d.Decision))];
}

internal sealed record OpeningBalanceConvertRequest(string? Token, IReadOnlyList<NegativeChoiceRequest>? Decisions);

internal sealed record OpeningBalanceRowResponse(
    int RowNumber,
    int EmployeeId,
    string EmployeeNumber,
    string FullName,
    int LegacyLeaveTypeId,
    string LegacyLeaveType,
    string? LeaveType,
    string? Rule,
    decimal Units,
    decimal StartDateUnits,
    bool Differs,
    string Status,
    NegativeBalanceDecision Decision,
    IReadOnlyList<string> Messages);

internal sealed record OpeningBalancePreviewResponse(
    string Token,
    DateOnly LeaveStartDate,
    DateOnly AsAt,
    int Ready,
    decimal ReadyUnits,
    int NeedsDecision,
    int LeftOut,
    int NotConverted,
    int Differs,
    int ZeroBalances,
    int GenderExcluded,
    int Left,
    string? LoadBlocker,
    IReadOnlyList<OpeningBalanceRowResponse> Rows)
{
    public static OpeningBalancePreviewResponse From(OpeningBalancePreview preview) => new(
        preview.Token,
        preview.LeaveStartDate,
        preview.AsAt,
        preview.Ready,
        preview.Rows.Where(r => r.Status == OpeningBalanceStatus.Ready).Sum(r => r.Units),
        preview.NeedsDecision,
        preview.LeftOut,
        preview.NotConverted,
        preview.Rows.Count(r => r.Differs),
        preview.ZeroBalances,
        preview.GenderExcluded,
        preview.Left,
        preview.LoadBlocker,
        [.. preview.Rows.Select(row => new OpeningBalanceRowResponse(
            row.RowNumber,
            row.EmployeeId,
            row.EmployeeNumber,
            row.FullName,
            row.LegacyLeaveTypeId,
            row.LegacyLeaveType,
            row.LeaveType,
            row.Rule,
            row.Units,
            row.StartDateUnits,
            row.Differs,
            row.Status.ToString(),
            row.Decision,
            row.Messages))]);
}

internal sealed record OpeningBalanceResultResponse(
    int Loaded,
    int? UploadBatchId,
    string? BatchNumber,
    bool ApprovedAutomatically,
    OpeningBalancePreviewResponse Preview);
