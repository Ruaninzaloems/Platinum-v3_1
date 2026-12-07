using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Infrastructure.Persistence.Repositories;

internal sealed class LeaveSchemeRepository(PlatinumLeaveDbContext dbContext) : ILeaveSchemeRepository, ILeaveTypeSchemeLinks
{
    public async Task<IReadOnlyList<LeaveSchemeSummary>> SearchAsync(string? search, DateOnly today, CancellationToken cancellationToken)
    {
        var schemes = dbContext.Set<LeaveScheme>().AsNoTracking();
        if (search is not null)
        {
            var term = search.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL LOWER(); culture overloads are not translatable.
            schemes = schemes.Where(scheme => scheme.Description.ToLower().Contains(term));
#pragma warning restore CA1304, CA1311, CA1862
        }

        return await schemes
            .OrderBy(scheme => scheme.Description)
            .Select(scheme => new LeaveSchemeSummary(
                scheme.Id,
                scheme.Description,
                scheme.ConditionOfServiceId,
                scheme.StartDate,
                scheme.EndDate,
                scheme.Links.Count(link => link.StartDate <= today && today <= link.EndDate),
                scheme.Links.Count))
            .ToListAsync(cancellationToken);
    }

    public Task<LeaveScheme?> GetAsync(int id, CancellationToken cancellationToken) =>
        dbContext.Set<LeaveScheme>()
            .Include(scheme => scheme.Links)
            .FirstOrDefaultAsync(scheme => scheme.Id == id, cancellationToken);

    public Task<bool> DescriptionExistsAsync(string description, int? excludingId, CancellationToken cancellationToken)
    {
        var lowered = description.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL LOWER(); culture overloads are not translatable.
        return dbContext.Set<LeaveScheme>()
            .AnyAsync(scheme => scheme.Description.ToLower() == lowered && scheme.Id != excludingId, cancellationToken);
#pragma warning restore CA1304, CA1311, CA1862
    }

    public async Task<IReadOnlyList<LeaveType>> GetLeaveTypesAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveType>()
            .AsNoTracking()
            .Include(type => type.Rules)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LeaveSchemeHistory>> GetHistoryAsync(int leaveSchemeId, CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveSchemeHistory>()
            .AsNoTracking()
            .Where(history => history.LeaveSchemeId == leaveSchemeId)
            .OrderBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LeaveSchemeLeaveTypeHistory>> GetLinkHistoryAsync(int leaveSchemeId, CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveSchemeLeaveTypeHistory>()
            .AsNoTracking()
            .Where(history => history.LeaveSchemeId == leaveSchemeId)
            .OrderBy(history => history.Id)
            .ToListAsync(cancellationToken);

    /// <summary>Scheme links using a Leave Type (any scheme, including ended ones).</summary>
    public async Task<IReadOnlyList<LeaveTypeSchemeLink>> GetLinksAsync(int leaveTypeId, CancellationToken cancellationToken) =>
        await (from link in dbContext.Set<LeaveSchemeLeaveType>().AsNoTracking()
               join scheme in dbContext.Set<LeaveScheme>() on link.LeaveSchemeId equals scheme.Id
               where link.LeaveTypeId == leaveTypeId
               orderby scheme.Description, link.StartDate
               select new LeaveTypeSchemeLink(scheme.Id, scheme.Description, link.StartDate, link.EndDate))
            .ToListAsync(cancellationToken);

    public void Add(LeaveScheme scheme) => dbContext.Set<LeaveScheme>().Add(scheme);

    public void AddHistory(LeaveSchemeHistory history) => dbContext.Set<LeaveSchemeHistory>().Add(history);

    public void AddLinkHistory(LeaveSchemeLeaveTypeHistory history) => dbContext.Set<LeaveSchemeLeaveTypeHistory>().Add(history);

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

