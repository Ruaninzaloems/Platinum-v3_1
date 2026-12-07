namespace Platinum.Leave.Domain.LeaveRequests;

/// <summary>Where a document's file is kept. Codes match dbo.Leave_Document.StorageProvider.</summary>
public enum DocumentStorageProvider : byte
{
    /// <summary>The EMS document share (AAAA_ConfigSettings DocRootFolderPath).</summary>
    FileShare = 1,

    /// <summary>Reserved for the planned move to SharePoint.</summary>
    SharePoint = 2,
}

/// <summary>The transaction a document belongs to.</summary>
public enum DocumentOwnerKind : byte
{
    LeaveRequest = 1,
    LeaveAdjustment = 2,
}

/// <summary>A leave request (LR-{Id}) or a leave adjustment (LA-{Id}).</summary>
public sealed record DocumentOwnerRef(DocumentOwnerKind Kind, int Id)
{
    public static DocumentOwnerRef Request(int id) => new(DocumentOwnerKind.LeaveRequest, id);

    public static DocumentOwnerRef Adjustment(int id) => new(DocumentOwnerKind.LeaveAdjustment, id);
}

/// <summary>A file kept by a storage provider: where it is, its size and its SHA-256 (hex).</summary>
public sealed record StoredFile(DocumentStorageProvider Provider, string Key, long SizeBytes, string Sha256);

/// <summary>
/// A supporting document of a leave transaction (dbo.Leave_Document). Only metadata lives in the database. Documents are
/// never removed from the table: deleting one flags it, and a replacement points to the document it replaced.
/// </summary>
public sealed class LeaveDocument
{
    public const int DescriptionMaxLength = 500;
    public const int FileNameMaxLength = 255;
    public const int ContentTypeMaxLength = 100;

    private LeaveDocument()
    {
    }

    public int Id { get; private set; }

    public int? LeaveRequestId { get; private set; }

    public int? LeaveAdjustmentId { get; private set; }

    public int EmployeeId { get; private set; }

    public string? Description { get; private set; }

    public string OriginalFileName { get; private set; } = string.Empty;

    public string ContentType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    public string Sha256 { get; private set; } = string.Empty;

    public DocumentStorageProvider StorageProvider { get; private set; }

    public string StorageKey { get; private set; } = string.Empty;

    public int? ReplacesDocumentId { get; private set; }

    public bool IsDeleted { get; private set; }

    public int? DeletedBy { get; private set; }

    public DateTime? DeletedDate { get; private set; }

    public int UploadedBy { get; private set; }

    public DateTime UploadedDate { get; private set; }

    public bool BelongsTo(DocumentOwnerRef owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.Kind == DocumentOwnerKind.LeaveRequest ? LeaveRequestId == owner.Id : LeaveAdjustmentId == owner.Id;
    }

    /// <summary>A new document of the request or adjustment; <paramref name="employeeId"/> is the owner's employee.</summary>
    public static LeaveDocument ForOwner(
        DocumentOwnerRef owner,
        int employeeId,
        string originalFileName,
        string contentType,
        string? description,
        StoredFile file,
        int? replacesDocumentId,
        int userId,
        DateTime now)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(file);
        return new LeaveDocument
        {
            LeaveRequestId = owner.Kind == DocumentOwnerKind.LeaveRequest ? owner.Id : null,
            LeaveAdjustmentId = owner.Kind == DocumentOwnerKind.LeaveAdjustment ? owner.Id : null,
            EmployeeId = employeeId,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            OriginalFileName = originalFileName,
            ContentType = contentType,
            SizeBytes = file.SizeBytes,
            Sha256 = file.Sha256,
            StorageProvider = file.Provider,
            StorageKey = file.Key,
            ReplacesDocumentId = replacesDocumentId,
            UploadedBy = userId,
            UploadedDate = now,
        };
    }

    /// <summary>
    /// The file name as shown and offered for download: the last path segment, without characters that are invalid in
    /// file names, at most <see cref="FileNameMaxLength"/> characters; null when nothing usable remains.
    /// </summary>
    public static string? CleanFileName(string? fileName)
    {
        var name = fileName?.Replace('\\', '/').Split('/')[^1].Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '|', '?', '*']).ToHashSet();
        var cleaned = new string([.. name.Where(c => !invalid.Contains(c) && !char.IsControl(c))]).Trim();
        if (cleaned.Length == 0 || cleaned.Trim('.').Length == 0)
        {
            return null;
        }

        if (cleaned.Length <= FileNameMaxLength)
        {
            return cleaned;
        }

        var extension = Path.GetExtension(cleaned);
        return extension.Length >= FileNameMaxLength ? cleaned[..FileNameMaxLength] : cleaned[..(FileNameMaxLength - extension.Length)] + extension;
    }
}
