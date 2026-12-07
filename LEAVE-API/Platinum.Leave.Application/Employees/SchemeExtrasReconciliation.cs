using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <param name="Impact">The preview when the scheme change affects additional Leave Types; null when it does not.</param>
/// <param name="Problem">Why the confirmation does not cover the impact (missing, stale or unresolved); null when it does.</param>
/// <param name="Refused">The pre-engine gate refused direct changes for an affected employee.</param>
public sealed record SchemeExtrasCheck(ExtrasImpact? Impact, string? Problem, string? Refused)
{
    public static SchemeExtrasCheck None { get; } = new(null, null, null);
}

/// <summary>
/// Scheme maintenance side of U3: a scheme's links decide what its employees' additional Leave Types supersede.
/// <see cref="CheckAsync"/> runs inside the scheme save's locked transaction before anything is written;
/// <see cref="ApplyAsync"/> runs after the scheme and its links are saved and re-plans with the saved link Ids.
/// </summary>
public interface ISchemeExtrasReconciliation
{
    Task<SchemeExtrasCheck> CheckAsync(SchemeFacts proposed, ExtrasConfirmation confirmation, CancellationToken cancellationToken);

    /// <summary>Applies the confirmed plan; throws <see cref="ConcurrencyConflictException"/> when it no longer matches <paramref name="expectedToken"/>.</summary>
    Task ApplyAsync(SchemeFacts saved, ExtrasConfirmation confirmation, string expectedToken, CancellationToken cancellationToken);
}

public sealed class SchemeExtrasReconciliation(
    IEmployeeExtraRepository extras,
    IEmployeeLeaveDataReader reader,
    IEmployeeLeaveUsage usage,
    ICurrentUser currentUser,
    TimeProvider timeProvider) : ISchemeExtrasReconciliation
{
    public async Task<SchemeExtrasCheck> CheckAsync(SchemeFacts proposed, ExtrasConfirmation confirmation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentNullException.ThrowIfNull(confirmation);

        var (plans, names) = await PlanAsync(proposed, resolutions: null, cancellationToken);
        if (plans.Count == 0)
        {
            return SchemeExtrasCheck.None;
        }

        var impact = ExtraReconciliation.Impact(plans, names);
        foreach (var plan in plans)
        {
            var check = await usage.CheckAsync(plan.EmployeeId, cancellationToken);
            if (!check.Allowed)
            {
                return new SchemeExtrasCheck(impact, null,
                    $"{plan.EmployeeName}: {check.Message ?? "direct changes are not allowed for this employee."}");
            }
        }

        return new SchemeExtrasCheck(impact, ExtraReconciliation.ConfirmationProblem(impact, confirmation), null);
    }

    public async Task ApplyAsync(SchemeFacts saved, ExtrasConfirmation confirmation, string expectedToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(confirmation);

        var (basePlans, names) = await PlanAsync(saved, resolutions: null, cancellationToken);
        if (!string.Equals(ExtraReconciliation.Impact(basePlans, names).Token, expectedToken, StringComparison.Ordinal))
        {
            throw new ConcurrencyConflictException(ExtraReconciliation.PreviewChangedMessage);
        }

        var (plans, _) = await PlanAsync(saved, confirmation.Resolutions, cancellationToken);
        var userId = currentUser.UserId;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        now = new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
        var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
        foreach (var plan in plans)
        {
            foreach (var row in plan.Rows)
            {
                await ExtraReconciliation.ApplyAsync(extras, plan.EmployeeId, row, null, confirmation.TrimmedChangeReason, userId, now, today, cancellationToken);
            }
        }
    }

    private async Task<(List<EmployeeExtrasPlan> Plans, Dictionary<int, string> Names)> PlanAsync(
        SchemeFacts scheme,
        IReadOnlyDictionary<int, ExtraResolution>? resolutions,
        CancellationToken cancellationToken)
    {
        var employees = await extras.GetSchemeEmployeesWithExtrasAsync(scheme.Id, cancellationToken);
        if (employees.Count == 0)
        {
            return ([], []);
        }

        var schemes = (await reader.LoadSchemesAsync(cancellationToken)).ToDictionary(s => s.Id);
        schemes[scheme.Id] = scheme;
        var names = (await reader.LoadLeaveTypesAsync(cancellationToken)).ToDictionary(t => t.Id, t => t.Description);
        var plans = employees
            .Select(e => new EmployeeExtrasPlan(e.EmployeeId, e.EmployeeName, ExtraReconciliation.Plan(e.Assignments, e.Extras, schemes, resolutions)))
            .Where(p => p.Rows.Count > 0)
            .ToList();
        return (plans, names);
    }
}
