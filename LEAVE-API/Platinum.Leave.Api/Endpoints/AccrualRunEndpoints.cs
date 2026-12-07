using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Accruals;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.Accruals;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Leave Management › Accrual Runs: /api/leave/accrual-runs. One run per EMS final run (accrual design §3); Detect,
/// Preview (nothing written) and Process now use the same code as the background worker. Permission 3313 (Accrual
/// Runs, script 19).
/// </summary>
internal static class AccrualRunEndpoints
{
    public static IEndpointRouteBuilder MapAccrualRunEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/accrual-runs").WithTags("Accrual Runs").RequireAuthorization(LeavePolicies.For(LeavePermissions.AccrualRuns));

        group.MapGet("", async (AccrualRunService service, IUserDirectory users, AccrualProcessingOptions options, CancellationToken cancellationToken) =>
            {
                var runs = await service.ListAsync(cancellationToken);
                var names = await UserNamesAsync(runs, users, cancellationToken);
                return TypedResults.Ok(new AccrualRunListResponse(options.Enabled, [.. runs.Select(run => AccrualRunResponse.From(run, names))]));
            })
            .WithName("ListAccrualRuns");

        group.MapPost("/detect", async Task<IResult> (AccrualRunService service, CancellationToken cancellationToken) =>
            {
                var result = await service.DetectAsync(cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Ok(new AccrualDetectResponse(result.Value!.Added))
                    : LeaveCaptureEndpoints.Validation(result.Errors);
            })
            .WithName("DetectAccrualRuns");

        group.MapGet("/{id:int}", async Task<IResult> (int id, AccrualRunService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var result = await service.GetAsync(id, cancellationToken);
                var names = result.Value is { } detail ? await UserNamesAsync([detail.Summary], users, cancellationToken) : new Dictionary<int, string>();
                return LeaveCaptureEndpoints.ToResult(result, detail => new AccrualRunDetailResponse(
                    AccrualRunResponse.From(detail.Summary, names), [.. detail.Lines.Select(AccrualLineResponse.From)]));
            })
            .WithName("GetAccrualRun");

        group.MapPost("/{id:int}/preview", async Task<IResult> (int id, AccrualRunService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var result = await service.PreviewAsync(id, cancellationToken);
                var names = result.Value is { } preview ? await UserNamesAsync([preview.Summary], users, cancellationToken) : new Dictionary<int, string>();
                return LeaveCaptureEndpoints.ToResult(result, preview => new AccrualPreviewResponse(
                    AccrualRunResponse.From(preview.Summary, names), preview.EmployeeCount, [.. preview.Lines.Select(AccrualLineResponse.From)]));
            })
            .WithName("PreviewAccrualRun");

        group.MapPost("/{id:int}/process", async Task<IResult> (int id, AccrualProcessRequest request, AccrualRunService service, ICurrentUser user, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var result = await service.ProcessAsync(id, request.Version, user.UserId, cancellationToken);
                var names = result.Value is { } summary ? await UserNamesAsync([summary], users, cancellationToken) : new Dictionary<int, string>();
                return LeaveCaptureEndpoints.ToResult(result, summary => AccrualRunResponse.From(summary, names));
            })
            .WithName("ProcessAccrualRun");

        // Cycle ends (accrual design §5): carry forward, forfeit and expiry, date-driven.
        group.MapGet("/cycle-ends", async (CycleEndService service, CancellationToken cancellationToken) =>
                TypedResults.Ok((await service.ListAsync(cancellationToken)).Select(CycleEndResponse.From).ToList()))
            .WithName("ListCycleEnds");

        group.MapPost("/cycle-ends/preview", async Task<IResult> (CycleEndService service, CancellationToken cancellationToken) =>
                LeaveCaptureEndpoints.ToResult(await service.PreviewAsync(cancellationToken), views => views.Select(CycleEndResponse.From).ToList()))
            .WithName("PreviewCycleEnds");

        group.MapPost("/cycle-ends/process", async Task<IResult> (CycleEndService service, ICurrentUser user, CancellationToken cancellationToken) =>
                LeaveCaptureEndpoints.ToResult(await service.ProcessAsync(user.UserId, cancellationToken), result => result))
            .WithName("ProcessCycleEnds");

        // Terminations (accrual design §6e): encash, forfeit or write off the balance after the EMS end date.
        group.MapGet("/terminations", async (TerminationService service, CancellationToken cancellationToken) =>
                TypedResults.Ok((await service.ListAsync(cancellationToken)).Select(TerminationResponse.From).ToList()))
            .WithName("ListTerminations");

        group.MapPost("/terminations/preview", async Task<IResult> (TerminationService service, CancellationToken cancellationToken) =>
                LeaveCaptureEndpoints.ToResult(await service.PreviewAsync(cancellationToken), views => views.Select(TerminationResponse.From).ToList()))
            .WithName("PreviewTerminations");

        group.MapPost("/terminations/process", async Task<IResult> (TerminationService service, ICurrentUser user, CancellationToken cancellationToken) =>
                LeaveCaptureEndpoints.ToResult(await service.ProcessAsync(user.UserId, cancellationToken), result => result))
            .WithName("ProcessTerminations");

        return endpoints;
    }

