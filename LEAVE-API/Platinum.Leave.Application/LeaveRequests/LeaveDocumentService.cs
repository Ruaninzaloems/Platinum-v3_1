using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.LeaveRequests;

/// <summary>Keeps document files. The file share now; SharePoint later behind the same contract.</summary>
public interface IDocumentStorage
{
    /// <summary>Stores the content under <paramref name="folder"/> with a generated name ending in <paramref name="extension"/>.</summary>
    Task<StoredFile> SaveAsync(string folder, string extension, Stream content, CancellationToken cancellationToken);

    /// <summary>The file's content, or null when the file is missing.</summary>
    Task<Stream?> OpenReadAsync(StoredFile file, CancellationToken cancellationToken);

    /// <summary>Removes a file that was stored but whose database record could not be saved.</summary>
    Task DeleteOrphanAsync(StoredFile file, CancellationToken cancellationToken);
}

public interface ILeaveDocumentRepository
{
    /// <summary>The request's or adjustment's documents that are not deleted, oldest first.</summary>
    Task<IReadOnlyList<LeaveDocument>> GetForOwnerAsync(DocumentOwnerRef owner, CancellationToken cancellationToken);

    Task<LeaveDocument?> GetAsync(int id, CancellationToken cancellationToken);

    Task InsertAsync(LeaveDocument document, CancellationToken cancellationToken);

    /// <summary>Flags the document as deleted; false when it was already deleted.</summary>
    Task<bool> MarkDeletedAsync(int id, int userId, DateTime now, CancellationToken cancellationToken);

    Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    /// <summary>
    /// The request's or adjustment's current status, and whether a person has approved a level of its pending approval
    /// run, read with update locks (the transaction row and its pending run) held until the surrounding transaction
    /// ends, so it cannot be approved (or otherwise changed) while a document change is saved; null when it does not
    /// exist. Call inside <see cref="ExecuteInTransactionAsync{T}"/>.
    /// </summary>
    Task<DocumentOwnerState?> LockOwnerStateAsync(DocumentOwnerRef owner, CancellationToken cancellationToken);
}

/// <param name="HasHumanApproval">A level of the pending approval run was approved by a person.</param>
public sealed record DocumentOwnerState(LeaveRequestStatus Status, bool HasHumanApproval);

/// <summary>Upload limits. Extensions are compared without case and include the dot.</summary>
public sealed class LeaveDocumentOptions
{
    public const string SectionName = "LeaveDocuments";

    public long MaxFileBytes { get; set; } = 10 * 1024 * 1024;

    public IReadOnlyList<string> AllowedExtensions { get; set; } =
        [".pdf", ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".doc", ".docx", ".xls", ".xlsx"];
}

/// <summary>An upload as received: the stream is read once.</summary>
public sealed record DocumentUpload(string? FileName, string? ContentType, long Length, Stream Content, string? Description, int? ReplacesDocumentId);

public sealed record DocumentContent(LeaveDocument Document, Stream Content);

