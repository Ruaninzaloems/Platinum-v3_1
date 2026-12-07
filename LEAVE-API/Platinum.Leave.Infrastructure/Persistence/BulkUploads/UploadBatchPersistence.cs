using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.BulkUploads;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Infrastructure.Persistence.Configurations;

namespace Platinum.Leave.Infrastructure.Persistence.BulkUploads;

/// <summary>dbo.Leave_UploadBatch (docs/database/17-leave-upload-batches.sql). Version is the concurrency token.</summary>
internal sealed class UploadBatchConfiguration : IEntityTypeConfiguration<UploadBatch>
{
    public void Configure(EntityTypeBuilder<UploadBatch> builder)
    {
        builder.ToTable("Leave_UploadBatch", "dbo");
        builder.HasKey(batch => batch.Id);
        builder.Property(batch => batch.Id).ValueGeneratedOnAdd();
        builder.Ignore(batch => batch.DocumentNumber);
        builder.Property(batch => batch.UploadType).HasConversion<byte>();
        builder.Property(batch => batch.Status).HasConversion<byte>();
        builder.Property(batch => batch.FileName).HasMaxLength(UploadBatch.FileNameMaxLength).IsRequired();
        builder.Property(batch => batch.Comment).HasMaxLength(UploadBatch.CommentMaxLength);
        builder.Property(batch => batch.DecisionReason).HasMaxLength(UploadBatch.DecisionReasonMaxLength);
        builder.Property(batch => batch.CancellationReason).HasMaxLength(UploadBatch.CancellationReasonMaxLength);
        builder.Property(batch => batch.Version).IsConcurrencyToken();
        builder.Property(batch => batch.SubmittedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(batch => batch.DecisionDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(batch => batch.CancelledDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

internal sealed class UploadBatchRepository(PlatinumLeaveDbContext dbContext) : IUploadBatchRepository
{
    public Task<UploadBatch?> GetAsync(int id, CancellationToken cancellationToken) =>
        dbContext.Set<UploadBatch>().FirstOrDefaultAsync(batch => batch.Id == id, cancellationToken);

    public void Add(UploadBatch batch) => dbContext.Set<UploadBatch>().Add(batch);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);

    public async Task<IReadOnlyList<UploadBatchMember>> GetMembersAsync(int batchId, CancellationToken cancellationToken)
    {
        var requests = await dbContext.Set<LeaveRequest>().AsNoTracking()
            .Where(request => request.UploadBatchId == batchId)
            .OrderBy(request => request.Id)
            .Select(request => new { request.Id, request.EmployeeId, request.Source })
            .ToListAsync(cancellationToken);
        var adjustments = await dbContext.Set<LeaveAdjustment>().AsNoTracking()
            .Where(adjustment => adjustment.UploadBatchId == batchId)
            .OrderBy(adjustment => adjustment.Id)
            .Select(adjustment => new { adjustment.Id, adjustment.EmployeeId, adjustment.AdjustmentType })
            .ToListAsync(cancellationToken);

        return
        [
            .. requests.Select(r => new UploadBatchMember(
                new ApprovalSubjectRef(r.Source == LeaveRequestSource.SelfService ? ApprovalTransactionType.SelfService : ApprovalTransactionType.CaptureLeave, r.Id),
                r.EmployeeId)),
            .. adjustments.Select(a => new UploadBatchMember(
                new ApprovalSubjectRef(a.AdjustmentType switch
                {
                    LeaveAdjustmentType.OpeningBalance => ApprovalTransactionType.OpeningBalance,
                    LeaveAdjustmentType.Encashment => ApprovalTransactionType.Encashment,
                    _ => ApprovalTransactionType.Adjustment,
                }, a.Id),
                a.EmployeeId)),
        ];
    }

    public async Task<IReadOnlyDictionary<int, int>> GetUploadersAsync(IReadOnlyCollection<int> batchIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batchIds);
        if (batchIds.Count == 0)
        {
            return new Dictionary<int, int>();
        }

        return await dbContext.Set<UploadBatch>().AsNoTracking()
            .Where(batch => batchIds.Contains(batch.Id))
            .ToDictionaryAsync(batch => batch.Id, batch => batch.SubmittedBy, cancellationToken);
    }

    public async Task<IReadOnlyList<UploadBatchSummary>> SearchAsync(IReadOnlyCollection<int>? batchIds, CancellationToken cancellationToken)
    {
        var batches = dbContext.Set<UploadBatch>().AsNoTracking();
        if (batchIds is not null)
        {
            batches = batches.Where(batch => batchIds.Contains(batch.Id));
        }

        var rows = await batches.OrderByDescending(batch => batch.Id).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.Select(batch => batch.Id).ToList();
        var requestLines = await dbContext.Set<LeaveRequest>().AsNoTracking()
            .Where(request => request.UploadBatchId != null && ids.Contains(request.UploadBatchId.Value))
            .Select(request => new { BatchId = request.UploadBatchId!.Value, request.EmployeeId, Units = request.TotalUnits })
            .ToListAsync(cancellationToken);
        var adjustmentLines = await dbContext.Set<LeaveAdjustment>().AsNoTracking()
            .Where(adjustment => adjustment.UploadBatchId != null && ids.Contains(adjustment.UploadBatchId.Value))
            .Select(adjustment => new { BatchId = adjustment.UploadBatchId!.Value, adjustment.EmployeeId, adjustment.Units })
            .ToListAsync(cancellationToken);
        var lines = requestLines.Select(l => (l.BatchId, l.EmployeeId, l.Units))
            .Concat(adjustmentLines.Select(l => (l.BatchId, l.EmployeeId, l.Units)))
            .ToLookup(l => l.BatchId);

        return [.. rows.Select(batch => new UploadBatchSummary(
            batch.Id,
            batch.UploadType,
            batch.FileName,
            batch.LineCount,
            lines[batch.Id].Select(l => l.EmployeeId).Distinct().Count(),
            lines[batch.Id].Sum(l => l.Units),
            batch.Status,
            batch.SubmittedBy,
            batch.SubmittedDate,
            batch.DecisionDate))];
    }
}
