using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.ApprovalWorkflows;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.Employees;
using Platinum.Leave.Infrastructure.Persistence.PositionApprovals;

namespace Platinum.Leave.Infrastructure.Persistence.ApprovalWorkflows;

// Map the tables of docs/database/13-leave-approval-workflows.sql (no EF migrations).

/// <summary>dbo.Leave_ApprovalSetup. Concurrency is the repository's conditional UPDATE on Version.</summary>
internal sealed class ApprovalSetupConfiguration : IEntityTypeConfiguration<ApprovalSetup>
{
    public void Configure(EntityTypeBuilder<ApprovalSetup> builder)
    {
        builder.ToTable("Leave_ApprovalSetup", "dbo");
        builder.HasKey(setup => setup.TransactionType);
        builder.Property(setup => setup.TransactionType).HasConversion<byte>().ValueGeneratedNever();
        builder.Property(setup => setup.Method).HasConversion<byte>();
        builder.Property(setup => setup.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(setup => setup.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

internal sealed class ApprovalWorkflowConfiguration : IEntityTypeConfiguration<ApprovalWorkflow>
{
    public void Configure(EntityTypeBuilder<ApprovalWorkflow> builder)
    {
        builder.ToTable("Leave_ApprovalWorkflow", "dbo");
        builder.HasKey(workflow => workflow.Id);
        builder.Property(workflow => workflow.Id).ValueGeneratedOnAdd();
        builder.Ignore(workflow => workflow.Scope);
        builder.Property(workflow => workflow.TransactionType).HasConversion<byte>();
        builder.Property(workflow => workflow.Name).HasMaxLength(ApprovalWorkflow.NameMaxLength).IsRequired();
        builder.HasOne<DepartmentRow>().WithMany().HasForeignKey(workflow => workflow.DepartmentId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<DivisionRow>().WithMany().HasForeignKey(workflow => workflow.DivisionId).OnDelete(DeleteBehavior.NoAction);
        builder.Property(workflow => workflow.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(workflow => workflow.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

internal sealed class ApprovalWorkflowPositionConfiguration : IEntityTypeConfiguration<ApprovalWorkflowPosition>
{
    public void Configure(EntityTypeBuilder<ApprovalWorkflowPosition> builder)
    {
        builder.ToTable("Leave_ApprovalWorkflowPosition", "dbo");
        builder.HasKey(row => new { row.WorkflowId, row.LevelNo, row.PositionId });
        builder.HasOne<ApprovalWorkflow>().WithMany().HasForeignKey(row => row.WorkflowId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<PositionRow>().WithMany().HasForeignKey(row => row.PositionId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ApprovalConfigHistoryConfiguration : IEntityTypeConfiguration<ApprovalConfigHistory>
{
    public void Configure(EntityTypeBuilder<ApprovalConfigHistory> builder)
    {
        builder.ToTable("Leave_ApprovalConfigHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();
        builder.Property(history => history.TransactionType).HasConversion<byte>();
        builder.Property(history => history.Field).HasMaxLength(ApprovalConfigHistory.FieldMaxLength).IsRequired();
        builder.Property(history => history.PreviousValue).HasMaxLength(ApprovalConfigHistory.ValueMaxLength);
        builder.Property(history => history.NewValue).HasMaxLength(ApprovalConfigHistory.ValueMaxLength);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

internal sealed class ApprovalWorkflowRepository(PlatinumLeaveDbContext dbContext) : IApprovalWorkflowRepository
{
    public const string LockResource = "Platinum.Leave.ApprovalConfiguration";

    public async Task<IReadOnlyList<ApprovalSetup>> GetSetupsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<ApprovalSetup>().AsNoTracking().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ApprovalWorkflow>> GetWorkflowsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<ApprovalWorkflow>().AsNoTracking().OrderBy(w => w.TransactionType).ThenBy(w => w.Name).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ApprovalWorkflowPosition>> GetWorkflowPositionsAsync(int? workflowId, CancellationToken cancellationToken) =>
        await dbContext.Set<ApprovalWorkflowPosition>().AsNoTracking()
            .Where(row => workflowId == null || row.WorkflowId == workflowId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ApprovalConfigHistory>> GetHistoryAsync(ApprovalTransactionType? type, int? workflowId, CancellationToken cancellationToken) =>
        await dbContext.Set<ApprovalConfigHistory>().AsNoTracking()
            .Where(h => (type == null || h.TransactionType == type) && (workflowId == null || h.WorkflowId == workflowId))
            .OrderByDescending(h => h.ChangedDate).ThenByDescending(h => h.Id)
            .ToListAsync(cancellationToken);

    public Task<int?> GetEmployeePositionIdAsync(int employeeId, CancellationToken cancellationToken) =>
        dbContext.Set<EmployeeRow>().AsNoTracking()
            .Where(e => e.Id == employeeId)
            .Select(e => e.PositionId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (e.g. a test that rolls everything back).
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await SqlApplicationLock.AcquireAsync(dbContext, LockResource, "approval configuration", cancellationToken);
            return await work();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await SqlApplicationLock.AcquireAsync(dbContext, LockResource, "approval configuration", cancellationToken);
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

    public async Task InsertSetupAsync(ApprovalSetup setup, CancellationToken cancellationToken)
    {
        dbContext.Set<ApprovalSetup>().Add(setup);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateSetupAsync(ApprovalSetup updated, int expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);

        var affected = await dbContext.Set<ApprovalSetup>()
            .Where(s => s.TransactionType == updated.TransactionType && s.Version == expectedVersion)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.Method, updated.Method)
                .SetProperty(s => s.OrganogramLevels, updated.OrganogramLevels)
                .SetProperty(s => s.Version, updated.Version)
                .SetProperty(s => s.ModifiedBy, updated.ModifiedBy)
                .SetProperty(s => s.ModifiedDate, updated.ModifiedDate),
                cancellationToken);
        return affected == 1;
    }

    public async Task InsertWorkflowAsync(ApprovalWorkflow workflow, CancellationToken cancellationToken)
    {
        dbContext.Set<ApprovalWorkflow>().Add(workflow);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public Task<bool> WorkflowHasRunsAsync(int workflowId, CancellationToken cancellationToken) =>
        dbContext.Set<Domain.ApprovalRouting.ApprovalInstance>().AnyAsync(instance => instance.WorkflowId == workflowId, cancellationToken);

    public async Task<bool> TryUpdateWorkflowAsync(ApprovalWorkflow updated, int expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);

        try
        {
            var affected = await dbContext.Set<ApprovalWorkflow>()
                .Where(w => w.Id == updated.Id && w.Version == expectedVersion)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(w => w.TransactionType, updated.TransactionType)
                    .SetProperty(w => w.Name, updated.Name)
                    .SetProperty(w => w.DepartmentId, updated.DepartmentId)
                    .SetProperty(w => w.DivisionId, updated.DivisionId)
                    .SetProperty(w => w.IsActive, updated.IsActive)
                    .SetProperty(w => w.Version, updated.Version)
                    .SetProperty(w => w.ModifiedBy, updated.ModifiedBy)
                    .SetProperty(w => w.ModifiedDate, updated.ModifiedDate),
                    cancellationToken);
            return affected == 1;
        }
        catch (DbUpdateException exception) when (DbExceptionTranslator.IsUniqueViolation(exception, out var name))
        {
            throw new Application.Abstractions.UniqueConstraintViolationException(name, "A unique index rejected the change.", exception);
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number is 2601 or 2627)
        {
            var match = System.Text.RegularExpressions.Regex.Match(exception.Message, @"(?:unique index|constraint) '(?<name>[^']+)'");
            throw new Application.Abstractions.UniqueConstraintViolationException(match.Success ? match.Groups["name"].Value : null,
                "A unique index rejected the change.", exception);
        }
    }

    public async Task ReplaceWorkflowPositionsAsync(int workflowId, IReadOnlyList<ApprovalWorkflowPosition> positions, CancellationToken cancellationToken)
    {
        await dbContext.Set<ApprovalWorkflowPosition>().Where(row => row.WorkflowId == workflowId).ExecuteDeleteAsync(cancellationToken);
        dbContext.Set<ApprovalWorkflowPosition>().AddRange(positions);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task AddHistoryAsync(IReadOnlyList<ApprovalConfigHistory> history, CancellationToken cancellationToken)
    {
        dbContext.Set<ApprovalConfigHistory>().AddRange(history);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }
}
