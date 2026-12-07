import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { RouterLink } from '@angular/router';

import { ErrorPopup } from '../../../shared/error-popup';
import { ApprovalMethods } from '../approval-workflows/approval-methods';
import { PositionOption } from '../position-approvals/position-approvals.models';
import { PositionPicker } from '../position-approvals/position-picker';
import {
  LeaveSetup,
  LeaveSetupService,
  MasterApproverHistoryEntry,
  MasterApproverPosition,
} from '../setup/leave-setup.service';

/**
 * Configuration › Leave Approvals › Setup: the Leave Master Approver and each transaction type's approval method.
 * The Master Approver is stored with Leave Setup, so saving it sends the saved Leave Setup values unchanged.
 */
@Component({
  selector: 'app-approval-setup',
  imports: [DatePipe, ErrorPopup, MatIconModule, MatProgressSpinnerModule, RouterLink, PositionPicker, ApprovalMethods],
  templateUrl: './approval-setup.html',
  styleUrl: './approval-setup.scss',
})
export class ApprovalSetupPage {
  private readonly leaveSetup = inject(LeaveSetupService);
  private readonly snackBar = inject(MatSnackBar);

  protected readonly setup = signal<LeaveSetup | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly fieldError = signal<string | null>(null);
  protected readonly saveError = signal<string | null>(null);

  /** Positions for the picker, with who holds them today. */
  protected readonly positions = signal<MasterApproverPosition[]>([]);
  protected readonly positionOptions = computed<PositionOption[]>(() =>
    this.positions().map((p) => ({
      id: p.positionId,
      description: p.description,
      detail: p.isVacant ? 'Vacant' : `${p.holderName}${p.holderIsActing ? ' (acting)' : ''}`,
    })),
  );
  protected readonly masterApproverId = signal<number | null>(null);
  protected readonly history = signal<MasterApproverHistoryEntry[] | null>(null);

  protected readonly dirty = computed(() => this.masterApproverId() !== (this.setup()?.masterApproverPositionId ?? null));

  /** The chosen position as the picker list knows it (falls back to the saved one). */
  protected readonly masterApprover = computed(() => {
    const id = this.masterApproverId();
    if (id === null) {
      return null;
    }
    const saved = this.setup()?.masterApprover;
    return this.positions().find((p) => p.positionId === id) ?? (saved?.positionId === id ? saved : null);
  });

  constructor() {
    this.load();
    this.leaveSetup.positions().subscribe({
      next: (positions) => this.positions.set(positions),
      error: () => this.positions.set([]),
    });
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.leaveSetup.get().subscribe({
      next: (setup) => {
        this.showSaved(setup);
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected pick(option: PositionOption | null): void {
    this.masterApproverId.set(option?.id ?? null);
    this.fieldError.set(null);
  }

  protected discard(): void {
    const setup = this.setup();
    if (setup) {
      this.showSaved(setup);
    }
  }

  protected save(): void {
    const setup = this.setup();
    if (!setup?.isConfigured) {
      return;
    }
    this.saving.set(true);
    this.fieldError.set(null);
    this.saveError.set(null);
    this.leaveSetup
      .save({
        enableLeave: setup.enableLeave,
        leaveStartDate: setup.leaveStartDate,
        sendEmailNotifications: setup.sendEmailNotifications,
        sendSmsNotifications: setup.sendSmsNotifications,
        approvalReminderAfterDays: setup.approvalReminderAfterDays,
        approvalReminderRepeatDays: setup.approvalReminderRepeatDays,
        escalationDurationDays: setup.escalationDurationDays,
        notificationForfeitLeaveDays: setup.notificationForfeitLeaveDays,
        priorFinancialYearProcessingMonths: setup.priorFinancialYearProcessingMonths,
        allowPermissionMaintenance: setup.allowPermissionMaintenance,
        masterApproverPositionId: this.masterApproverId(),
      })
      .subscribe({
        next: (saved) => {
          this.showSaved(saved);
          this.saving.set(false);
          this.snackBar.open('Leave Master Approver saved.', 'Close', { duration: 3000 });
        },
        error: (error: HttpErrorResponse) => {
          this.saving.set(false);
          const errors = (error.status === 400 ? error.error?.errors : null) as Record<string, string[]> | null;
          const own = errors?.['masterApproverPositionId'];
          if (own?.length) {
            this.fieldError.set(own[0]);
          } else if (errors) {
            this.saveError.set(Object.values(errors).flat().join(' '));
          } else {
            this.saveError.set('The Leave Master Approver could not be saved. Please try again.');
          }
        },
      });
  }

  protected toggleHistory(): void {
    if (this.history()) {
      this.history.set(null);
      return;
    }
    this.leaveSetup.masterApproverHistory().subscribe({
      next: (entries) => this.history.set(entries),
      error: () => this.history.set([]),
    });
  }

  private showSaved(setup: LeaveSetup): void {
    this.setup.set(setup);
    this.masterApproverId.set(setup.masterApproverPositionId);
    this.fieldError.set(null);
    this.saveError.set(null);
    this.history.set(null);
  }
}
