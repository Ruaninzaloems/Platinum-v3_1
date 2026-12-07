using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Permissions;
using Platinum.Leave.Domain.Permissions;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.PositionApprovals;

namespace Platinum.Leave.Infrastructure.Persistence.Users;

internal sealed class RolePermissionChangeConfiguration : IEntityTypeConfiguration<RolePermissionChange>
{
    public void Configure(EntityTypeBuilder<RolePermissionChange> builder)
    {
        builder.ToTable("Leave_RolePermissionChange", "dbo");
        builder.HasKey(change => change.Id);
        builder.Property(change => change.Id).ValueGeneratedOnAdd();
        builder.Property(change => change.RoleDescription).HasMaxLength(50);
        builder.Property(change => change.ChangeType).HasConversion<byte>();
        builder.Property(change => change.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

/// <summary>
/// Leave Permissions over the EMS role tables. The only rows ever written are dbo.Sys_RolePermission rows whose
/// permission is in 3300-3399 (inserted or deleted one at a time; every other module's grants are untouched) and the
/// history in dbo.Leave_RolePermissionChange. Saves run one at a time under an exclusive sp_getapplock.
/// </summary>
internal sealed class LeaveRolePermissionRepository(PlatinumLeaveDbContext dbContext, TimeProvider timeProvider) : ILeaveRolePermissionRepository
{
    public const string LockResource = "Platinum.Leave.RolePermissions";

    public async Task<IReadOnlyList<LeavePermissionInfo>> GetPermissionsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<PermissionRow>()
            .AsNoTracking()
            .Where(permission => permission.Id >= LeavePermissions.FirstId && permission.Id <= LeavePermissions.LastId)
            .OrderBy(permission => permission.Id)
            .Select(permission => new LeavePermissionInfo(permission.Id, permission.Name, permission.Description, permission.Enabled))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RoleGrants>> GetRolesAsync(CancellationToken cancellationToken)
    {
        var roles = await dbContext.Set<RoleNameRow>().AsNoTracking().ToListAsync(cancellationToken);

        var grants = (await dbContext.Set<RolePermissionRow>()
                .AsNoTracking()
                .Where(grant => grant.PermissionId >= LeavePermissions.FirstId && grant.PermissionId <= LeavePermissions.LastId)
                .ToListAsync(cancellationToken))
            .ToLookup(grant => grant.RoleId, grant => grant.PermissionId);

        // Members whose delegation has not expired (the permission reader's rule, in whole local days).
        var today = timeProvider.GetLocalNow().Date;
        var userCounts = await dbContext.Set<UserRoleRow>()
            .AsNoTracking()
            .Where(member => member.DelegationExpiry == null || member.DelegationExpiry >= today)
            .GroupBy(member => member.RoleId)
            .Select(group => new { RoleId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(count => count.RoleId, count => count.Count, cancellationToken);

        return roles
            .OrderBy(role => role.Description.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(role => new RoleGrants(
                role.Id,
                role.Description.Trim(),
                role.Enabled,
                userCounts.GetValueOrDefault(role.Id),
                grants[role.Id].ToHashSet()))
            .ToList();
    }

    public async Task<IReadOnlyList<RoleMember>> GetMembersAsync(int roleId, CancellationToken cancellationToken)
    {
        var members = await (
                from member in dbContext.Set<UserRoleRow>().AsNoTracking()
                join user in dbContext.Set<UserDetail>().AsNoTracking() on member.UserId equals user.UserId
                where member.RoleId == roleId
                select new { user.UserId, user.UserName, user.FirstName, user.LastName, member.DelegationStart, member.DelegationExpiry })
            .ToListAsync(cancellationToken);

        return members
            .Select(member => new RoleMember(
                member.UserId,
                member.UserName.Trim(),
                $"{member.FirstName?.Trim()} {member.LastName?.Trim()}".Trim(),
                member.DelegationStart,
                member.DelegationExpiry))
            .OrderBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<RolePermissionChange>> GetHistoryAsync(int? roleId, int take, CancellationToken cancellationToken) =>
        await dbContext.Set<RolePermissionChange>()
            .AsNoTracking()
            .Where(change => roleId == null || change.RoleId == roleId)
            .OrderByDescending(change => change.ChangedDate)
            .ThenByDescending(change => change.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<OperationResult<T>> ExecuteLockedAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (e.g. a test that rolls everything back).
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await SqlApplicationLock.AcquireAsync(dbContext, LockResource, "role permission", cancellationToken);
            return await work();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await SqlApplicationLock.AcquireAsync(dbContext, LockResource, "role permission", cancellationToken);

        var result = await work();
        if (result.Status == OperationStatus.Succeeded)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken);
        }

        return result;
    }

    public async Task GrantAsync(int roleId, int permissionId, CancellationToken cancellationToken)
    {
        EnsureLeavePermission(permissionId);
        dbContext.Set<RolePermissionRow>().Add(new RolePermissionRow { RoleId = roleId, PermissionId = permissionId });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task RevokeAsync(int roleId, int permissionId, CancellationToken cancellationToken)
    {
        EnsureLeavePermission(permissionId);
        await dbContext.Set<RolePermissionRow>()
            .Where(grant => grant.RoleId == roleId && grant.PermissionId == permissionId)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public void AddHistory(IEnumerable<RolePermissionChange> changes) => dbContext.Set<RolePermissionChange>().AddRange(changes);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);

    // A backstop: nothing outside Platinum Leave's own range is ever written, whatever the caller passes.
    private static void EnsureLeavePermission(int permissionId)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(permissionId, LeavePermissions.FirstId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(permissionId, LeavePermissions.LastId);
    }
}
