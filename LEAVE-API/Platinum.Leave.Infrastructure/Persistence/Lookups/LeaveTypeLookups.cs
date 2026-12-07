using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Configuration.LeaveTypes;

namespace Platinum.Leave.Infrastructure.Persistence.Lookups;

internal sealed class LeaveTypeLookups(PlatinumLeaveDbContext dbContext) : ILeaveTypeLookups
{
    public async Task<IReadOnlyList<LookupItem>> GetLeaveClassificationsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveClassificationRow>()
            .AsNoTracking()
            .OrderBy(row => row.Description)
            .Select(row => new LookupItem(row.Id, row.Description, row.Enabled, row.Color, row.Abbreviation))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LookupItem>> GetGendersAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<GenderRow>()
            .AsNoTracking()
            .OrderBy(row => row.Description)
            .Select(row => new LookupItem(row.Id, row.Description, row.Enabled))
            .ToListAsync(cancellationToken);

    private const int EarningTransactionType = 1;

    public async Task<IReadOnlyList<LookupItem>> GetSalaryHeadsAsync(CancellationToken cancellationToken) =>
        await (from head in dbContext.Set<SalaryHeadRow>().AsNoTracking()
               join code in dbContext.Set<Irp5CodeRow>().AsNoTracking() on head.Irp5CodeId equals code.Id
               where code.TransactionTypeId == EarningTransactionType
               orderby head.Name
               select new LookupItem(head.Id, head.Name.Trim(), head.Enabled == true && code.Enabled))
            .ToListAsync(cancellationToken);
}

internal sealed class ConditionOfServiceLookup(PlatinumLeaveDbContext dbContext) : Application.Configuration.LeaveSchemes.IConditionOfServiceLookup
{
    public async Task<IReadOnlyList<Application.Configuration.LeaveSchemes.ConditionOfServiceItem>> GetAllAsync(CancellationToken cancellationToken)
    {
        var rows = await dbContext.Set<ConditionOfServiceRow>()
            .AsNoTracking()
            .OrderBy(row => row.Code)
            .ToListAsync(cancellationToken);

        return [.. rows.Select(row => new Application.Configuration.LeaveSchemes.ConditionOfServiceItem(
            row.Id,
            row.Code.Trim(),
            row.Description.Trim(),
            row.Enabled,
            DateOnly.FromDateTime(row.StartDate),
            DateOnly.FromDateTime(row.EndDate)))];
    }
}
