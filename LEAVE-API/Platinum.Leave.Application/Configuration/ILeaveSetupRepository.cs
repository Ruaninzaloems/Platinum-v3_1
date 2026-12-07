using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Application.Configuration;

public interface ILeaveSetupRepository
{
    /// <summary>Returns the (single) leave setup row, or null when it has never been saved.</summary>
    Task<LeaveSetup?> GetAsync(CancellationToken cancellationToken);

    void Add(LeaveSetup setup);

    /// <summary>Queued with the setup; saved by the same <see cref="SaveChangesAsync"/>.</summary>
    void AddMasterApproverHistory(MasterApproverHistory history);

    /// <summary>Most recent first.</summary>
    Task<IReadOnlyList<MasterApproverHistory>> GetMasterApproverHistoryAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether V2 leave exists that depends on the Leave Start Date: any ledger entry (opening balances, accruals,
    /// approved transactions) or any transaction submitted for approval.
    /// </summary>
    Task<bool> HasLeaveTransactionsAsync(CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