/// <summary>
/// Supporting documents of leave requests and leave adjustments (V3: multiple uploads with a description; delete or
/// replace before approval; late upload after submission). Documents can be added, replaced or deleted while the request
/// or adjustment is editable: a draft, or awaiting approval before any level was approved by a person. After that, and
/// once it is approved, declined or cancelled, they are read-only. Every change re-checks this under locks inside its
/// transaction, so it cannot slip past a concurrent approval. The file is stored first; if its record cannot be saved the
/// file is removed again.
/// </summary>
public sealed class LeaveDocumentService(
    ILeaveRequestRepository requests,
    ILeaveAdjustmentRepository adjustments,
    ILeaveDocumentRepository documents,
    IDocumentStorage storage,
    LeaveDocumentOptions options,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public async Task<OperationResult<IReadOnlyList<LeaveDocument>>> ListAsync(DocumentOwnerRef owner, int? restrictToEmployeeId, CancellationToken cancellationToken)
    {
        if (await OwnerAsync(owner, restrictToEmployeeId, cancellationToken) is null)
        {
            return OperationResult.NotFound<IReadOnlyList<LeaveDocument>>($"The {Noun(owner)} does not exist.");
        }

        return OperationResult.Succeeded(await documents.GetForOwnerAsync(owner, cancellationToken));
    }

    public async Task<OperationResult<LeaveDocument>> UploadAsync(DocumentOwnerRef owner, int? restrictToEmployeeId, DocumentUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var found = await OwnerAsync(owner, restrictToEmployeeId, cancellationToken);
        if (found is null)
        {
            return OperationResult.NotFound<LeaveDocument>($"The {Noun(owner)} does not exist.");
        }

        if (!found.CanChange)
        {
            return OperationResult.Conflict<LeaveDocument>($"Documents can only be added while the {Noun(owner)} is a draft or awaiting approval.");
        }

        var fileName = LeaveDocument.CleanFileName(upload.FileName);
        var extension = fileName is null ? string.Empty : Path.GetExtension(fileName).ToLowerInvariant();
        var errors = new List<Domain.Configuration.FieldError>();
        if (fileName is null || upload.Length <= 0)
        {
            errors.Add(new("File", "Choose a file to upload."));
        }
        else if (!options.AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add(new("File", $"Only these file types can be uploaded: {string.Join(", ", options.AllowedExtensions)}."));
        }
        else if (upload.Length > options.MaxFileBytes)
        {
            errors.Add(new("File", $"The file cannot be larger than {(options.MaxFileBytes / (1024m * 1024m)).ToString("0.#", CultureInfo.InvariantCulture)} MB."));
        }

        if (upload.Description?.Trim() is { Length: > LeaveDocument.DescriptionMaxLength })
        {
            errors.Add(new("Description", $"The description cannot be longer than {LeaveDocument.DescriptionMaxLength} characters."));
        }

        if (upload.ReplacesDocumentId is int replacedId)
        {
            var replaced = await documents.GetAsync(replacedId, cancellationToken);
            if (replaced is null || replaced.IsDeleted || !replaced.BelongsTo(owner))
            {
                errors.Add(new("ReplacesDocumentId", $"The document to replace is not a current document of this {Noun(owner)}."));
            }
        }

        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveDocument>(errors);
        }

        var contentType = string.IsNullOrWhiteSpace(upload.ContentType) || upload.ContentType.Length > LeaveDocument.ContentTypeMaxLength
            ? "application/octet-stream"
            : upload.ContentType.Trim();
        var stored = await storage.SaveAsync(found.Folder, extension, upload.Content, cancellationToken);
        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        try
        {
            var result = await documents.ExecuteInTransactionAsync(async () =>
            {
                if (await LockedConflictAsync(owner, "added", cancellationToken) is { } locked)
                {
                    return locked;
                }

                if (upload.ReplacesDocumentId is int replaces && !await documents.MarkDeletedAsync(replaces, userId, now, cancellationToken))
                {
                    return OperationResult.Conflict<LeaveDocument>("The document to replace was deleted meanwhile.");
                }

                var document = LeaveDocument.ForOwner(owner, found.EmployeeId, fileName!, contentType, upload.Description, stored, upload.ReplacesDocumentId, userId, now);
                await documents.InsertAsync(document, cancellationToken);
                return OperationResult.Succeeded(document);
            }, cancellationToken);
            if (result.Status != OperationStatus.Succeeded)
            {
                await storage.DeleteOrphanAsync(stored, CancellationToken.None);
            }

            return result;
        }
        catch
        {
            await storage.DeleteOrphanAsync(stored, CancellationToken.None);
            throw;
        }
    }

    public async Task<OperationResult<DocumentContent>> OpenAsync(DocumentOwnerRef owner, int documentId, int? restrictToEmployeeId, CancellationToken cancellationToken)
    {
        if (await OwnerAsync(owner, restrictToEmployeeId, cancellationToken) is null
            || await documents.GetAsync(documentId, cancellationToken) is not { } document
            || !document.BelongsTo(owner))
        {
            return OperationResult.NotFound<DocumentContent>("The document does not exist.");
        }

        var file = new StoredFile(document.StorageProvider, document.StorageKey, document.SizeBytes, document.Sha256);
        return await storage.OpenReadAsync(file, cancellationToken) is { } content
            ? OperationResult.Succeeded(new DocumentContent(document, content))
            : OperationResult.NotFound<DocumentContent>("The document's file is missing from the document store. Contact the system administrator.");
    }

    /// <summary>Deletes a document (flags it; the file is kept for the audit trail).</summary>
    public async Task<OperationResult<LeaveDocument>> DeleteAsync(DocumentOwnerRef owner, int documentId, int? restrictToEmployeeId, CancellationToken cancellationToken)
    {
        var found = await OwnerAsync(owner, restrictToEmployeeId, cancellationToken);
        if (found is null || await documents.GetAsync(documentId, cancellationToken) is not { } document || !document.BelongsTo(owner))
        {
            return OperationResult.NotFound<LeaveDocument>("The document does not exist.");
        }

        if (!found.CanChange)
        {
            return OperationResult.Conflict<LeaveDocument>($"Documents can only be deleted while the {Noun(owner)} is a draft or awaiting approval.");
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        return await documents.ExecuteInTransactionAsync(async () =>
        {
            if (await LockedConflictAsync(owner, "deleted", cancellationToken) is { } locked)
            {
                return locked;
            }

            return await documents.MarkDeletedAsync(documentId, userId, now, cancellationToken)
                ? OperationResult.Succeeded(document)
                : OperationResult.NotFound<LeaveDocument>("The document was already deleted.");
        }, cancellationToken);
    }

    /// <summary>Draft or awaiting approval: approved, declined and cancelled transactions keep their documents as they are.</summary>
    private static bool CanChange(LeaveRequestStatus status) => status is LeaveRequestStatus.Draft or LeaveRequestStatus.Submitted;

    /// <summary>
    /// Re-reads the owner's state under update locks (held until the transaction ends): a refusal when it was approved
    /// at a level, approved, declined or cancelled, otherwise null.
    /// </summary>
    private async Task<OperationResult<LeaveDocument>?> LockedConflictAsync(DocumentOwnerRef owner, string action, CancellationToken cancellationToken) =>
        await documents.LockOwnerStateAsync(owner, cancellationToken) is { } state && CanChange(state.Status) && !state.HasHumanApproval
            ? null
            : OperationResult.Conflict<LeaveDocument>(
                $"Documents can no longer be {action}: the {Noun(owner)} was approved at a level, approved, declined or cancelled meanwhile. Reload it to see its current status.");

    private sealed record Owner(int EmployeeId, bool CanChange, string Folder);

    /// <summary>The request or adjustment; null when it does not exist or belongs to another employee than <paramref name="restrictToEmployeeId"/>.</summary>
    private async Task<Owner?> OwnerAsync(DocumentOwnerRef owner, int? restrictToEmployeeId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        Owner? found = null;
        if (owner.Kind == DocumentOwnerKind.LeaveRequest)
        {
            if (await requests.GetAsync(owner.Id, cancellationToken) is { } request)
            {
                // Leave/Requests/{yyyy}/{id}: the request's year keeps folders small.
                found = new Owner(
                    request.EmployeeId,
                    CanChange(request.Status) && request.UploadBatchId is null,
                    $"Leave/Requests/{Number(request.StartDate.Year)}/{Number(request.Id)}");
            }
        }
        else if (await adjustments.GetAsync(owner.Id, cancellationToken) is { } adjustment)
        {
            found = new Owner(
                adjustment.EmployeeId,
                CanChange(adjustment.Status) && adjustment.UploadBatchId is null,
                $"Leave/Adjustments/{Number(adjustment.EffectiveDate.Year)}/{Number(adjustment.Id)}");
        }

        return found is not null && (restrictToEmployeeId is null || found.EmployeeId == restrictToEmployeeId) ? found : null;
    }

    private static string Noun(DocumentOwnerRef owner) =>
        owner.Kind == DocumentOwnerKind.LeaveRequest ? "leave request" : "adjustment";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
