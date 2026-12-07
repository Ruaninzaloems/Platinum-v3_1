using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Authorization;

namespace Platinum.Leave.Infrastructure.Persistence.Users;

// Views of the EMS role tables (owned by EMS). The only write is LeaveRolePermissionRepository inserting and deleting
// dbo.Sys_RolePermission rows for Platinum Leave's own permissions (3300-3399), on Leave Permissions (3312).

/// <summary>dbo.User_UserRoles: a user's roles, optionally delegated for a period.</summary>
internal sealed class UserRoleRow
{
    public int UserId { get; set; }

    public int RoleId { get; set; }

    public DateTime? DelegationStart { get; set; }

    public DateTime? DelegationExpiry { get; set; }
}

/// <summary>dbo.Sys_RolePermission.</summary>
internal sealed class RolePermissionRow
{
    public int RoleId { get; set; }

    public int PermissionId { get; set; }
}

/// <summary>dbo.Sys_Permission (subset).</summary>
internal sealed class PermissionRow
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public bool Enabled { get; set; }
}

/// <summary>dbo.Sys_RoleName (subset).</summary>
internal sealed class RoleNameRow
{
    public int Id { get; set; }

    public string Description { get; set; } = string.Empty;

    public bool Enabled { get; set; }
}

internal sealed class RoleNameRowConfiguration : IEntityTypeConfiguration<RoleNameRow>
{
    public void Configure(EntityTypeBuilder<RoleNameRow> builder)
    {
        builder.ToTable("Sys_RoleName", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Role_ID").ValueGeneratedNever();
        builder.Property(row => row.Description).HasColumnName("RoleDesc").HasMaxLength(50).IsUnicode(false);
    }
}

internal sealed class UserRoleRowConfiguration : IEntityTypeConfiguration<UserRoleRow>
{
    public void Configure(EntityTypeBuilder<UserRoleRow> builder)
    {
        builder.ToTable("User_UserRoles", "dbo");
        builder.HasKey(row => new { row.UserId, row.RoleId });
        builder.Property(row => row.UserId).HasColumnName("UserID");
        builder.Property(row => row.RoleId).HasColumnName("RoleID");
        builder.Property(row => row.DelegationStart).HasColumnType("datetime");
        builder.Property(row => row.DelegationExpiry).HasColumnType("datetime");
    }
}

internal sealed class RolePermissionRowConfiguration : IEntityTypeConfiguration<RolePermissionRow>
{
    public void Configure(EntityTypeBuilder<RolePermissionRow> builder)
    {
        builder.ToTable("Sys_RolePermission", "dbo");
        builder.HasKey(row => new { row.PermissionId, row.RoleId });
        builder.Property(row => row.PermissionId).HasColumnName("PermissionID");
        builder.Property(row => row.RoleId).HasColumnName("RoleID");
    }
}

internal sealed class PermissionRowConfiguration : IEntityTypeConfiguration<PermissionRow>
{
    public void Configure(EntityTypeBuilder<PermissionRow> builder)
    {
        builder.ToTable("Sys_Permission", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Permission_ID").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("PermissionName");
        builder.Property(row => row.Description).HasColumnName("PermissionDesc");
    }
}

/// <summary>
/// Resolves Platinum Leave permissions from the EMS tables (rules on <see cref="IUserPermissionReader"/>). Leave
/// Permissions (3312) is removed for everyone while Leave Setup's AllowPermissionMaintenance is off.
/// </summary>
internal sealed class UserPermissionReader(PlatinumLeaveDbContext dbContext, TimeProvider timeProvider) : IUserPermissionReader
{
    public Task<bool> IsSuperUserAsync(int userId, CancellationToken cancellationToken) =>
        dbContext.Set<UserDetail>().AsNoTracking().Where(user => user.UserId == userId).Select(user => user.SuperUser).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlySet<int>> GetLeavePermissionsAsync(int userId, CancellationToken cancellationToken)
    {
        var granted = await GrantedAsync(userId, cancellationToken);
        if (granted.Contains(LeavePermissions.PermissionMaintenance)
            && !await dbContext.LeaveSetups.AsNoTracking().AnyAsync(setup => setup.AllowPermissionMaintenance, cancellationToken))
        {
            granted.Remove(LeavePermissions.PermissionMaintenance);
        }

        return granted;
    }

    private async Task<HashSet<int>> GrantedAsync(int userId, CancellationToken cancellationToken)
    {
        var leavePermissions = dbContext.Set<PermissionRow>()
            .AsNoTracking()
            .Where(permission => permission.Enabled && permission.Id >= LeavePermissions.FirstId && permission.Id <= LeavePermissions.LastId);

        var superUser = await dbContext.Set<UserDetail>()
            .AsNoTracking()
            .Where(user => user.UserId == userId)
            .Select(user => user.SuperUser)
            .FirstOrDefaultAsync(cancellationToken);
        if (superUser)
        {
            return (await leavePermissions.Select(permission => permission.Id).ToListAsync(cancellationToken)).ToHashSet();
        }

        // Delegations are compared in whole local days, as EMS stores and expires them (CAST(... AS DATE)).
        var today = timeProvider.GetLocalNow().Date;
        var tomorrow = today.AddDays(1);
        var granted = await (
                from role in dbContext.Set<UserRoleRow>().AsNoTracking()
                join rolePermission in dbContext.Set<RolePermissionRow>().AsNoTracking() on role.RoleId equals rolePermission.RoleId
                join permission in leavePermissions on rolePermission.PermissionId equals permission.Id
                where role.UserId == userId
                    && (role.DelegationStart == null || role.DelegationStart < tomorrow)
                    && (role.DelegationExpiry == null || role.DelegationExpiry >= today)
                select permission.Id)
            .Distinct()
            .ToListAsync(cancellationToken);
        return granted.ToHashSet();
    }
}
