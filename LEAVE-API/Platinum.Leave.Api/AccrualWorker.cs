using Platinum.Leave.Application.Accruals;
using Platinum.Leave.Application.SchemeChanges;

namespace Platinum.Leave.Api;

/// <summary>
/// Closes ended leave cycles (accrual design §5), then detects EMS final runs and processes the accrual runs that are
/// due (A1), then closes the balances of terminated employees (§6e) and of approved scheme changes, every AccrualProcessing:IntervalMinutes while
/// AccrualProcessing:Enabled is on. Each step uses its own scope (and so its own DbContext). A failed pass is logged and
/// retried on the next one; nothing is posted twice (unique accrual keys; cycle ends and terminations change only what
/// differs).
/// </summary>
internal sealed partial class AccrualWorker(IServiceScopeFactory scopes, AccrualProcessingOptions options, ILogger<AccrualWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, options.IntervalMinutes)));
        do
        {
            try
            {
                // Cycle ends first, so an accrual's Max Accumulation is measured after the old cycle's forfeit.
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var closed = await scope.ServiceProvider.GetRequiredService<CycleEndService>().ProcessAsync(null, stoppingToken);
                    if (closed.Value is { Changed: > 0 } or { Failed: > 0 })
                    {
                        LogCycleEnds(logger, closed.Value.Changed, closed.Value.Failed);
                    }
                }

                await using (var scope = scopes.CreateAsyncScope())
                {
                    var processed = await scope.ServiceProvider.GetRequiredService<AccrualRunService>().ProcessDueAsync(stoppingToken);
                    if (processed > 0)
                    {
                        LogProcessed(logger, processed);
                    }
                }

                // Terminations last, so the final part-month's accrual is in the balance that is closed.
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var closed = await scope.ServiceProvider.GetRequiredService<TerminationService>().ProcessAsync(null, stoppingToken);
                    if (closed.Value is { Changed: > 0 } or { Failed: > 0 })
                    {
                        LogTerminations(logger, closed.Value.Changed, closed.Value.Failed);
                    }
                }

                // Scheme changes after the accrual runs too: the ending types' last part-month is in the balance moved.
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var closed = await scope.ServiceProvider.GetRequiredService<SchemeChangeClosingService>().ProcessAsync(null, stoppingToken);
                    if (closed is { Changed: > 0 } or { Failed: > 0 })
                    {
                        LogSchemeChanges(logger, closed.Changed, closed.Failed);
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Accrual processing is switched off (AccrualProcessing:Enabled).")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Accrual worker posted {Changed} cycle end(s); {Failed} employee(s) failed.")]
    private static partial void LogCycleEnds(ILogger logger, int changed, int failed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Accrual worker posted {Changed} termination line(s); {Failed} employee(s) failed.")]
    private static partial void LogTerminations(ILogger logger, int changed, int failed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Accrual worker posted {Changed} scheme change closing line(s); {Failed} change(s) failed.")]
    private static partial void LogSchemeChanges(ILogger logger, int changed, int failed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Accrual worker processed {Count} run(s).")]
    private static partial void LogProcessed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Accrual worker pass failed; it is retried on the next pass.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
