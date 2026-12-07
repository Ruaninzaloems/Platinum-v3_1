using System.Globalization;
using Platinum.Leave.Application.BulkUploads;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;

namespace Platinum.Leave.Application.ApprovalRouting;

/// <summary>
/// The ledger posting of all five transaction types on final approval (docs/leave-transaction-integration-design.md
/// C1), in the approval's database transaction:
/// <list type="bullet">
/// <item>Leave request: one Taken entry per date and deduction priority rule, from the allocation reserved at
/// submission (units taken below zero on the same rule are added into that rule's entry), dated on the leave date.</item>
/// <item>Adjustment: one Adjustment entry (+/-); encashment: one Encashed entry (-); opening balance: one Opening entry
/// (+), each on its own rule and effective date.</item>
/// </list>
/// A transaction dated in a financial year that is closed for leave processing (Leave Setup "Allow Prior Financial Year
/// Processing") is not posted: the approval is refused and the approver declines it instead. Opening balances are exempt
/// (they are dated at the leave start date).
/// </summary>
public sealed class LeavePostingHandler(
    ILeaveRequestRepository requests,
    ILeaveAdjustmentRepository adjustments,
    IUploadBatchRepository batches,
    ILeaveLedgerWriter ledger,
    FinancialYearGuard financialYear,
    Abstractions.IOperationProgress? operationProgress = null) : IApprovalPostingHandler
{
    private readonly Abstractions.IOperationProgress progress = operationProgress ?? Abstractions.NoOperationProgress.Instance;

    /// <summary>How many failing rows of a batch the refusal lists.</summary>
    public const int MaxListedBatchRefusals = 20;

    public bool PostsFor(ApprovalTransactionType type) => Enum.IsDefined(type) && type != ApprovalTransactionType.SchemeChange;

    /// <summary>
    /// A bulk upload batch is checked row by row first, and posts only when every row can be posted: otherwise the
    /// approval is refused with the failing rows listed, and nothing is written.
    /// </summary>
    public async Task<string?> PostAsync(ApprovalSubjectRef subject, int userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var open = await financialYear.EarliestOpenDateAsync(cancellationToken);
        if (!subject.IsBatch)
        {
            return await PostOneAsync(subject, open, userId, post: true, cancellationToken);
        }

        var members = await batches.GetMembersAsync(subject.Id, cancellationToken);
        var refusals = new List<string>();
        var batchNumber = $"BU-{subject.Id.ToString(CultureInfo.InvariantCulture)}";
        var index = 0;
        foreach (var member in members)
        {
            progress.Report($"Checking that every transaction of {batchNumber} can be posted", index++, members.Count);
            if (await PostOneAsync(member.Subject, open, userId, post: false, cancellationToken) is { } refusal)
            {
                refusals.Add($"{member.Subject.DocumentNumber} (employee {member.EmployeeId.ToString(CultureInfo.InvariantCulture)}): {refusal}");
            }
        }

        if (refusals.Count > 0)
        {
            var listed = string.Join(" ", refusals.Take(MaxListedBatchRefusals));
            var more = refusals.Count > MaxListedBatchRefusals ? $" And {(refusals.Count - MaxListedBatchRefusals).ToString(CultureInfo.InvariantCulture)} more." : string.Empty;
            return $"{refusals.Count.ToString(CultureInfo.InvariantCulture)} row(s) of this batch cannot be posted, so the batch cannot be approved. Decline it, correct the file and upload it again. {listed}{more}";
        }

        index = 0;
        foreach (var member in members)
        {
            progress.Report($"Posting {batchNumber} to the leave ledger", index++, members.Count);
            await PostOneAsync(member.Subject, open, userId, post: true, cancellationToken);
        }

        return null;
    }

    /// <summary>Why the transaction cannot be posted, or null; with <paramref name="post"/> it also writes its entries.</summary>
    private async Task<string?> PostOneAsync(ApprovalSubjectRef subject, DateOnly? open, int userId, bool post, CancellationToken cancellationToken)
    {
        if (subject.IsRequest)
        {
            var request = await requests.GetAsync(subject.Id, cancellationToken)
                ?? throw new InvalidOperationException($"Leave request {subject.Id} does not exist.");
            if (open is DateOnly earliest && request.StartDate < earliest)
            {
                return ClosedYear(request.StartDate, earliest);
            }

            var allocations = await requests.GetAllocationsAsync(request.Id, cancellationToken);
            if (allocations.Count == 0)
            {
                return "This leave request has no reserved balance to post (it was submitted before reservations existed). Decline it and capture it again.";
            }

            if (post)
            {
                await ledger.PostAsync(RequestPostings(request, allocations), userId, cancellationToken);
            }

            return null;
        }

        var adjustment = await adjustments.GetAsync(subject.Id, cancellationToken)
            ?? throw new InvalidOperationException($"Leave adjustment {subject.Id} does not exist.");
        if (adjustment.AdjustmentType != LeaveAdjustmentType.OpeningBalance && open is DateOnly first && adjustment.EffectiveDate < first)
        {
            return ClosedYear(adjustment.EffectiveDate, first);
        }

        if (post)
        {
            await ledger.PostAsync([AdjustmentPosting(adjustment)], userId, cancellationToken);
        }

        return null;
    }

    public async Task ReverseAsync(ApprovalSubjectRef subject, int userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (subject.IsBatch)
        {
            throw new InvalidOperationException("An approved batch is never reversed as a whole; approved leave of a batch is cancelled one request at a time.");
        }

        await ledger.ReverseSourceAsync(subject.IsRequest ? LedgerSourceKind.LeaveRequest : LedgerSourceKind.LeaveAdjustment, subject.Id, userId, cancellationToken);
    }

    /// <summary>One Taken entry per date and rule (positive and below-zero units of a rule on one date are combined).</summary>
    public static IReadOnlyList<LedgerPosting> RequestPostings(LeaveRequest request, IReadOnlyList<Domain.LeaveDays.DayAllocation> allocations)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(allocations);
        return [.. allocations
            .GroupBy(a => (a.Date, a.LeaveTypeRuleId))
            .OrderBy(g => g.Key.Date)
            .ThenBy(g => g.Key.LeaveTypeRuleId)
            .Select(g => new LedgerPosting(request.EmployeeId, request.LeaveTypeId, g.Key.LeaveTypeRuleId, LedgerEntryType.Taken, g.Key.Date,
                -g.Sum(a => a.Units), LedgerSourceKind.LeaveRequest, request.Id, g.Key.Date))
            .Where(p => p.Units != 0m)];
    }

    public static LedgerPosting AdjustmentPosting(LeaveAdjustment adjustment)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        return new LedgerPosting(
            adjustment.EmployeeId,
            adjustment.LeaveTypeId,
            adjustment.LeaveTypeRuleId,
            adjustment.AdjustmentType switch
            {
                LeaveAdjustmentType.OpeningBalance => LedgerEntryType.Opening,
                LeaveAdjustmentType.Encashment => LedgerEntryType.Encashed,
                _ => LedgerEntryType.Adjustment,
            },
            adjustment.EffectiveDate,
            adjustment.Units,
            LedgerSourceKind.LeaveAdjustment,
            adjustment.Id);
    }

    private static string ClosedYear(DateOnly dated, DateOnly earliest) =>
        $"{FinancialYearLock.Message} This transaction is dated {Date(dated)}, before {Date(earliest)}, so it cannot be approved. Decline it instead.";

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
