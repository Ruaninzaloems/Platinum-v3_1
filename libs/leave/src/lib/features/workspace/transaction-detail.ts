import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, RouterLink } from '@angular/router';

import { STATUS_LABELS, formatIsoDate, formatUnits } from '../leave-management/leave-requests/leave-requests.models';
import { OperationProgressService } from '../../core/operation-progress';
import { ErrorPopup } from '../../shared/error-popup';
import { OperationProgressPanel } from '../../shared/operation-progress-panel';
import { ApprovalTimeline } from './approval-timeline';
import {
  ApprovalAction,
  TRANSACTION_TYPE_LABELS,
  TransactionDetail,
  TransactionType,
  holdingText,
  toneClass,
} from './workspace.models';
import { WorkspaceService } from './workspace.service';

const ADJUSTMENT_LABELS: Record<string, string> = {
  OpeningBalance: 'Opening balance',
  Adjustment: 'Adjustment',
  Encashment: 'Encashment',
};

/** The pop-up title when an action is refused. */
const ACTION_FAILED: Record<ApprovalAction, string> = {
  approve: 'Not approved',
  decline: 'Not declined',
  'override/approve': 'Override not applied',
  'override/decline': 'Override not applied',
  cancel: 'Not cancelled',
};

/**
 * Leave Management › Transaction: one read-only page for leave requests, adjustments, encashments and opening
 * balances, with the approval chain and workflow history. What it shows comes from the API: managers and Leave Setup
 * users see no reason, notes, balances or documents. Approve / Decline appear only for a holder of the current level's
 * positions; the Master Approver override is a separate, clearly marked action; all stay disabled while approval
 * processing is switched off.
 */
@Component({
  selector: 'app-transaction-detail',
  imports: [DatePipe, NgTemplateOutlet, ErrorPopup, FormsModule, RouterLink, MatIconModule, MatProgressSpinnerModule, ApprovalTimeline, OperationProgressPanel],
  templateUrl: './transaction-detail.html',
})
export class TransactionDetailPage {
  private readonly workspace = inject(WorkspaceService);
  private readonly route = inject(ActivatedRoute);
  private readonly snackBar = inject(MatSnackBar);
  private readonly operations = inject(OperationProgressService);

  /** The decision being processed: approving a large bulk upload batch takes minutes, so its progress is shown. */
  protected readonly operationId = signal<string | null>(null);

  // Followed as they change: a batch links to its transactions and back, on this same page.
  private type = this.route.snapshot.paramMap.get('type') as TransactionType;
  private id = Number(this.route.snapshot.paramMap.get('id'));

  protected readonly detail = signal<TransactionDetail | null>(null);
  protected readonly notFound = signal(false);
  protected readonly loadFailed = signal(false);
  protected readonly comment = signal('');
  protected readonly busy = signal(false);
  /** A refused decision or cancellation: shown in a pop-up titled actionTitle. */
  protected readonly actionError = signal<string | null>(null);
  protected readonly actionTitle = signal('Not done');

  protected readonly typeLabels = TRANSACTION_TYPE_LABELS;
  protected readonly adjustmentLabels = ADJUSTMENT_LABELS;
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly date = formatIsoDate;
  protected readonly units = formatUnits;
  protected readonly toneClass = toneClass;
  protected readonly holding = holdingText;

  protected readonly hasActions = computed(() => {
    const a = this.detail()?.actions;
    return !!a && (a.canApprove || a.canDecline || a.canOverride || a.canCancel || !!a.canCancelApproved);
  });

  protected readonly accessNote = computed(() => {
    const access = this.detail()?.access;
    if (!access || access.level === 'Full') {
      return null;
    }
    if (access.approvalChain) {
      return 'You see the summary and approval history because your position is, or was, part of this approval chain. The reason, notes, balances and documents are available only to whoever holds the pending approval level now.';
    }
    return access.manager
      ? 'You see this request because the employee reports to your position. The reason, notes, balances and documents are not shown, and viewing does not allow you to approve.'
      : 'You see the approval history of this transaction through Leave Setup. Personal details, balances and documents are not shown.';
  });

  constructor() {
    this.route.paramMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      this.type = params.get('type') as TransactionType;
      this.id = Number(params.get('id'));
      this.detail.set(null);
      this.comment.set('');
      this.actionError.set(null);
      this.load();
    });
  }

  protected load(): void {
    this.loadFailed.set(false);
    this.notFound.set(false);
    this.workspace.transaction(this.type, this.id).subscribe({
      next: (detail) => this.detail.set(detail),
      error: (error: HttpErrorResponse) => (error.status === 404 ? this.notFound.set(true) : this.loadFailed.set(true)),
    });
  }

  protected documentUrl(documentId: number): string {
    return this.workspace.documentUrl(this.type, this.id, documentId);
  }

  /** Cancels approved leave that has not started; the reason (at most 100 characters) is required. */
  protected cancelApproved(): void {
    const text = this.comment().trim();
    if (!text) {
      this.fail('Not cancelled', 'A reason is required to cancel.');
      return;
    }
    if (text.length > 100) {
      this.fail('Not cancelled', 'The reason for cancellation cannot be longer than 100 characters.');
      return;
    }

    this.busy.set(true);
    this.actionError.set(null);
    this.workspace.cancelApproved(this.type, this.id, text).subscribe({
      next: () => {
        this.busy.set(false);
        this.comment.set('');
        this.snackBar.open('Approved leave cancelled; the balance is restored.', 'Close', { duration: 4000 });
        this.load();
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(false);
        this.fail('Not cancelled', (error.error as { title?: string } | null)?.title ?? 'The leave could not be cancelled.');
        this.load();
      },
    });
  }

  protected act(action: ApprovalAction): void {
    const actions = this.detail()?.actions;
    if (!actions?.processingEnabled || actions.instanceId === null || actions.version === null) {
      return;
    }

    const text = this.comment().trim();
    if ((action === 'decline' || action === 'override/decline' || action === 'cancel') && !text) {
      this.fail(ACTION_FAILED[action], action === 'cancel' ? 'A reason is required to cancel.' : 'A reason is required to decline.');
      return;
    }

    this.busy.set(true);
    this.actionError.set(null);
    const operationId = this.operations.newId();
    this.operationId.set(operationId);
    this.workspace.act(actions.instanceId, action, actions.version, text || null, operationId).subscribe({
      next: () => {
        this.busy.set(false);
        this.operationId.set(null);
        this.comment.set('');
        this.snackBar.open('Done.', 'Close', { duration: 3000 });
        this.load();
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(false);
        this.operationId.set(null);
        this.fail(ACTION_FAILED[action], (error.error as { title?: string } | null)?.title ?? 'The action could not be completed.');
        this.load();
      },
    });
  }

  private fail(title: string, message: string): void {
    this.actionTitle.set(title);
    this.actionError.set(message);
  }
}
