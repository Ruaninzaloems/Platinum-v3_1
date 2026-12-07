using Platinum.Leave.Domain.SchemeChanges;

namespace Platinum.Leave.Application.SchemeChanges;

/// <summary>
/// Agreed rule Q5 (employment-change design §3): once a scheme change has taken effect, its ending types' balances are
/// closed as at the day before the effective date, so leave or adjustments on an ending type dated before the effective
/// date are refused. They must be captured before the change takes effect (or on a type of the new scheme).
/// </summary>
public sealed class SchemeChangeLeaveGuard(ISchemeChangeRepository changes, TimeProvider timeProvider)
{
    /// <summary>Why a transaction of the Leave Type dated <paramref name="firstDate"/> is refused, or null.</summary>
    public async Task<string?> RefusalAsync(int employeeId, int leaveTypeId, DateOnly firstDate, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
        var closing = (await changes.GetApprovedAsync(employeeId, cancellationToken))
            .Where(c => c.EffectiveDate <= today && firstDate < c.EffectiveDate)
            .FirstOrDefault(c => c.Decisions.Any(d => d.TypeGroup == SchemeChangeTypeGroup.Ending && d.LeaveTypeId == leaveTypeId));
        return closing is null
            ? null
            : $"This Leave Type ended for the employee with scheme change {closing.DocumentNumber} on {SchemeChangeChecks.Date(closing.EffectiveDate)}, " +
              $"and its balance has been closed. Transactions dated before {SchemeChangeChecks.Date(closing.EffectiveDate)} can no longer be captured on it.";
    }
}
