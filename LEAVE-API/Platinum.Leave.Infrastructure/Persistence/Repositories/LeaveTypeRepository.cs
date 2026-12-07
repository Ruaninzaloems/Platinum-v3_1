using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Infrastructure.Persistence.Lookups;

namespace Platinum.Leave.Infrastructure.Persistence.Repositories;

internal sealed class LeaveTypeRepository(PlatinumLeaveDbContext dbContext) : ILeaveTypeRepository
{
    public async Task<IReadOnlyList<LeaveTypeSummary>> SearchAsync(string? search, CancellationToken cancellationToken)
    {
        var types = dbContext.Set<LeaveType>().AsNoTracking();
        if (search is not null)
        {
            // LOWER() keeps the match case-insensitive on PostgreSQL as well as on the CI SQL Server collation.
            var term = search.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL LOWER(); culture overloads are not translatable.
            types = types.Where(type => type.Description.ToLower().Contains(term));
#pragma warning restore CA1304, CA1311, CA1862
        }

        return await types
            .OrderBy(type => type.Description)
            .Select(type => new LeaveTypeSummary(
                type.Id,
                type.Description,
                type.LeaveClassificationId,
                dbContext.Set<LeaveClassificationRow>()
                    .Where(classification => classification.Id == type.LeaveClassificationId)
                    .Select(classification => classification.Description)
                    .FirstOrDefault(),
                type.LeaveBaseType,
                type.BalanceUnit,
                type.StartDate,
                type.EndDate,
                type.Rules.Count))
            .ToListAsync(cancellationToken);
    }

    public Task<LeaveType?> GetAsync(int id, CancellationToken cancellationToken) =>
        dbContext.Set<LeaveType>()
            .Include(type => type.Rules)
            .FirstOrDefaultAsync(type => type.Id == id, cancellationToken);

    public Task<bool> DescriptionExistsAsync(string description, int? excludingId, CancellationToken cancellationToken)
    {
        var lowered = description.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL LOWER(); culture overloads are not translatable.
        return dbContext.Set<LeaveType>()
            .AnyAsync(type => type.Description.ToLower() == lowered && type.Id != excludingId, cancellationToken);
#pragma warning restore CA1304, CA1311, CA1862
    }

    public async Task<IReadOnlyList<LeaveTypeHistory>> GetHistoryAsync(int leaveTypeId, CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveTypeHistory>()
            .AsNoTracking()
            .Where(history => history.LeaveTypeId == leaveTypeId)
            .OrderBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LeaveTypeRuleHistory>> GetRuleHistoryAsync(int leaveTypeId, CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveTypeRuleHistory>()
            .AsNoTracking()
            .Where(history => history.LeaveTypeId == leaveTypeId)
            .OrderBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public void Add(LeaveType leaveType) => dbContext.Set<LeaveType>().Add(leaveType);

    public void AddHistory(LeaveTypeHistory history) => dbContext.Set<LeaveTypeHistory>().Add(history);

    public void AddRuleHistory(LeaveTypeRuleHistory history) => dbContext.Set<LeaveTypeRuleHistory>().Add(history);

    public Task SaveChangesAsync(CancellationToken cancellationToken) =>
        DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);

    public async Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (e.g. a test that rolls everything back).
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await work();
            return;
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await work();
        await transaction.CommitAsync(cancellationToken);
    }
}
