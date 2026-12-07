using Platinum.Leave.Application.Abstractions;

namespace Platinum.Leave.Application.ApprovalRouting;

/// <summary>
/// When the automatic retry of unresolved approval steps last ran in this API process (a singleton). There is no
/// timer: retries run after Leave configuration changes and at controlled points (approval queue and exception reads,
/// approval actions), at most once per <see cref="Interval"/> except when forced.
/// </summary>
public sealed class ApprovalRetrySchedule(TimeProvider timeProvider)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private long lastRunTicks = long.MinValue;

    /// <summary>Claims the next run: true when it is due (or forced); a concurrent caller that loses gets false.</summary>
    public bool TryClaim(bool force)
    {
        var now = timeProvider.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref lastRunTicks);
        if (!force && last != long.MinValue && now - last < Interval.Ticks)
        {
            return false;
        }

        return Interlocked.CompareExchange(ref lastRunTicks, now, last) == last;
    }
}

/// <summary>
/// Runs <see cref="ApprovalEngine.RetryUnresolvedAsync"/> when due. Changes made through Overtime or EMS never reach
/// Leave code, so instead of detecting them the open exceptions are re-evaluated against the current configuration.
/// </summary>
public sealed class ApprovalRetryTrigger(ApprovalEngine engine, ApprovalRetrySchedule schedule)
{
    /// <summary>At a controlled check point: retries when due. A busy configuration lock just postpones it.</summary>
    public async Task RunIfDueAsync(CancellationToken cancellationToken)
    {
        if (!schedule.TryClaim(force: false))
        {
            return;
        }

        try
        {
            await engine.RetryUnresolvedAsync(cancellationToken);
        }
        catch (ConfigurationLockUnavailableException)
        {
            // A configuration save holds the lock; that save triggers its own retry afterwards.
        }
    }

    /// <summary>After a Leave configuration change, or on "Retry now": retries immediately; returns the runs changed.</summary>
    public async Task<int> RunNowAsync(CancellationToken cancellationToken)
    {
        schedule.TryClaim(force: true);
        return await engine.RetryUnresolvedAsync(cancellationToken);
    }
}
