using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.BulkUploads;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.Workspace;

/// <summary>
/// The Leave workspace (approval workflow phase 4, docs/leave-dashboard-design.md): dashboard, approvals inbox, team
/// view, the user's own transactions and the read-only transaction detail with its workflow history. Read only: it
/// never changes a transaction or an approval; actions go through <see cref="ApprovalEngine"/>.
/// <para>
/// Access is decided here for every transaction (own, approver, HR, Master Approver, manager, Leave Setup; see
/// <see cref="Viewer.AccessTo"/>). Manager visibility follows today's position holders and the shared reporting lines
/// in force today, and never grants approval authority. Balances come from the existing balance reader.
/// </para>
/// </summary>
public sealed class WorkspaceService(
    IApprovalRepository approvals,
    ApprovalRoutingDataLoader loader,
    ApprovalEngine engine,
    IEmployeePositionDirectory employeePositions,
    IPositionApprovalRepository organisation,
    ILeaveRequestRepository requests,
    ILeaveAdjustmentRepository adjustments,
    LeaveCaptureService capture,
    LeaveDocumentService documents,
    IUserEmployeeLink userEmployees,
    IUserDirectory users,
    ICurrentUser currentUser,
    IUploadBatchRepository batches,
    SchemeChanges.ISchemeChangeRepository? schemeChanges = null,
    SchemeChanges.SchemeChangeService? schemeChangeService = null)
{
    private static readonly LeaveRequestStatus[] OpenStatuses = [LeaveRequestStatus.Draft, LeaveRequestStatus.Submitted, LeaveRequestStatus.CancellationRequested];

    /// <summary>The signed-in user's relationships, resolved from today's holders and reporting lines.</summary>
    public async Task<(Viewer Viewer, ApprovalRoutingData Data)> ViewerAsync(IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var employeeId = await userEmployees.GetEmployeeIdAsync(currentUser.UserId, cancellationToken);
        var data = await loader.LoadAsync(employeeId is int id ? [id] : [], cancellationToken);
        if (employeeId is not int me || !data.IsEmployed(me, data.Today))
        {
            return (new Viewer(currentUser.UserId, employeeId, permissions, [], false, new HashSet<int>()), data);
        }

        var held = data.PositionsHeldBy(me, data.Today);
        var below = data.PositionsBelow(held, data.Today);
        var team = below.Count == 0
            ? new HashSet<int>()
            : (await employeePositions.GetEmployeesInPositionsAsync(below, cancellationToken))
                .Select(e => e.EmployeeId)
                .Where(e => e != me && data.IsEmployed(e, data.Today))
                .ToHashSet();
        var master = data.MasterApproverPositionId is int masterPosition && held.Contains(masterPosition);
        return (new Viewer(currentUser.UserId, me, permissions, held, master, team), data);
    }

    // ---- dashboard --------------------------------------------------------------------------------------------------

    public async Task<DashboardView> GetDashboardAsync(IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        var (viewer, data) = await ViewerAsync(permissions, cancellationToken);
        var context = await ContextAsync(data, cancellationToken);
        PersonRef? me = null;
        string? myPosition = null;
        var balances = new List<BalanceView>();
        var mine = new List<TransactionListItem>();
        if (viewer.EmployeeId is int employeeId && data.EmployeeOf(employeeId) is { } employee)
        {
            me = new PersonRef(employeeId, employee.EmpCode, employee.FullName);
            myPosition = (await employeePositions.GetPositionsOfAsync([employeeId], cancellationToken)).TryGetValue(employeeId, out var positionId)
                ? PositionLabel(data.DescriptionOf(positionId), positionId) : null;
            balances.AddRange(await BalancesAsync(employeeId, null, cancellationToken));
            mine.AddRange(await TransactionsOfAsync([employeeId], null, data, context, cancellationToken));
        }

        var inbox = await InboxItemsAsync(viewer, data, context, cancellationToken);
        var awaiting = inbox.Where(i => i.Relation == InboxRelation.Action).ToList();
        var today = data.Today;
        var team = viewer.TeamEmployeeIds.Count == 0
            ? []
            : await RequestItemsAsync(new LeaveRequestSearch(null, [LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved], today, today.AddDays(30), viewer.TeamEmployeeIds),
                data, context, cancellationToken);
        int? exceptions = viewer.IsLeaveSetup || viewer.IsMasterApprover ? (await engine.GetExceptionsAsync(cancellationToken)).Count : null;

        return new DashboardView(
            me,
            myPosition,
            engine.ProcessingEnabled,
            Capabilities(viewer, data),
            balances,
            [.. mine.Where(t => OpenStatuses.Contains(t.Status)).OrderByDescending(t => t.CreatedDate).Take(8)],
            [.. mine.Where(t => !OpenStatuses.Contains(t.Status)).OrderByDescending(t => t.SubmittedDate ?? t.CreatedDate).Take(6)],
            awaiting.Count,
            [.. awaiting.Take(5)],
            viewer.TeamEmployeeIds.Count,
            // Every team leave request awaiting approval, whatever its dates (the upcoming list covers the next 30 days only).
            inbox.Count(i => i.TransactionType is ApprovalTransactionType.CaptureLeave or ApprovalTransactionType.SelfService
                && viewer.TeamEmployeeIds.Contains(i.Employee.EmployeeId)),
            [.. team.Where(t => t.Status == LeaveRequestStatus.Approved || t.Status == LeaveRequestStatus.Submitted).OrderBy(t => t.StartDate).Take(8)],
            exceptions);
    }

    // ---- inbox, team, own -------------------------------------------------------------------------------------------

    public async Task<InboxView> GetInboxAsync(IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        var (viewer, data) = await ViewerAsync(permissions, cancellationToken);
        var context = await ContextAsync(data, cancellationToken);
        var items = await InboxItemsAsync(viewer, data, context, cancellationToken);

        List<InboxExceptionItem>? exceptions = null;
        if (viewer.IsLeaveSetup || viewer.IsMasterApprover)
        {
            var found = await engine.GetExceptionsAsync(cancellationToken);
            var pending = (await approvals.GetPendingAsync(cancellationToken)).ToDictionary(i => i.Id);
            var listed = await ListItemsAsync([.. found.Select(e => pending[e.InstanceId])], data, context, cancellationToken);
            exceptions = [.. found.Select(e => new InboxExceptionItem(
                listed[e.InstanceId] with { Relation = viewer.IsMasterApprover && pending[e.InstanceId].RequesterEmployeeId != viewer.EmployeeId ? InboxRelation.Override : InboxRelation.ViewOnly },
                e.Kind.ToString(), e.Message, e.PositionIds))];
        }

        return new InboxView(engine.ProcessingEnabled, Capabilities(viewer, data), items, exceptions);
    }

    public async Task<IReadOnlyList<TransactionListItem>> GetMyTransactionsAsync(IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        var (viewer, data) = await ViewerAsync(permissions, cancellationToken);
        if (viewer.EmployeeId is not int me)
        {
            return [];
        }

        var context = await ContextAsync(data, cancellationToken);
        return [.. (await TransactionsOfAsync([me], null, data, context, cancellationToken)).OrderByDescending(t => t.CreatedDate)];
    }

    /// <summary>The user's direct and indirect reports and their leave requests (viewing only).</summary>
    public async Task<TeamView> GetTeamAsync(IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        var (viewer, data) = await ViewerAsync(permissions, cancellationToken);
        if (viewer.TeamEmployeeIds.Count == 0)
        {
            return new TeamView([], []);
        }

        var context = await ContextAsync(data, cancellationToken);
        var today = data.Today;
        var list = await RequestItemsAsync(
            new LeaveRequestSearch(null, [LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved, LeaveRequestStatus.Declined, LeaveRequestStatus.Cancelled, LeaveRequestStatus.CancellationRequested],
                today.AddDays(-90), null, viewer.TeamEmployeeIds),
            data, context, cancellationToken);
        var positionsOf = await employeePositions.GetPositionsOfAsync(viewer.TeamEmployeeIds, cancellationToken);
        var members = viewer.TeamEmployeeIds
            .Select(id => (Id: id, Employee: data.EmployeeOf(id)))
            .Where(e => e.Employee is not null)
            .Select(e =>
            {
                var position = positionsOf.TryGetValue(e.Id, out var p) ? data.PositionOf(p) : null;
                return new TeamMember(
                    new PersonRef(e.Id, e.Employee!.EmpCode, e.Employee.FullName),
                    position is null ? null : PositionLabel(position.Description, position.Id),
                    position is null ? null : context.Department(position.DepartmentId),
                    position?.DivisionId is int division ? context.Division(division) : null,
                    list.Any(r => r.Employee.EmployeeId == e.Id && r.Status == LeaveRequestStatus.Approved && r.StartDate <= today && r.EndDate >= today));
            })
            .OrderBy(m => m.Employee.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new TeamView(members, [.. list.OrderByDescending(r => r.StartDate)]);
    }

    // ---- bulk upload batches ----------------------------------------------------------------------------------------

    /// <summary>
    /// The bulk upload batches the user may see, newest first: those they uploaded, and every batch of a type they may
    /// upload (3305 leave requests, 3310 opening balances, 3309 adjustments and encashments).
    /// </summary>
    public async Task<IReadOnlyList<BatchListItem>> GetBatchesAsync(IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        var (viewer, data) = await ViewerAsync(permissions, cancellationToken);
        var visible = (await batches.SearchAsync(null, cancellationToken))
            .Where(b => b.SubmittedBy == viewer.UserId || viewer.Has(ApprovalSubjects.UploadPermissionOf(b.UploadType)))
            .ToList();
        if (visible.Count == 0)
        {
            return [];
        }

        var runs = (await approvals.GetCurrentBatchRunsAsync([.. visible.Select(b => b.Id)], cancellationToken)).ToDictionary(r => r.UploadBatchId!.Value);
        var names = await users.GetDisplayNamesAsync(visible.Select(b => b.SubmittedBy).Distinct(), cancellationToken);
        return [.. visible.Select(b =>
        {
            var mine = b.SubmittedBy == viewer.UserId;
            var run = runs.GetValueOrDefault(b.Id);
            return new BatchListItem(
                FromBatch(b, run, data),
                b.UploadType,
                names.GetValueOrDefault(b.SubmittedBy),
                mine,
                engine.ProcessingEnabled && ApprovalEngine.MayCancelPending(run, b.SubmittedBy, viewer.UserId));
        })];
    }

    // ---- transaction detail -----------------------------------------------------------------------------------------

    /// <summary>Null when the transaction does not exist or the user may not see it (both answer "not found").</summary>
    public async Task<TransactionDetail?> GetTransactionAsync(ApprovalTransactionType type, int id, IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        var subject = new ApprovalSubjectRef(type, id);
        var (viewer, data) = await ViewerAsync(permissions, cancellationToken);
        var loaded = await LoadSubjectAsync(subject, cancellationToken);
        if (loaded is null)
        {
            return null;
        }

        // A transaction of a batch is decided with its batch: its rounds and log are the batch's.
        var decision = DecisionSubject(subject, loaded);
        var rounds = await approvals.GetRoundsAsync(decision, cancellationToken);
        var events = await approvals.GetEventsAsync(decision, cancellationToken);
        var access = AccessOf(viewer, subject, loaded, rounds, events);
        if (access.Level == TransactionAccessLevel.None)
        {
            return null;
        }

        var context = await ContextAsync(data, cancellationToken);
        var current = rounds.FirstOrDefault(r => r.Status != ApprovalInstanceStatus.Superseded);
        var summary = (await ListItemsForSubjectAsync(subject, loaded, current, data, context, cancellationToken))!;
        var full = access.IsFull;

        RequestDetail? request = null;
        AdjustmentDetail? adjustment = null;
        BatchDetail? batch = null;
        SchemeChangeTransactionDetail? schemeChange = null;
        if (loaded.Request is { } r)
        {
            request = new RequestDetail(r.Source, r.LeaveBaseType, r.StartDate, r.EndDate, r.FirstDayIsHalfDay, r.LastDayIsHalfDay, r.TotalUnits, r.BalanceUnit,
                full ? r.LeaveReasonDescription : null, full ? r.Notes : null, r.ManualDocumentNumber, r.DecisionReason, full ? r.CancellationReason : null,
                [.. r.Days.OrderBy(d => d.LeaveDate).Select(d => new DayView(d.LeaveDate, d.Portion, d.ChargedUnits, d.Exclusion, d.ShiftName, d.PublicHolidayName, d.IsActive))]);
        }
        else if (loaded.Adjustment is { } a)
        {
            var listed = (await adjustments.SearchAsync([a.EmployeeId], cancellationToken)).FirstOrDefault(s => s.Id == a.Id);
            adjustment = new AdjustmentDetail(a.AdjustmentType, listed?.Rule ?? $"Rule {a.LeaveTypeRuleId.ToString(CultureInfo.InvariantCulture)}", a.Units, a.BalanceUnit,
                a.EffectiveDate, full ? a.Reason : null, a.ManualDocumentNumber, a.DecisionReason, full ? a.CancellationReason : null);
        }
        else if (loaded.Batch is { } b)
        {
            batch = await BatchDetailAsync(b, data, full, cancellationToken);
        }
        else if (loaded.Change is { } c)
        {
            var detail = schemeChangeService is null ? null : await schemeChangeService.GetAsync(c.Id, cancellationToken);
            var impact = detail?.Impact;
            schemeChange = new SchemeChangeTransactionDetail(impact?.FromScheme, impact?.FromAssignmentType, detail?.ToScheme, c.ToAssignmentType, c.EffectiveDate,
                full ? c.Reason : null, c.DecisionReason, full ? c.CancellationReason : null, full ? impact : null);
        }

        IReadOnlyList<BalanceView>? balances = full && loaded.EmployeeId is int employeeId ? await BalancesAsync(employeeId, loaded.LeaveTypeId, cancellationToken) : null;
        IReadOnlyList<DocumentView>? documentViews = full ? await DocumentsAsync(subject, cancellationToken) : null;
        var userNames = await users.GetDisplayNamesAsync(rounds.Select(round => round.SubmittedBy).Concat(events.Where(e => e.ActorUserId is not null).Select(e => e.ActorUserId!.Value)).Distinct(), cancellationToken);
        var roundViews = rounds.OrderByDescending(round => round.RoundNo)
            .Select(round => RoundOf(round, [.. events.Where(e => e.InstanceId == round.Id)], data, userNames))
            .ToList();

        return new TransactionDetail(
            summary,
            new AccessView(access.Level, access.Own, access.Approver, access.ApprovalChain, access.Hr, access.MasterApprover, access.Manager, access.Setup),
            request,
            adjustment,
            balances,
            documentViews,
            roundViews,
            Actions(viewer, data, loaded, current),
            batch,
            schemeChange);
    }

    /// <summary>Opens a supporting document for a user with full access to its transaction; null otherwise.</summary>
    public async Task<DocumentContent?> OpenDocumentAsync(ApprovalTransactionType type, int id, int documentId, IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        var subject = new ApprovalSubjectRef(type, id);
        var (viewer, _) = await ViewerAsync(permissions, cancellationToken);
        var loaded = await LoadSubjectAsync(subject, cancellationToken);
        if (loaded is null)
        {
            return null;
        }

        var decision = DecisionSubject(subject, loaded);
        var access = AccessOf(viewer, subject, loaded,
            await approvals.GetRoundsAsync(decision, cancellationToken), await approvals.GetEventsAsync(decision, cancellationToken));
        if (!access.IsFull)
        {
            return null;
        }

        var result = await documents.OpenAsync(Owner(subject), documentId, null, cancellationToken);
        return result.Status == OperationStatus.Succeeded ? result.Value : null;
    }

    /// <summary>The access the user has to a transaction (None when it does not exist).</summary>
    public async Task<TransactionAccess> AccessAsync(ApprovalSubjectRef subject, IReadOnlySet<int> permissions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var (viewer, _) = await ViewerAsync(permissions, cancellationToken);
        var loaded = await LoadSubjectAsync(subject, cancellationToken);
        if (loaded is null)
        {
            return TransactionAccess.Denied;
        }

        var decision = DecisionSubject(subject, loaded);
        return AccessOf(viewer, subject, loaded, await approvals.GetRoundsAsync(decision, cancellationToken), await approvals.GetEventsAsync(decision, cancellationToken));
    }

    // ---- building blocks --------------------------------------------------------------------------------------------

    /// <param name="EmployeeId">The transaction's employee; null for a batch.</param>
    /// <param name="UploadBatchId">The batch a request or adjustment belongs to, or the batch itself.</param>
    private sealed record LoadedSubject(
        int? EmployeeId,
        int? LeaveTypeId,
        LeaveRequest? Request,
        LeaveAdjustment? Adjustment,
        UploadBatch? Batch = null,
        int? UploadBatchId = null,
        Domain.SchemeChanges.SchemeChange? Change = null);

    private sealed class OrganisationContext(IReadOnlyDictionary<int, OrganisationUnit> departments, IReadOnlyDictionary<int, OrganisationUnit> divisions)
    {
        public string? Department(int? id) => id is int value && departments.TryGetValue(value, out var unit) ? unit.Name.Trim() : null;

        public string? Division(int? id) => id is int value && divisions.TryGetValue(value, out var unit) ? unit.Name.Trim() : null;
    }

    private async Task<OrganisationContext> ContextAsync(ApprovalRoutingData data, CancellationToken cancellationToken) => new(
        (await organisation.GetDepartmentsAsync(cancellationToken)).ToDictionary(d => d.Id),
        (await organisation.GetDivisionsAsync(cancellationToken)).ToDictionary(d => d.Id));

    private async Task<LoadedSubject?> LoadSubjectAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        if (subject.IsBatch)
        {
            var batch = await batches.GetAsync(subject.Id, cancellationToken);
            return batch is null ? null : new LoadedSubject(null, null, null, null, batch, batch.Id);
        }

        if (subject.IsSchemeChange)
        {
            var change = schemeChanges is null ? null : await schemeChanges.GetAsync(subject.Id, cancellationToken);
            return change is null ? null : new LoadedSubject(change.EmployeeId, null, null, null, Change: change);
        }

        if (subject.IsRequest)
        {
            var request = await requests.GetAsync(subject.Id, cancellationToken);
            return request is null || ApprovalSubjects.TypeOf(request) != subject.TransactionType
                ? null
                : new LoadedSubject(request.EmployeeId, request.LeaveTypeId, request, null, null, request.UploadBatchId);
        }

        var adjustment = await adjustments.GetAsync(subject.Id, cancellationToken);
        return adjustment is null || ApprovalSubjects.TypeOf(adjustment) != subject.TransactionType
            ? null
            : new LoadedSubject(adjustment.EmployeeId, adjustment.LeaveTypeId, null, adjustment, null, adjustment.UploadBatchId);
    }

    /// <summary>The subject whose approval run decides this one: its batch, or itself.</summary>
    private static ApprovalSubjectRef DecisionSubject(ApprovalSubjectRef subject, LoadedSubject loaded) =>
        !subject.IsBatch && loaded.UploadBatchId is int batchId ? new ApprovalSubjectRef(ApprovalTransactionType.BulkUpload, batchId) : subject;

    private static TransactionAccess AccessOf(Viewer viewer, ApprovalSubjectRef subject, LoadedSubject loaded, IReadOnlyList<ApprovalInstance> rounds, IReadOnlyList<ApprovalEvent> events) =>
        viewer.AccessTo(subject, loaded.EmployeeId, rounds, events, loaded.Batch?.SubmittedBy,
            loaded.Batch is { } batch ? ApprovalSubjects.UploadPermissionOf(batch.UploadType) : null);

    /// <summary>Every transaction of a batch (descriptions and units; no reasons or notes).</summary>
    private async Task<BatchDetail> BatchDetailAsync(UploadBatch batch, ApprovalRoutingData data, bool full, CancellationToken cancellationToken)
    {
        var members = await batches.GetMembersAsync(batch.Id, cancellationToken);
        var employeeIds = members.Select(m => m.EmployeeId).Distinct().ToList();
        var requestIds = members.Where(m => m.Subject.IsRequest).Select(m => m.Subject.Id).ToHashSet();
        var adjustmentIds = members.Where(m => m.Subject.IsAdjustment).Select(m => m.Subject.Id).ToHashSet();
        var lines = new List<BatchLineView>();
        if (requestIds.Count > 0)
        {
            lines.AddRange((await requests.SearchAsync(new LeaveRequestSearch(null, null, null, null, employeeIds), cancellationToken))
                .Where(r => requestIds.Contains(r.Id))
                .Select(r => new BatchLineView(ApprovalTransactionType.CaptureLeave, r.Id, $"LR-{r.Id.ToString(CultureInfo.InvariantCulture)}",
                    new PersonRef(r.EmployeeId, r.EmpCode, r.EmployeeName), r.LeaveType, r.StartDate, r.EndDate, null, r.TotalUnits, r.BalanceUnit, r.Status)));
        }

        if (adjustmentIds.Count > 0)
        {
            lines.AddRange((await adjustments.SearchAsync(employeeIds, cancellationToken))
                .Where(a => adjustmentIds.Contains(a.Id))
                .Select(a => new BatchLineView(AdjustmentTypeOf(a.AdjustmentType), a.Id, $"LA-{a.Id.ToString(CultureInfo.InvariantCulture)}",
                    new PersonRef(a.EmployeeId, a.EmpCode, data.EmployeeOf(a.EmployeeId)?.FullName ?? a.EmployeeName),
                    $"{a.LeaveType} – {a.Rule}", null, null, a.EffectiveDate, a.Units, a.BalanceUnit, a.Status)));
        }

        var uploadedBy = (await users.GetDisplayNamesAsync([batch.SubmittedBy], cancellationToken)).GetValueOrDefault(batch.SubmittedBy);
        return new BatchDetail(batch.UploadType, batch.FileName, batch.LineCount, employeeIds.Count, batch.Comment, uploadedBy, batch.DecisionReason,
            full ? batch.CancellationReason : null,
            [.. lines.OrderBy(l => l.Employee.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Id)]);
    }

    private static ApprovalTransactionType AdjustmentTypeOf(LeaveAdjustmentType type) => type switch
    {
        LeaveAdjustmentType.OpeningBalance => ApprovalTransactionType.OpeningBalance,
        LeaveAdjustmentType.Encashment => ApprovalTransactionType.Encashment,
        _ => ApprovalTransactionType.Adjustment,
    };

    /// <summary>"Opening balances", "Leave requests" and so on.</summary>
    public static string BatchTypeLabel(UploadBatchType type) => type switch
    {
        UploadBatchType.LeaveRequests => "Leave requests",
        UploadBatchType.OpeningBalances => "Opening balances",
        UploadBatchType.Encashments => "Encashments",
        _ => "Adjustments",
    };

    private async Task<IReadOnlyList<BalanceView>> BalancesAsync(int employeeId, int? leaveTypeId, CancellationToken cancellationToken)
    {
        var result = await capture.GetContextAsync(employeeId, cancellationToken);
        if (result.Status != OperationStatus.Succeeded)
        {
            return [];
        }

        return [.. result.Value!.LeaveTypes
            .Where(t => leaveTypeId is null || t.Id == leaveTypeId)
            .Select(t => new BalanceView(t.Id, t.Description, t.BalanceUnit, t.Balances.Sum(b => b.Balance), t.Balances.Sum(b => b.Pending), t.Balances.Sum(b => b.Available)))];
    }

    private async Task<IReadOnlyList<DocumentView>> DocumentsAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        if (subject.IsBatch || subject.IsSchemeChange)
        {
            return [];
        }

        var listed = await documents.ListAsync(Owner(subject), null, cancellationToken);
        if (listed.Status != OperationStatus.Succeeded)
        {
            return [];
        }

        var names = await users.GetDisplayNamesAsync(listed.Value!.Select(d => d.UploadedBy), cancellationToken);
        return [.. listed.Value!.Select(d => new DocumentView(d.Id, d.OriginalFileName, d.Description, d.ContentType, d.SizeBytes,
            names.GetValueOrDefault(d.UploadedBy), d.UploadedDate))];
    }

    private static DocumentOwnerRef Owner(ApprovalSubjectRef subject) =>
        subject.IsRequest ? DocumentOwnerRef.Request(subject.Id) : DocumentOwnerRef.Adjustment(subject.Id);

    /// <summary>Pending runs the user may action (Action), override (Master Approver) or only see (HR, team).</summary>
    private async Task<List<TransactionListItem>> InboxItemsAsync(Viewer viewer, ApprovalRoutingData data, OrganisationContext context, CancellationToken cancellationToken)
    {
        var pending = await approvals.GetPendingAsync(cancellationToken);
        var batchTypes = (await batches.SearchAsync([.. pending.Where(i => i.UploadBatchId is not null).Select(i => i.UploadBatchId!.Value)], cancellationToken))
            .ToDictionary(b => b.Id, b => b.UploadType);
        var relations = new Dictionary<int, InboxRelation>();
        foreach (var instance in pending.Where(i => i.RequesterEmployeeId is null || i.RequesterEmployeeId != viewer.EmployeeId))
        {
            var step = instance.CurrentStep;
            int? batchPermission = instance.UploadBatchId is int batchId && batchTypes.TryGetValue(batchId, out var batchType) ? ApprovalSubjects.UploadPermissionOf(batchType) : null;
            if (viewer.EmployeeId is int me && step is { Status: ApprovalStepStatus.Pending } && ApprovalRun.AuthorityOver(instance, step, me, data) is not null)
            {
                relations[instance.Id] = InboxRelation.Action;
            }
            else if (viewer.IsMasterApprover)
            {
                relations[instance.Id] = InboxRelation.Override;
            }
            else if (viewer.IsHrFor(instance.Subject, batchPermission)
                || (instance.Subject.IsRequest && instance.EmployeeId is int employee && viewer.TeamEmployeeIds.Contains(employee)))
            {
                relations[instance.Id] = InboxRelation.ViewOnly;
            }
        }

        var listed = await ListItemsAsync([.. pending.Where(i => relations.ContainsKey(i.Id))], data, context, cancellationToken);
        return [.. relations
            .Where(r => listed.ContainsKey(r.Key))
            .Select(r => listed[r.Key] with { Relation = r.Value })
            .OrderBy(i => i.Relation)
            .ThenBy(i => i.SubmittedDate)];
    }

    /// <summary>List items for runs, keyed by instance id.</summary>
    private async Task<Dictionary<int, TransactionListItem>> ListItemsAsync(IReadOnlyList<ApprovalInstance> instances, ApprovalRoutingData data, OrganisationContext context, CancellationToken cancellationToken)
    {
        var employeeIds = instances.Where(i => i.EmployeeId is not null).Select(i => i.EmployeeId!.Value).Distinct().ToList();
        var requestIds = instances.Where(i => i.Subject.IsRequest).Select(i => i.Subject.Id).ToHashSet();
        var adjustmentIds = instances.Where(i => i.Subject.IsAdjustment).Select(i => i.Subject.Id).ToHashSet();
        var batchIds = instances.Where(i => i.Subject.IsBatch).Select(i => i.Subject.Id).ToList();
        var requestRows = requestIds.Count == 0 ? [] : (await requests.SearchAsync(new LeaveRequestSearch(null, null, null, null, employeeIds), cancellationToken)).Where(r => requestIds.Contains(r.Id)).ToDictionary(r => r.Id);
        var adjustmentRows = adjustmentIds.Count == 0 ? [] : (await adjustments.SearchAsync(employeeIds, cancellationToken)).Where(a => adjustmentIds.Contains(a.Id)).ToDictionary(a => a.Id);
        var batchRows = batchIds.Count == 0 ? [] : (await batches.SearchAsync(batchIds, cancellationToken)).ToDictionary(b => b.Id);
        var changeIds = instances.Where(i => i.Subject.IsSchemeChange).Select(i => i.Subject.Id).ToHashSet();
        var changeRows = changeIds.Count == 0 || schemeChanges is null
            ? []
            : (await schemeChanges.SearchAsync(null, cancellationToken)).Where(c => changeIds.Contains(c.Id)).ToDictionary(c => c.Id);
        var placements = await employeePositions.GetPositionsOfAsync(employeeIds, cancellationToken);

        var result = new Dictionary<int, TransactionListItem>();
        foreach (var instance in instances)
        {
            var id = instance.Subject.Id;
            var item = instance.Subject.IsRequest
                ? requestRows.TryGetValue(id, out var request) ? FromRequest(request, instance, data, context, placements) : null
                : instance.Subject.IsBatch
                    ? batchRows.TryGetValue(id, out var batch) ? FromBatch(batch, instance, data) : null
                    : instance.Subject.IsSchemeChange
                        ? changeRows.TryGetValue(id, out var change) ? FromSchemeChange(change, instance, data, context, placements) : null
                    : adjustmentRows.TryGetValue(id, out var adjustment) ? FromAdjustment(adjustment, instance, data, context, placements) : null;
            if (item is not null)
            {
                result[instance.Id] = item with { InstanceId = instance.Id, InstanceVersion = instance.Version };
            }
        }

        return result;
    }

    private async Task<TransactionListItem?> ListItemsForSubjectAsync(ApprovalSubjectRef subject, LoadedSubject loaded, ApprovalInstance? current, ApprovalRoutingData data, OrganisationContext context, CancellationToken cancellationToken)
    {
        if (subject.IsBatch)
        {
            var found = await batches.SearchAsync([subject.Id], cancellationToken);
            var batch = found.Count > 0 ? found[0] : null;
            return batch is null ? null : FromBatch(batch, current, data);
        }

        var employeeId = loaded.EmployeeId!.Value;
        var placements = await employeePositions.GetPositionsOfAsync([employeeId], cancellationToken);
        if (subject.IsSchemeChange)
        {
            var row = schemeChanges is null ? null : (await schemeChanges.SearchAsync(employeeId, cancellationToken)).FirstOrDefault(c => c.Id == subject.Id);
            return row is null ? null : FromSchemeChange(row, current, data, context, placements);
        }

        if (subject.IsRequest)
        {
            var row = (await requests.SearchAsync(new LeaveRequestSearch(employeeId, null, null, null), cancellationToken)).FirstOrDefault(r => r.Id == subject.Id);
            return row is null ? null : FromRequest(row, current, data, context, placements);
        }

        var adjustment = (await adjustments.SearchAsync([employeeId], cancellationToken)).FirstOrDefault(a => a.Id == subject.Id);
        return adjustment is null ? null : FromAdjustment(adjustment, current, data, context, placements);
    }

    /// <summary>Every request and adjustment of the employees, with their current approval progress (a batch's for its transactions).</summary>
    private async Task<List<TransactionListItem>> TransactionsOfAsync(IReadOnlyCollection<int> employeeIds, LeaveRequestSearch? filter, ApprovalRoutingData data, OrganisationContext context, CancellationToken cancellationToken)
    {
        var items = await RequestItemsAsync(filter ?? new LeaveRequestSearch(null, null, null, null, employeeIds), data, context, cancellationToken);
        var adjustmentRows = await adjustments.SearchAsync(employeeIds, cancellationToken);
        var runs = (await approvals.GetCurrentRunsAsync([], [.. adjustmentRows.Select(a => a.Id)], cancellationToken)).ToDictionary(r => r.LeaveAdjustmentId!.Value);
        var batchRuns = await BatchRunsAsync(adjustmentRows.Select(a => a.UploadBatchId), cancellationToken);
        var placements = await employeePositions.GetPositionsOfAsync(employeeIds, cancellationToken);
        items.AddRange(adjustmentRows.Select(a => FromAdjustment(a, a.UploadBatchId is int batchId ? batchRuns.GetValueOrDefault(batchId) : runs.GetValueOrDefault(a.Id), data, context, placements)));
        return items;
    }

    private async Task<List<TransactionListItem>> RequestItemsAsync(LeaveRequestSearch search, ApprovalRoutingData data, OrganisationContext context, CancellationToken cancellationToken)
    {
        var rows = await requests.SearchAsync(search, cancellationToken);
        var runs = (await approvals.GetCurrentRunsAsync([.. rows.Select(r => r.Id)], [], cancellationToken)).ToDictionary(r => r.LeaveRequestId!.Value);
        var batchRuns = await BatchRunsAsync(rows.Select(r => r.UploadBatchId), cancellationToken);
        var placements = await employeePositions.GetPositionsOfAsync([.. rows.Select(r => r.EmployeeId).Distinct()], cancellationToken);
        return [.. rows.Select(r => FromRequest(r, r.UploadBatchId is int batchId ? batchRuns.GetValueOrDefault(batchId) : runs.GetValueOrDefault(r.Id), data, context, placements))];
    }

    /// <summary>The current run of each batch, keyed by batch id.</summary>
    private async Task<IReadOnlyDictionary<int, ApprovalInstance>> BatchRunsAsync(IEnumerable<int?> batchIds, CancellationToken cancellationToken)
    {
        var ids = batchIds.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<int, ApprovalInstance>()
            : (await approvals.GetCurrentBatchRunsAsync(ids, cancellationToken)).ToDictionary(r => r.UploadBatchId!.Value);
    }

    private static TransactionListItem FromRequest(LeaveRequestSummary row, ApprovalInstance? run, ApprovalRoutingData data, OrganisationContext context, IReadOnlyDictionary<int, int> placements)
    {
        var position = placements.TryGetValue(row.EmployeeId, out var p) ? data.PositionOf(p) : null;
        var type = row.Source == LeaveRequestSource.SelfService ? ApprovalTransactionType.SelfService : ApprovalTransactionType.CaptureLeave;
        return new TransactionListItem(type, row.Id, $"LR-{row.Id.ToString(CultureInfo.InvariantCulture)}", new PersonRef(row.EmployeeId, row.EmpCode, row.EmployeeName),
            context.Department(position?.DepartmentId), context.Division(position?.DivisionId), row.LeaveType, row.LeaveTypeColor,
            row.StartDate, row.EndDate, null, row.TotalUnits, row.BalanceUnit, row.Status, row.CreatedDate, run?.SubmittedDate,
            InBatch(ProgressOf(row.Status, run, data), row.UploadBatchId), null, OwnRun(run)?.Id, OwnRun(run)?.Version, row.UploadBatchId);
    }

    private static TransactionListItem FromAdjustment(LeaveAdjustmentSummary row, ApprovalInstance? run, ApprovalRoutingData data, OrganisationContext context, IReadOnlyDictionary<int, int> placements)
    {
        var position = placements.TryGetValue(row.EmployeeId, out var p) ? data.PositionOf(p) : null;
        var name = data.EmployeeOf(row.EmployeeId)?.FullName ?? row.EmployeeName;
        return new TransactionListItem(AdjustmentTypeOf(row.AdjustmentType), row.Id, $"LA-{row.Id.ToString(CultureInfo.InvariantCulture)}", new PersonRef(row.EmployeeId, row.EmpCode, name),
            context.Department(position?.DepartmentId), context.Division(position?.DivisionId), row.LeaveType, row.LeaveTypeColor,
            null, null, row.EffectiveDate, row.Units, row.BalanceUnit, row.Status, row.CreatedDate, run?.SubmittedDate,
            InBatch(ProgressOf(row.Status, run, data), row.UploadBatchId), null, OwnRun(run)?.Id, OwnRun(run)?.Version, row.UploadBatchId);
    }

    /// <summary>
    /// A bulk upload batch in a list: it has no single employee, so the "employee" describes its size and the leave type
    /// its kind; <see cref="TransactionListItem.LineCount"/> and <see cref="TransactionListItem.FileName"/> say the rest.
    /// </summary>
    private static TransactionListItem FromBatch(UploadBatchSummary batch, ApprovalInstance? run, ApprovalRoutingData data)
    {
        var employees = batch.EmployeeCount == 1 ? "1 employee" : $"{batch.EmployeeCount.ToString(CultureInfo.InvariantCulture)} employees";
        return new TransactionListItem(ApprovalTransactionType.BulkUpload, batch.Id, $"BU-{batch.Id.ToString(CultureInfo.InvariantCulture)}",
            new PersonRef(0, null, employees), null, null, $"{BatchTypeLabel(batch.UploadType)} (bulk upload)", null,
            null, null, null, batch.TotalUnits, Domain.Configuration.LeaveTypes.BalanceUnit.Days, batch.Status, batch.SubmittedDate, batch.SubmittedDate,
            ProgressOf(batch.Status, run, data), null, run?.Id, run?.Version, batch.Id, batch.LineCount, batch.FileName);
    }

    /// <summary>A scheme change in a list: the "leave type" says what it changes; its date is the effective date.</summary>
    private static TransactionListItem FromSchemeChange(SchemeChanges.SchemeChangeSummary row, ApprovalInstance? run, ApprovalRoutingData data, OrganisationContext context, IReadOnlyDictionary<int, int> placements)
    {
        var position = placements.TryGetValue(row.EmployeeId, out var p) ? data.PositionOf(p) : null;
        var name = data.EmployeeOf(row.EmployeeId)?.FullName ?? row.EmployeeName;
        var to = row.ToAssignmentType == Domain.Employees.AssignmentType.NotEntitled ? "Not Entitled" : row.ToScheme ?? "another scheme";
        return new TransactionListItem(ApprovalTransactionType.SchemeChange, row.Id, $"SC-{row.Id.ToString(CultureInfo.InvariantCulture)}", new PersonRef(row.EmployeeId, row.EmpCode, name),
            context.Department(position?.DepartmentId), context.Division(position?.DivisionId), $"Scheme change: {row.FromScheme ?? "Not Entitled"} → {to}", null,
            null, null, row.EffectiveDate, 0m, Domain.Configuration.LeaveTypes.BalanceUnit.Days, row.Status, row.CreatedDate, run?.SubmittedDate,
            ProgressOf(row.Status, run, data), null, run?.Id, run?.Version);
    }

    /// <summary>A transaction of a batch has no run of its own: its list item carries no run to action.</summary>
    private static ApprovalInstance? OwnRun(ApprovalInstance? run) => run is { UploadBatchId: null } ? run : null;

    private static ApprovalProgress InBatch(ApprovalProgress progress, int? uploadBatchId) =>
        uploadBatchId is int batchId ? progress with { Stage = $"{progress.Stage} (batch BU-{batchId.ToString(CultureInfo.InvariantCulture)})" } : progress;

    // ---- progress, steps and timeline --------------------------------------------------------------------------------

    /// <summary>The approval stage in words, e.g. "Awaiting Level 1 recommendation".</summary>
    public static ApprovalProgress ProgressOf(LeaveRequestStatus status, ApprovalInstance? run, ApprovalRoutingData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (run is null)
        {
            return status switch
            {
                LeaveRequestStatus.Draft => new("Draft (not submitted)", ProgressTone.Draft, null, null, null, 0, null, []),
                LeaveRequestStatus.Approved => new("Approved (posted directly, no approval workflow)", ProgressTone.Approved, null, null, null, 0, null, []),
                LeaveRequestStatus.Cancelled => new("Cancelled", ProgressTone.Cancelled, null, null, null, 0, null, []),
                LeaveRequestStatus.Declined => new("Declined", ProgressTone.Declined, null, null, null, 0, null, []),
                _ => new("Submitted", ProgressTone.Pending, null, null, null, 0, null, []),
            };
        }

        var step = run.CurrentStep;
        var label = step is null ? null : LevelLabel(run, step);
        return run.Status switch
        {
            ApprovalInstanceStatus.Pending when step is { Status: ApprovalStepStatus.Unresolved } =>
                new($"Routing exception at {label}", ProgressTone.Exception, run.Status, null, run.CurrentLevelNo, run.LevelCount, label, Holdings(step, data)),
            ApprovalInstanceStatus.Pending =>
                new($"Awaiting {label}", ProgressTone.Pending, run.Status, null, run.CurrentLevelNo, run.LevelCount, label, step is null ? [] : Holdings(step, data)),
            ApprovalInstanceStatus.Approved => new(run.Outcome switch
            {
                ApprovalOutcome.ApprovedAutomatically => "Approved automatically (no independent approval)",
                ApprovalOutcome.ApprovedByMasterApprover => "Approved by the Leave Master Approver",
                _ => "Approved",
            }, run.Outcome == ApprovalOutcome.ApprovedAutomatically ? ProgressTone.Automatic : ProgressTone.Approved, run.Status, run.Outcome, null, run.LevelCount, null, []),
            ApprovalInstanceStatus.Declined => new(run.Outcome == ApprovalOutcome.DeclinedByMasterApprover ? "Declined by the Leave Master Approver" : "Declined",
                ProgressTone.Declined, run.Status, run.Outcome, null, run.LevelCount, null, []),
            _ => new("Cancelled", ProgressTone.Cancelled, run.Status, null, null, run.LevelCount, null, []),
        };
    }

    /// <summary>
    /// "Description (id)". EMS position descriptions usually end with their own id already ("Cleaner (4)"), so the id is
    /// added only when it is missing.
    /// </summary>
    public static string PositionLabel(string description, int positionId)
    {
        ArgumentNullException.ThrowIfNull(description);
        var trimmed = description.Trim();
        var suffix = $"({positionId.ToString(CultureInfo.InvariantCulture)})";
        return trimmed.EndsWith(suffix, StringComparison.Ordinal) ? trimmed : $"{trimmed} {suffix}";
    }

    /// <summary>"Level 1 recommendation", "Level 2 approval", "Level 2 of 3 approval".</summary>
    public static string LevelLabel(ApprovalInstance run, ApprovalStep step)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(step);
        var level = step.LevelNo.ToString(CultureInfo.InvariantCulture);
        return step.RequiredRole switch
        {
            ApprovalStepRole.LeaveRecommender when run.LevelCount == 1 => $"Level {level} approval (Leave Recommender)",
            ApprovalStepRole.LeaveRecommender => $"Level {level} recommendation",
            ApprovalStepRole.LeaveApprover => $"Level {level} approval",
            _ => run.LevelCount == 1 ? "approval" : $"Level {level} of {run.LevelCount.ToString(CultureInfo.InvariantCulture)} approval",
        };
    }

    private static IReadOnlyList<PositionHolding> Holdings(ApprovalStep step, ApprovalRoutingData data) =>
        [.. step.Positions.OrderBy(p => p.PositionId).Select(p =>
        {
            var holder = data.HolderOf(p.PositionId, data.Today);
            return new PositionHolding(p.PositionId, PositionLabel(p.PositionDescription, p.PositionId),
                holder.EmployeeId is int e ? data.EmployeeOf(e)?.FullName : null, holder.IsActing, holder.EmployeeId is null, !data.IsPositionActive(p.PositionId),
                holder.EmployeeId);
        })];

    private static RoundView RoundOf(ApprovalInstance round, IReadOnlyList<ApprovalEvent> events, ApprovalRoutingData data, IReadOnlyDictionary<int, string> userNames)
    {
        var steps = round.Steps.OrderBy(s => s.LevelNo).Select(step =>
        {
            // The current level and the levels still to come show who holds their positions today.
            var open = round.Status == ApprovalInstanceStatus.Pending && (step.IsOpen || step.Status == ApprovalStepStatus.Waiting);
            return new StepView(
                step.LevelNo,
                LevelLabel(round, step),
                step.RequiredRole,
                step.Status,
                ToneOf(step.Status),
                step.ExceptionCode,
                step.ExceptionMessage,
                open ? Holdings(step, data) : [.. step.Positions.OrderBy(p => p.PositionId).Select(p => new PositionHolding(p.PositionId,
                    PositionLabel(p.PositionDescription, p.PositionId), null, false, false, false))],
                step.ActionedByEmployeeId is int actor ? Person(actor, data) : null,
                step.ActionedViaPositionId is int via ? PositionLabel(data.DescriptionOf(via), via) : null,
                step.ActionedAsActing ?? false,
                step.ClosedDate,
                step.Comment);
        }).ToList();

        var timeline = events.OrderBy(e => e.Id).Select(e => new TimelineEvent(
            e.Id,
            e.EventType,
            ToneOf(e.EventType),
            TitleOf(e, round),
            e.LevelNo,
            e.ActorEmployeeId is int actor ? Person(actor, data) : null,
            e.ActorUserId is int user ? userNames.GetValueOrDefault(user) : null,
            e.ActorPositionId is int position ? PositionLabel(data.DescriptionOf(position), position) : null,
            e.ActorIsActing ?? false,
            e.IsMasterApprover,
            e.Detail,
            e.Comment,
            e.OccurredAt)).ToList();

        return new RoundView(round.Id, round.Version, round.RoundNo, round.Method, round.OrganogramLevels, round.WorkflowName, round.WorkflowMatch,
            round.Status, round.Outcome, round.CurrentLevelNo, round.SubmittedDate, userNames.GetValueOrDefault(round.SubmittedBy), round.CompletedDate, steps, timeline);
    }

    private static PersonRef Person(int employeeId, ApprovalRoutingData data)
    {
        var employee = data.EmployeeOf(employeeId);
        return new PersonRef(employeeId, employee?.EmpCode, employee?.FullName ?? $"Employee {employeeId.ToString(CultureInfo.InvariantCulture)}");
    }

    private static ProgressTone ToneOf(ApprovalStepStatus status) => status switch
    {
        ApprovalStepStatus.Pending or ApprovalStepStatus.Waiting => ProgressTone.Pending,
        ApprovalStepStatus.Unresolved => ProgressTone.Exception,
        ApprovalStepStatus.Approved => ProgressTone.Approved,
        ApprovalStepStatus.Declined => ProgressTone.Declined,
        ApprovalStepStatus.SkippedRequester => ProgressTone.Automatic,
        ApprovalStepStatus.SkippedByOverride => ProgressTone.Override,
        _ => ProgressTone.Cancelled,
    };

    private static ProgressTone ToneOf(ApprovalEventType type) => type switch
    {
        ApprovalEventType.LevelApproved or ApprovalEventType.TransactionApproved => ProgressTone.Approved,
        ApprovalEventType.Declined or ApprovalEventType.MasterApproverDeclined => ProgressTone.Declined,
        ApprovalEventType.SkippedRequester or ApprovalEventType.TransactionApprovedAutomatically => ProgressTone.Automatic,
        ApprovalEventType.MasterApproverApproved or ApprovalEventType.SkippedByOverride => ProgressTone.Override,
        ApprovalEventType.RoutingException or ApprovalEventType.RetryStillUnresolved => ProgressTone.Exception,
        ApprovalEventType.Cancelled or ApprovalEventType.Superseded => ProgressTone.Cancelled,
        ApprovalEventType.LevelActivated => ProgressTone.Pending,
        _ => ProgressTone.Info,
    };

    private static string TitleOf(ApprovalEvent e, ApprovalInstance round)
    {
        var step = e.StepId is int stepId ? round.Steps.FirstOrDefault(s => s.Id == stepId) : null;
        var level = step is null ? $"Level {e.LevelNo?.ToString(CultureInfo.InvariantCulture)}" : LevelLabel(round, step);
        var capital = char.ToUpperInvariant(level[0]) + level[1..];
        return e.EventType switch
        {
            ApprovalEventType.Submitted => round.RoundNo > 1 ? "Resubmitted after an edit" : "Submitted",
            ApprovalEventType.Superseded => "Edited: approval restarted",
            ApprovalEventType.PositionsAssigned => step?.Positions.Any(p => p.AssignedByRetry) == true ? $"{capital} routed after a retry" : $"{capital} routed",
            ApprovalEventType.RoutingException => $"Routing exception: {level}",
            ApprovalEventType.RetryStillUnresolved => $"Retry: {level} still unresolved",
            ApprovalEventType.LevelActivated => $"Awaiting {level}",
            ApprovalEventType.LevelApproved => step?.RequiredRole == ApprovalStepRole.LeaveRecommender && round.LevelCount > 1 ? "Recommended" : $"{capital}: approved",
            ApprovalEventType.Declined => "Declined",
            ApprovalEventType.SkippedRequester => $"{capital} skipped automatically",
            ApprovalEventType.MasterApproverApproved => "Master Approver override: approved",
            ApprovalEventType.MasterApproverDeclined => "Declined by the Master Approver",
            ApprovalEventType.SkippedByOverride => $"{capital} skipped by the override",
            ApprovalEventType.TransactionApproved => "Final approval",
            ApprovalEventType.Cancelled => "Cancelled",
            ApprovalEventType.TransactionApprovedAutomatically => "Approved automatically: no independent approval",
            _ => e.EventType.ToString(),
        };
    }

    private static WorkspaceCapabilities Capabilities(Viewer viewer, ApprovalRoutingData data) => new(
        viewer.EmployeeId is not null,
        viewer.EmployeeId is not null && viewer.Has(LeavePermissions.SelfService),
        viewer.Has(LeavePermissions.CaptureLeave),
        viewer.Has(LeavePermissions.LeaveAdjustments),
        viewer.Has(LeavePermissions.LeaveCalendar),
        viewer.IsLeaveSetup,
        viewer.IsMasterApprover,
        viewer.HeldPositions.Any(data.IsApprovalPosition),
        viewer.TeamEmployeeIds.Count > 0);

    /// <summary>
    /// What the user may do now. A transaction of a batch is never actioned on its own (only its batch is), apart from
    /// cancelling approved leave, which the batch's final approver or the Master Approver may do one request at a time.
    /// </summary>
    private ActionsView Actions(Viewer viewer, ApprovalRoutingData data, LoadedSubject loaded, ApprovalInstance? current)
    {
        var enabled = engine.ProcessingEnabled;
        if (current is not { IsPending: true } || (loaded.Batch is null && loaded.UploadBatchId is not null))
        {
            // Approved leave not yet started: its final approver or the Leave Master Approver may cancel it.
            var mayCancelApproved = enabled && loaded.Request is { Status: LeaveRequestStatus.Approved } approved
                && ApprovalEngine.MayCancelApproved(current, viewer.EmployeeId, approved.StartDate, data, approved.EmployeeId);
            return new ActionsView(enabled, OwnRun(current)?.Id, OwnRun(current)?.Version, false, false, false, false, null,
                loaded.UploadBatchId is int batchId && loaded.Batch is null && current is { IsPending: true }
                    ? $"This transaction is part of bulk upload batch BU-{batchId.ToString(CultureInfo.InvariantCulture)}: it is approved, declined or cancelled with the batch."
                    : null,
                mayCancelApproved);
        }

        var own = viewer.EmployeeId is int me0 && me0 == current.RequesterEmployeeId;
        var step = current.CurrentStep;
        var held = viewer.EmployeeId is int me && step is { Status: ApprovalStepStatus.Pending } ? ApprovalRun.AuthorityOver(current, step, me, data) : null;
        // Only the capturer (or uploader) cancels, and only until a level is approved.
        var capturedBy = loaded.Request?.CreatedBy ?? loaded.Adjustment?.CreatedBy ?? loaded.Batch?.SubmittedBy ?? loaded.Change?.CreatedBy ?? 0;
        var mayCancel = ApprovalEngine.MayCancelPending(current, capturedBy, viewer.UserId);
        return new ActionsView(
            enabled,
            current.Id,
            current.Version,
            held is not null,
            held is not null,
            viewer.IsMasterApprover && !own,
            mayCancel,
            held is { } h ? $"{PositionLabel(data.DescriptionOf(h.PositionId), h.PositionId)}{(h.IsActing ? ", acting" : string.Empty)}" : null,
            enabled ? null : ApprovalEngine.ProcessingOffMessage);
    }
}
