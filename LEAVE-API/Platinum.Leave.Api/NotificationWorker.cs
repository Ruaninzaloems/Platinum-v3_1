using Platinum.Leave.Application.Notifications;
using Platinum.Leave.Domain.Notifications;

namespace Platinum.Leave.Api;

/// <summary>
/// Every Notifications:IntervalMinutes while Notifications:Enabled is on: turns new approval events into notifications,
/// looks for due reminders and escalations every Notifications:ReminderCheckMinutes, then sends what is due. Each step
/// uses its own scope (and DbContext). A failed pass is logged and retried on the next one; nothing is generated twice
/// (unique dedupe keys) and a row is sent by one worker only (conditional claim).
/// </summary>
internal sealed partial class NotificationWorker(IServiceScopeFactory scopes, NotificationOptions options, ILogger<NotificationWorker> logger) : BackgroundService
{
    /// <summary>At most this many event batches per pass, so sending is never starved by a large backlog.</summary>
    private const int MaxEventBatchesPerPass = 10;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        foreach (var channel in new[] { NotificationChannel.Email, NotificationChannel.Sms }.Where(c => !options.MaySendTo(c)))
        {
            LogHeld(logger, channel);
        }

        var nextReminderCheck = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, options.IntervalMinutes)));
        do
        {
            try
            {
                for (var batch = 0; batch < MaxEventBatchesPerPass; batch++)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (await scope.ServiceProvider.GetRequiredService<NotificationService>().GenerateFromEventsAsync(stoppingToken) < NotificationService.EventBatchSize)
                    {
                        break;
                    }
                }

                if (DateTime.UtcNow >= nextReminderCheck)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var added = await scope.ServiceProvider.GetRequiredService<NotificationService>().GenerateRemindersAsync(stoppingToken);
                    if (added > 0)
                    {
                        LogReminders(logger, added);
                    }

                    nextReminderCheck = DateTime.UtcNow.AddMinutes(Math.Max(1, options.ReminderCheckMinutes));
                }

                await using (var scope = scopes.CreateAsyncScope())
                {
                    var summary = await scope.ServiceProvider.GetRequiredService<NotificationService>().SendDueAsync(stoppingToken);
                    if (summary is { Sent: > 0 } or { Retrying: > 0 } or { Failed: > 0 })
                    {
                        LogSent(logger, summary.Sent, summary.Retrying, summary.Failed);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Notifications are switched off (Notifications:Enabled).")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Channel} notifications are generated but not sent: outside Production set Notifications:Redirect{Channel}To (or AllowRealRecipients).")]
    private static partial void LogHeld(ILogger logger, NotificationChannel channel);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification worker generated {Count} reminder/escalation notification(s).")]
    private static partial void LogReminders(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification worker sent {Sent}; {Retrying} will be retried; {Failed} failed.")]
    private static partial void LogSent(ILogger logger, int sent, int retrying, int failed);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notification worker pass failed; it is retried on the next pass.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
