using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Infrastructure.Persistence;

/// <summary>
/// Maps the existing Platinum/EMS schema. Entities are added per functional area once their
/// table design has been approved.
/// </summary>
public sealed class PlatinumLeaveDbContext(DbContextOptions<PlatinumLeaveDbContext> options)
    : DbContext(options)
{
    public DbSet<LeaveSetup> LeaveSetups => Set<LeaveSetup>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PlatinumLeaveDbContext).Assembly);
    }
}
