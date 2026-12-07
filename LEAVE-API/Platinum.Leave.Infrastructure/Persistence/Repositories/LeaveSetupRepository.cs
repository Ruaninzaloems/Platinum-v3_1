using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Infrastructure.Persistence.Repositories;

internal sealed class LeaveSetupRepository(PlatinumLeaveDbContext dbContext) : ILeaveSetupRepository
{
    private static readonly LeaveRequestStatus[] SubmittedStatuses =
        [LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved, LeaveRequestStatus.CancellationRequested];

    // The table is a single-row settings table; ordering makes the choice deterministic if a second row appears.
    public Task<LeaveSetup?> GetAsync(CancellationToken cancellationToken) =>
        dbContext.LeaveSetups.OrderBy(setup => setup.Id).FirstOrDefaultAsync(cancellationToken);

    public void Add(LeaveSetup setup) => dbContext.LeaveSetups.Add(setup);

    public void AddMasterApproverHistory(MasterApproverHistory history) => dbContext.Set<MasterApproverHistory>().Add(history);

    public async Task<IReadOnlyList<MasterApproverHistory>> GetMasterApproverHistoryAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<MasterApproverHistory>().AsNoTracking()
            .OrderByDescending(history => history.ChangedDate).ThenByDescending(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task<bool> HasLeaveTransactionsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveRequests.LedgerEntryRow>().AnyAsync(cancellationToken)
        || await dbContext.Set<LeaveRequest>().AnyAsync(request => SubmittedStatuses.Contains(request.Status), cancellationToken)
        || await dbContext.Set<LeaveAdjustment>().AnyAsync(adjustment => SubmittedStatuses.Contains(adjustment.Status), cancellationToken);

    // One SaveChanges writes the setup and its Master Approver history in one transaction.
    public Task SaveChangesAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);
}
