using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Application.Configuration;

public sealed class LeaveSetupService(
    ILeaveSetupRepository repository,
    IPositionApprovalRepository positions,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string MasterApproverField = "MasterApproverPositionId";

    public const string LeaveStartDateLockedMessage =
        "The Leave Start Date can no longer be changed: V2 leave already depends on it (opening balances, accruals or " +
        "submitted and approved leave transactions).";

    public Task<LeaveSetup?> GetAsync(CancellationToken cancellationToken) => repository.GetAsync(cancellationToken);

    public Task<IReadOnlyList<MasterApproverHistory>> GetMasterApproverHistoryAsync(CancellationToken cancellationToken) =>
        repository.GetMasterApproverHistoryAsync(cancellationToken);

    /// <summary>
    /// Creates the setup row on first save, otherwise updates it. <paramref name="masterApproverPositionId"/> is the single
    /// Leave Master Approver position (null = none); it must be enabled and not obsolete, and every change of it is
    /// recorded in dbo.Leave_MasterApproverHistory in the same save.
    /// </summary>
    public async Task<SaveLeaveSetupResult> SaveAsync(LeaveSetupSettings settings, int? masterApproverPositionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var errors = settings.Validate().ToList();
        if (masterApproverPositionId is int positionId)
        {
            var position = await positions.GetPositionAsync(positionId, cancellationToken);
            if (position is null)
            {
                errors.Add(new(MasterApproverField, "Select a valid position as the Master Approver."));
            }
            else if (!position.IsActive)
            {
                errors.Add(new(MasterApproverField, $"{position.Description} is disabled or obsolete; choose another Master Approver position."));
            }
        }

        var setup = await repository.GetAsync(cancellationToken);

        // Opening balances are dated at the Leave Start Date and accruals start from it; moving it would leave them
        // wrong (accrual design, 2026-11-05). Once V2 leave exists the date is fixed.
        if (setup is not null && setup.LeaveStartDate != settings.LeaveStartDate && await repository.HasLeaveTransactionsAsync(cancellationToken))
        {
            errors.Add(new(nameof(LeaveSetupSettings.LeaveStartDate), LeaveStartDateLockedMessage));
        }

        if (errors.Count > 0)
        {
            return SaveLeaveSetupResult.Invalid(errors);
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        if (setup is null)
        {
            setup = LeaveSetup.Create(settings, userId, now);
            repository.Add(setup);
        }
        else
        {
            setup.Update(settings, userId, now);
        }

        var previous = setup.ChangeMasterApprover(masterApproverPositionId);
        if (previous != masterApproverPositionId)
        {
            repository.AddMasterApproverHistory(MasterApproverHistory.Record(previous, masterApproverPositionId, userId, now));
        }

        await repository.SaveChangesAsync(cancellationToken);
        return SaveLeaveSetupResult.Saved(setup);
    }

    // The audit columns store whole seconds; truncate so the returned value matches what was persisted.
    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}

public sealed record SaveLeaveSetupResult(LeaveSetup? Setup, IReadOnlyList<LeaveSetupValidationError> Errors)
{
    public static SaveLeaveSetupResult Saved(LeaveSetup setup) => new(setup, []);

    public static SaveLeaveSetupResult Invalid(IReadOnlyList<LeaveSetupValidationError> errors) => new(null, errors);
}