    private static async Task<IReadOnlyDictionary<int, string>> UserNamesAsync(IEnumerable<AccrualRunSummary> runs, IUserDirectory users, CancellationToken cancellationToken) =>
        await users.GetDisplayNamesAsync([.. runs.Select(r => r.Run.StartedBy).OfType<int>().Distinct()], cancellationToken);
}

internal sealed record AccrualProcessRequest(int Version);

/// <param name="WorkerEnabled">AccrualProcessing:Enabled: final runs are detected and processed automatically.</param>
internal sealed record AccrualRunListResponse(bool WorkerEnabled, IReadOnlyList<AccrualRunResponse> Runs);

internal sealed record AccrualDetectResponse(int Added);

internal sealed record AccrualRunResponse(
    int Id,
    int PeriodId,
    int CycleId,
    string CycleName,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTime? EmsProcessedDate,
    AccrualRunStatus Status,
    DateTime DetectedAt,
    DateTime? StartedAt,
    string? StartedBy,
    DateTime? CompletedAt,
    int EmployeeCount,
    int PostedLineCount,
    int SkippedLineCount,
    int FailedLineCount,
    string? ErrorMessage,
    int Version,
    bool CanProcess,
    string? WaitingFor)
{
    public static AccrualRunResponse From(AccrualRunSummary summary, IReadOnlyDictionary<int, string> userNames)
    {
        var run = summary.Run;
        var startedBy = run.StartedAt is null ? null
            : run.StartedBy is int userId ? userNames.GetValueOrDefault(userId) ?? $"User {userId}" : "Automatic";
        return new(run.Id, run.PeriodId, run.CycleId, summary.CycleName, run.PeriodStart, run.PeriodEnd, run.EmsProcessedDate, run.Status,
            run.DetectedAt, run.StartedAt, startedBy, run.CompletedAt, run.EmployeeCount, run.PostedLineCount, run.SkippedLineCount,
            run.FailedLineCount, run.ErrorMessage, run.Version, summary.CanProcess, summary.WaitingFor);
    }
}

internal sealed record AccrualRunDetailResponse(AccrualRunResponse Run, IReadOnlyList<AccrualLineResponse> Lines);

internal sealed record AccrualPreviewResponse(AccrualRunResponse Run, int EmployeeCount, IReadOnlyList<AccrualLineResponse> Lines);

