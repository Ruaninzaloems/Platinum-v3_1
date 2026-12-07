using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.Employees;

namespace Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

/// <summary>dbo.Leave_Document (docs/database/07-leave-documents.sql).</summary>
internal sealed class LeaveDocumentConfiguration : IEntityTypeConfiguration<LeaveDocument>
{
    public void Configure(EntityTypeBuilder<LeaveDocument> builder)
    {
        builder.ToTable("Leave_Document", "dbo");
        builder.HasKey(document => document.Id);
        builder.Property(document => document.Id).ValueGeneratedOnAdd();
        builder.Property(document => document.Description).HasMaxLength(LeaveDocument.DescriptionMaxLength);
        builder.Property(document => document.OriginalFileName).HasMaxLength(LeaveDocument.FileNameMaxLength).IsRequired();
        builder.Property(document => document.ContentType).HasMaxLength(LeaveDocument.ContentTypeMaxLength).IsRequired();
        builder.Property(document => document.Sha256).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(document => document.StorageProvider).HasConversion<byte>();
        builder.Property(document => document.StorageKey).HasMaxLength(1000).IsRequired();
        builder.Property(document => document.DeletedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(document => document.UploadedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

internal sealed class LeaveDocumentRepository(PlatinumLeaveDbContext dbContext) : ILeaveDocumentRepository
{
    public async Task<IReadOnlyList<LeaveDocument>> GetForOwnerAsync(DocumentOwnerRef owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var query = dbContext.Set<LeaveDocument>().AsNoTracking().Where(document => !document.IsDeleted);
        query = owner.Kind == DocumentOwnerKind.LeaveRequest
            ? query.Where(document => document.LeaveRequestId == owner.Id)
            : query.Where(document => document.LeaveAdjustmentId == owner.Id);
        return await query
            .OrderBy(document => document.UploadedDate)
            .ThenBy(document => document.Id)
            .ToListAsync(cancellationToken);
    }

    public Task<LeaveDocument?> GetAsync(int id, CancellationToken cancellationToken) =>
        dbContext.Set<LeaveDocument>().AsNoTracking().FirstOrDefaultAsync(document => document.Id == id, cancellationToken);

    public async Task InsertAsync(LeaveDocument document, CancellationToken cancellationToken)
    {
        dbContext.Set<LeaveDocument>().Add(document);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> MarkDeletedAsync(int id, int userId, DateTime now, CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveDocument>()
            .Where(document => document.Id == id && !document.IsDeleted)
            .ExecuteUpdateAsync(set => set
                .SetProperty(document => document.IsDeleted, true)
                .SetProperty(document => document.DeletedBy, userId)
                .SetProperty(document => document.DeletedDate, now),
                cancellationToken) == 1;

    public async Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);
        if (dbContext.Database.CurrentTransaction is not null)
        {
            return await work();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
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

    /// <summary>
    /// UPDLOCK keeps the parent row and its pending approval run locked until the transaction ends: an approval (which
    /// updates them) waits for the document change to commit, and a document change that starts after an approval sees it.
    /// </summary>
    public async Task<DocumentOwnerState?> LockOwnerStateAsync(DocumentOwnerRef owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var query = owner.Kind == DocumentOwnerKind.LeaveRequest
            ? dbContext.Database.SqlQuery<OwnerStateRow>($"""
                SELECT r.Status,
                       CAST(CASE WHEN r.UploadBatchId IS NOT NULL OR EXISTS (SELECT 1 FROM dbo.Leave_ApprovalInstance i WITH (UPDLOCK, ROWLOCK)
                                              JOIN dbo.Leave_ApprovalStep s ON s.InstanceId = i.Id AND s.Status = 4
                                              WHERE i.LeaveRequestId = r.Id AND i.Status = 1) THEN 1 ELSE 0 END AS bit) AS HasHumanApproval
                FROM dbo.Leave_Request r WITH (UPDLOCK, ROWLOCK) WHERE r.Id = {owner.Id}
                """)
            : dbContext.Database.SqlQuery<OwnerStateRow>($"""
                SELECT a.Status,
                       CAST(CASE WHEN a.UploadBatchId IS NOT NULL OR EXISTS (SELECT 1 FROM dbo.Leave_ApprovalInstance i WITH (UPDLOCK, ROWLOCK)
                                              JOIN dbo.Leave_ApprovalStep s ON s.InstanceId = i.Id AND s.Status = 4
                                              WHERE i.LeaveAdjustmentId = a.Id AND i.Status = 1) THEN 1 ELSE 0 END AS bit) AS HasHumanApproval
                FROM dbo.Leave_Adjustment a WITH (UPDLOCK, ROWLOCK) WHERE a.Id = {owner.Id}
                """);
        var rows = await query.ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : new DocumentOwnerState((LeaveRequestStatus)rows[0].Status, rows[0].HasHumanApproval);
    }

    private sealed class OwnerStateRow
    {
        public byte Status { get; set; }

        public bool HasHumanApproval { get; set; }
    }
}

/// <summary>
/// Where document files are kept. <see cref="RootPath"/> overrides the EMS document share (AAAA_ConfigSettings
/// DocRootFolderPath), e.g. a local folder in development or a mount point on Linux; a relative path is resolved
/// against the application's working directory.
/// </summary>
public sealed class DocumentStorageOptions
{
    public const string SectionName = "DocumentStorage";

    public string? RootPath { get; set; }
}

/// <summary>
/// Stores documents on the EMS document share, like EMS does (DocRootFolderPath). Files get generated names, so user
/// file names never reach the file system; keys use '/' and are relative to the root.
/// </summary>
internal sealed class FileShareDocumentStorage(IOptions<DocumentStorageOptions> options, PlatinumLeaveDbContext dbContext) : IDocumentStorage
{
    public const string RootSettingKey = "DocRootFolderPath";

    public async Task<StoredFile> SaveAsync(string folder, string extension, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var key = $"{folder.Trim('/')}/{Guid.NewGuid():N}{extension}";
        var path = Resolve(await RootAsync(cancellationToken), key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        var buffer = new byte[81920];
        await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true))
        {
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                size += read;
            }
        }

        return new StoredFile(DocumentStorageProvider.FileShare, key, size, Convert.ToHexString(hash.GetHashAndReset()));
    }

    public async Task<Stream?> OpenReadAsync(StoredFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Provider != DocumentStorageProvider.FileShare)
        {
            throw new NotSupportedException($"Documents stored in {file.Provider} cannot be read yet.");
        }

        var path = Resolve(await RootAsync(cancellationToken), file.Key);
        return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true) : null;
    }

    public async Task DeleteOrphanAsync(StoredFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        var path = Resolve(await RootAsync(cancellationToken), file.Key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private async Task<string> RootAsync(CancellationToken cancellationToken)
    {
        var configured = options.Value.RootPath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        var shared = await dbContext.Set<ConfigSettingRow>()
            .AsNoTracking()
            .Where(row => row.KeyName == RootSettingKey)
            .Select(row => row.KeyValue)
            .FirstOrDefaultAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(shared)
            ? throw new InvalidOperationException($"No document store is configured: set {DocumentStorageOptions.SectionName}:RootPath or AAAA_ConfigSettings '{RootSettingKey}'.")
            : shared.Trim();
    }

    /// <summary>The full path of a key; refuses keys that would leave the root.</summary>
    private static string Resolve(string root, string key)
    {
        if (key.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            throw new ArgumentException("Invalid document key.", nameof(key));
        }

        var fullRoot = Path.GetFullPath(root);
        var path = Path.GetFullPath(Path.Combine(fullRoot, key.Replace('/', Path.DirectorySeparatorChar)));
        return path.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new ArgumentException("Invalid document key.", nameof(key));
    }
}
