using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Infrastructure.Persistence.ApprovalWorkflows;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.PositionApprovals;
using Platinum.Leave.Infrastructure.Persistence.Users;

namespace Platinum.Leave.Infrastructure.Persistence.ApprovalRouting;

// Map the tables of docs/database/14-leave-approval-engine.sql (no EF migrations).

/// <summary>dbo.Leave_ApprovalInstance. Version is the concurrency token: every update is "WHERE Version = read".</summary>
internal sealed class ApprovalInstanceConfiguration : IEntityTypeConfiguration<ApprovalInstance>
{
    public void Configure(EntityTypeBuilder<ApprovalInstance> builder)
    {
        builder.ToTable("Leave_ApprovalInstance", "dbo");
        builder.HasKey(instance => instance.Id);
        builder.Property(instance => instance.Id).ValueGeneratedOnAdd();
        builder.Ignore(instance => instance.NewEvents);
        builder.Ignore(instance => instance.CurrentStep);
        builder.Ignore(instance => instance.Subject);
        builder.Ignore(instance => instance.RequesterEmployeeId);
        builder.Property(instance => instance.TransactionType).HasConversion<byte>();
        builder.Property(instance => instance.Method).HasConversion<byte>();
        builder.Property(instance => instance.WorkflowMatch).HasConversion<byte?>();
        builder.Property(instance => instance.WorkflowName).HasMaxLength(100);
        builder.Property(instance => instance.Status).HasConversion<byte>();
        builder.Property(instance => instance.Outcome).HasConversion<byte?>();
        builder.Property(instance => instance.Version).IsConcurrencyToken();
        builder.Property(instance => instance.SubmittedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(instance => instance.CompletedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.HasMany(instance => instance.Steps).WithOne(step => step.Instance).HasForeignKey(step => step.InstanceId).OnDelete(DeleteBehavior.NoAction);
        builder.Navigation(instance => instance.Steps).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ApprovalStepConfiguration : IEntityTypeConfiguration<ApprovalStep>
{
    public void Configure(EntityTypeBuilder<ApprovalStep> builder)
    {
        builder.ToTable("Leave_ApprovalStep", "dbo");
        builder.HasKey(step => step.Id);
        builder.Property(step => step.Id).ValueGeneratedOnAdd();
        builder.Property(step => step.RequiredRole).HasConversion<byte>();
        builder.Property(step => step.Status).HasConversion<byte>();
        builder.Property(step => step.ExceptionCode).HasConversion<byte?>();
        builder.Property(step => step.ExceptionMessage).HasMaxLength(ApprovalStep.ExceptionMessageMaxLength);
        builder.Property(step => step.Comment).HasMaxLength(ApprovalStep.CommentMaxLength);
        builder.Property(step => step.RoutedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(step => step.LastRoutingAttempt).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(step => step.ActivatedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(step => step.ClosedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.HasMany(step => step.Positions).WithOne(position => position.Step).HasForeignKey(position => position.StepId).OnDelete(DeleteBehavior.NoAction);
        builder.Navigation(step => step.Positions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>dbo.Leave_ApprovalStepPosition: only ever inserted (the repository has no update or delete path).</summary>
internal sealed class ApprovalStepPositionConfiguration : IEntityTypeConfiguration<ApprovalStepPosition>
{
    public void Configure(EntityTypeBuilder<ApprovalStepPosition> builder)
    {
        builder.ToTable("Leave_ApprovalStepPosition", "dbo");
        builder.HasKey(position => new { position.StepId, position.PositionId });
        builder.Property(position => position.PositionId).ValueGeneratedNever();
        builder.Property(position => position.PositionDescription).HasMaxLength(ApprovalStepPosition.DescriptionMaxLength).IsRequired();
        builder.Property(position => position.AssignedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

/// <summary>dbo.Leave_ApprovalEvent: append-only (TR_Leave_ApprovalEvent_AppendOnly).</summary>
internal sealed class ApprovalEventConfiguration : IEntityTypeConfiguration<ApprovalEvent>
{
    public void Configure(EntityTypeBuilder<ApprovalEvent> builder)
    {
        builder.ToTable("Leave_ApprovalEvent", "dbo", table => table.HasTrigger("TR_Leave_ApprovalEvent_AppendOnly"));
        builder.HasKey(approvalEvent => approvalEvent.Id);
        builder.Property(approvalEvent => approvalEvent.Id).ValueGeneratedOnAdd();
        builder.Property(approvalEvent => approvalEvent.EventType).HasConversion<byte>();
        builder.Property(approvalEvent => approvalEvent.TransactionType).HasConversion<byte>();
        builder.Property(approvalEvent => approvalEvent.PositionIds).HasMaxLength(ApprovalEvent.TextMaxLength);
        builder.Property(approvalEvent => approvalEvent.Detail).HasMaxLength(ApprovalEvent.TextMaxLength);
        builder.Property(approvalEvent => approvalEvent.Comment).HasMaxLength(ApprovalEvent.TextMaxLength);
        builder.Property(approvalEvent => approvalEvent.OccurredAt).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.HasOne(approvalEvent => approvalEvent.Instance).WithMany().HasForeignKey(approvalEvent => approvalEvent.InstanceId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(approvalEvent => approvalEvent.Step).WithMany().HasForeignKey(approvalEvent => approvalEvent.StepId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>
/// The employee balance lock: an exclusive, transaction-owned sp_getapplock per employee ("Platinum.Leave.Balance.{id}").
/// PostgreSQL would use pg_advisory_xact_lock on the same key.
/// </summary>
internal sealed class SqlEmployeeBalanceLock(PlatinumLeaveDbContext dbContext) : IEmployeeBalanceLock
{
    public const string ResourcePrefix = "Platinum.Leave.Balance.";

    public Task AcquireAsync(int employeeId, CancellationToken cancellationToken) =>
        SqlApplicationLock.AcquireAsync(dbContext, ResourcePrefix + employeeId.ToString(System.Globalization.CultureInfo.InvariantCulture), "employee balance", cancellationToken);
}

internal sealed class ApprovalRepository(PlatinumLeaveDbContext dbContext) : IApprovalRepository
{
    public async Task<ApprovalInstance?> GetAsync(int instanceId, CancellationToken cancellationToken) =>
        await WithRequesterAsync(await WithSteps(dbContext.Set<ApprovalInstance>()).FirstOrDefaultAsync(instance => instance.Id == instanceId, cancellationToken), cancellationToken);

    public async Task<ApprovalInstance?> GetCurrentAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return await WithRequesterAsync(await WithSteps(OfSubject(dbContext.Set<ApprovalInstance>(), subject))
            .FirstOrDefaultAsync(instance => instance.Status != ApprovalInstanceStatus.Superseded, cancellationToken), cancellationToken);
    }

    public async Task<short> GetLastRoundAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return await OfSubject(dbContext.Set<ApprovalInstance>().AsNoTracking(), subject)
            .Select(instance => (short?)instance.RoundNo)
            .MaxAsync(cancellationToken) ?? 0;
    }

    public async Task<IReadOnlyList<ApprovalInstance>> GetPendingAsync(CancellationToken cancellationToken) =>
        await WithRequestersAsync(await WithSteps(dbContext.Set<ApprovalInstance>().AsNoTracking())
            .Where(instance => instance.Status == ApprovalInstanceStatus.Pending)
            .ToListAsync(cancellationToken), cancellationToken);

    public async Task<IReadOnlyList<int>> GetPendingWithUnresolvedAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<ApprovalStep>().AsNoTracking()
            .Where(step => step.Status == ApprovalStepStatus.Unresolved && step.Instance!.Status == ApprovalInstanceStatus.Pending)
            .Select(step => step.InstanceId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ApprovalInstance>> GetRoundsAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return await WithRequestersAsync(await WithSteps(OfSubject(dbContext.Set<ApprovalInstance>().AsNoTracking(), subject))
            .OrderBy(instance => instance.RoundNo)
            .ToListAsync(cancellationToken), cancellationToken);
    }

    public async Task<IReadOnlyList<ApprovalEvent>> GetEventsAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var events = dbContext.Set<ApprovalEvent>().AsNoTracking();
        events = subject.IsRequest
            ? events.Where(e => e.LeaveRequestId == subject.Id)
            : subject.IsBatch
                ? events.Where(e => e.UploadBatchId == subject.Id)
                : subject.IsSchemeChange
                    ? events.Where(e => e.SchemeChangeId == subject.Id)
                    : events.Where(e => e.LeaveAdjustmentId == subject.Id);
        return await events.OrderBy(e => e.Id).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ApprovalInstance>> GetCurrentRunsAsync(
        IReadOnlyCollection<int> requestIds,
        IReadOnlyCollection<int> adjustmentIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requestIds);
        ArgumentNullException.ThrowIfNull(adjustmentIds);
        if (requestIds.Count == 0 && adjustmentIds.Count == 0)
        {
            return [];
        }

        return await WithRequestersAsync(await WithSteps(dbContext.Set<ApprovalInstance>().AsNoTracking())
            .Where(instance => instance.Status != ApprovalInstanceStatus.Superseded
                && ((instance.LeaveRequestId != null && requestIds.Contains(instance.LeaveRequestId.Value))
                    || (instance.LeaveAdjustmentId != null && adjustmentIds.Contains(instance.LeaveAdjustmentId.Value))))
            .ToListAsync(cancellationToken), cancellationToken);
    }

    public async Task<IReadOnlyList<ApprovalInstance>> GetCurrentBatchRunsAsync(IReadOnlyCollection<int> batchIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batchIds);
        if (batchIds.Count == 0)
        {
            return [];
        }

        return await WithRequestersAsync(await WithSteps(dbContext.Set<ApprovalInstance>().AsNoTracking())
            .Where(instance => instance.Status != ApprovalInstanceStatus.Superseded
                && instance.UploadBatchId != null && batchIds.Contains(instance.UploadBatchId.Value))
            .ToListAsync(cancellationToken), cancellationToken);
    }

    public void Add(ApprovalInstance instance) => dbContext.Set<ApprovalInstance>().Add(instance);

    public async Task SaveAsync(ApprovalInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        dbContext.Set<ApprovalEvent>().AddRange(instance.NewEvents);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        instance.ClearNewEvents();
    }

    public async Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, bool configurationLock, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (a submission, or a test that rolls everything back). A failed
        // unit of work is undone to a savepoint, as it would be rolled back on its own, and nothing it added stays tracked.
        if (dbContext.Database.CurrentTransaction is { } outer)
        {
            if (configurationLock)
            {
                await SqlApplicationLock.AcquireAsync(dbContext, ApprovalWorkflowRepository.LockResource, "approval configuration", cancellationToken, shared: true);
            }

            var savepoint = "pa_" + Guid.NewGuid().ToString("N")[..12];
            await outer.CreateSavepointAsync(savepoint, cancellationToken);
            OperationResult<T> joined;
            try
            {
                joined = await work();
            }
            catch
            {
                await outer.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                dbContext.ChangeTracker.Clear();
                throw;
            }

            if (joined.Status != OperationStatus.Succeeded)
            {
                await outer.RollbackToSavepointAsync(savepoint, cancellationToken);
                dbContext.ChangeTracker.Clear();
            }

            return joined;
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (configurationLock)
            {
                await SqlApplicationLock.AcquireAsync(dbContext, ApprovalWorkflowRepository.LockResource, "approval configuration", cancellationToken, shared: true);
            }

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
        finally
        {
            // A rolled-back or failed action must not leave half-applied entities tracked for the next one.
            dbContext.ChangeTracker.Clear();
        }
    }

    private static IQueryable<ApprovalInstance> WithSteps(IQueryable<ApprovalInstance> instances) =>
        instances.Include(instance => instance.Steps).ThenInclude(step => step.Positions).AsSplitQuery();

    private static IQueryable<ApprovalInstance> OfSubject(IQueryable<ApprovalInstance> instances, ApprovalSubjectRef subject) =>
        subject.IsRequest
            ? instances.Where(instance => instance.LeaveRequestId == subject.Id)
            : subject.IsBatch
                ? instances.Where(instance => instance.UploadBatchId == subject.Id)
                : subject.IsSchemeChange
                    ? instances.Where(instance => instance.SchemeChangeId == subject.Id)
                    : instances.Where(instance => instance.LeaveAdjustmentId == subject.Id);

    private async Task<ApprovalInstance?> WithRequesterAsync(ApprovalInstance? instance, CancellationToken cancellationToken) =>
        instance is null ? null : (await WithRequestersAsync([instance], cancellationToken))[0];

    /// <summary>
    /// A batch run's requester (the self-approval rule) is the employee linked to the user who uploaded the batch; it is
    /// not stored on the run, so it is set on every batch run loaded.
    /// </summary>
    private async Task<IReadOnlyList<ApprovalInstance>> WithRequestersAsync(List<ApprovalInstance> instances, CancellationToken cancellationToken)
    {
        var batchIds = instances.Where(i => i.UploadBatchId is not null).Select(i => i.UploadBatchId!.Value).Distinct().ToList();
        if (batchIds.Count == 0)
        {
            return instances;
        }

        var uploaders = await (
                from batch in dbContext.Set<UploadBatch>().AsNoTracking()
                join user in dbContext.Set<UserDetail>().AsNoTracking() on batch.SubmittedBy equals user.UserId into users
                from user in users.DefaultIfEmpty()
                where batchIds.Contains(batch.Id)
                select new { batch.Id, EmployeeId = user == null ? null : user.EmployeeId })
            .ToDictionaryAsync(row => row.Id, row => row.EmployeeId, cancellationToken);
        foreach (var instance in instances.Where(i => i.UploadBatchId is not null))
        {
            instance.UseBatchRequester(uploaders.GetValueOrDefault(instance.UploadBatchId!.Value) is int employee && employee > 0 ? employee : null);
        }

        return instances;
    }
}