internal sealed record AccrualLineResponse(
    int? Id,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    int? LeaveTypeId,
    string? LeaveType,
    int? LeaveTypeRuleId,
    AccrualInterval? Kind,
    DateOnly? KeyDate,
    DateOnly? EffectiveDate,
    DateOnly? CycleStartDate,
    AccrualOutcome Outcome,
    AccrualSkipReason? SkipReason,
    string Message,
    ServiceUnit? ServiceUnit,
    int? ServiceCompleted,
    decimal? ProRataFactor,
    decimal? MaxAccumulation,
    decimal? BalanceBefore,
    decimal? CalculatedUnits,
    decimal? PostedUnits,
    decimal? UnitsWorked)
{
    public static AccrualLineResponse From(AccrualLineView view)
    {
        var line = view.Line;
        return new(view.Id, line.EmployeeId, view.EmpCode, view.EmployeeName, line.LeaveTypeId, view.LeaveType, line.LeaveTypeRuleId, line.Kind,
            line.KeyDate, line.EffectiveDate, line.CycleStartDate, line.Outcome, line.SkipReason, line.Message, line.ServiceUnit,
            line.ServiceCompleted, line.ProRataFactor, line.MaxAccumulation, line.BalanceBefore, line.CalculatedUnits, line.PostedUnits, line.UnitsWorked);
    }
}

/// <summary>A cycle end; in a preview, <paramref name="Id"/> is the stored line it replaces and the Before figures are what that line posted.</summary>
internal sealed record CycleEndResponse(
    int? Id,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    int LeaveTypeId,
    string? LeaveType,
    int LeaveTypeRuleId,
    string? Rule,
    DateOnly CycleStartDate,
    DateOnly CycleEndDate,
    bool AllowCarryForward,
    decimal? MaxCarryForward,
    int? CarryForwardExpiryDays,
    decimal? CarryForwardBalanceThreshold,
    decimal Remaining,
    decimal Carried,
    DateOnly? ExpiryDate,
    decimal UsedFromCarried,
    decimal Forfeited,
    DateOnly ForfeitDate,
    decimal Expired,
    DateOnly? ExpiryForfeitDate,
    decimal? ForfeitedBefore,
    decimal? ExpiredBefore,
    DateTime? CreatedAt)
{
    public static CycleEndResponse From(CycleEndView view)
    {
        var result = view.Result;
        var settings = result.Settings;
        return new(view.Id, view.EmployeeId, view.EmpCode, view.EmployeeName, result.LeaveTypeId, view.LeaveType, result.LeaveTypeRuleId, view.Rule,
            result.CycleStartDate, result.CycleEndDate, settings.AllowCarryForward, settings.MaxCarryForward, settings.CarryForwardExpiryDays,
            settings.CarryForwardBalanceThreshold, result.Remaining, result.Carried, result.ExpiryDate, result.UsedFromCarried, result.Forfeited,
            result.ForfeitDate, result.Expired, result.ExpiryForfeitDate, view.Before?.Forfeited, view.Before?.Expired, view.CreatedAt);
    }
}

/// <summary>
/// A termination line; in a preview, <paramref name="Id"/> is the stored line it replaces, <paramref name="PostedBefore"/>
/// what that line posted, and <paramref name="Removed"/> means it is reversed with nothing posted in its place.
/// </summary>
internal sealed record TerminationResponse(
    int? Id,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    int LeaveTypeId,
    string? LeaveType,
    int LeaveTypeRuleId,
    string? Rule,
    BalanceUnit? BalanceUnit,
    DateOnly TerminationDate,
    DateOnly EntryDate,
    TerminationOutcome Outcome,
    decimal Balance,
    decimal PostedUnits,
    decimal LaterUnits,
    decimal? PostedBefore,
    bool Removed,
    DateTime? CreatedAt)
{
    public static TerminationResponse From(TerminationView view)
    {
        var result = view.Result;
        return new(view.Id, view.EmployeeId, view.EmpCode, view.EmployeeName, result.LeaveTypeId, view.LeaveType, result.LeaveTypeRuleId, view.Rule,
            view.BalanceUnit, result.TerminationDate, result.EntryDate, result.Outcome, result.Balance, result.PostedUnits, result.LaterUnits,
            view.Before?.PostedUnits, view.Removed, view.CreatedAt);
    }
}
