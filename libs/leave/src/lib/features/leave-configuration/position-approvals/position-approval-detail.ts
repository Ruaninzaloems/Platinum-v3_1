import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Observable, filter, map } from 'rxjs';

import { confirmAction } from '../../../shared/confirm-dialog';
import { showMessage } from '../../../shared/error-popup';
import {
  ActingAppointment,
  PositionApprovalDetail,
  PositionOption,
  ReportingLine,
  errorMessage,
} from './position-approvals.models';
import { ChangeResult, PositionApprovalsService } from './position-approvals.service';
import {
  ActingDialog,
  ActingDialogData,
  ActingDialogResult,
  EndDateDialog,
  EndDateDialogData,
  ReportingLineDialog,
  ReportingLineDialogData,
  ReportingLineDialogResult,
} from './structure-dialogs';

/**
 * One position: its Leave approval roles, the reporting lines to and from it, its acting appointments (the last two
 * shared with other applications), its configuration exceptions and the history of changes made in Leave.
 */
@Component({
  selector: 'app-position-approval-detail',
  imports: [DatePipe, NgTemplateOutlet, MatCheckboxModule, MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './position-approval-detail.html',
  styleUrl: './position-approvals.scss',
})
export class PositionApprovalDetailPage {
  private readonly service = inject(PositionApprovalsService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);

  protected readonly positionId = signal(0);
  protected readonly detail = signal<PositionApprovalDetail | null>(null);
  protected readonly options = signal<PositionOption[]>([]);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly isRecommender = signal(false);
  protected readonly isApprover = signal(false);
  protected readonly showHistory = signal(false);

  protected readonly rolesChanged = computed(() => {
    const roles = this.detail()?.roles;
    return !!roles && (roles.isRecommender !== this.isRecommender() || roles.isApprover !== this.isApprover());
  });

  constructor() {
    inject(ActivatedRoute)
      .paramMap.pipe(takeUntilDestroyed())
      .subscribe((params) => {
        // The component is reused when a link opens another position.
        this.positionId.set(Number(params.get('id')));
        this.load();
      });
    this.service.overview().subscribe({
      next: (overview) =>
        this.options.set(
          overview.positions.map((p) => ({
            id: p.id,
            description: p.description,
            detail: [p.code, p.department, p.holder.employeeName].filter((part) => !!part).join(' · ') || null,          })),
        ),
      error: () => this.options.set([]),
    });
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.service.get(this.positionId()).subscribe({
      next: (detail) => this.show(detail),
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected saveRoles(): void {
    const roles = this.detail()?.roles;
    if (!roles) {
      return;
    }
    this.run(this.service.saveRoles(this.positionId(), roles.version, this.isRecommender(), this.isApprover()), 'Leave roles saved.');
  }

  protected discardRoles(): void {
    const roles = this.detail()?.roles;
    this.isRecommender.set(roles?.isRecommender ?? false);
    this.isApprover.set(roles?.isApprover ?? false);
  }

  /**
   * Reporting lines are maintained only here, from the superior (a position's own Reports To section is view only).
   * Never moves a position that already reports elsewhere: the server refuses it with the reason.
   */
  protected addSubordinate(): void {
    const detail = this.detail();
    if (!detail) {
      return;
    }
    this.openLineDialog({
      positionName: detail.position.description,
      options: this.options(),
      excludeIds: [detail.position.id],
      today: detail.today,
    }).subscribe((result) =>
      this.run(this.service.addSubordinate(detail.position.id, result.positionId, result.effectiveDate), 'Reporting line saved.'),
    );
  }

  protected endLine(line: ReportingLine): void {
    const detail = this.detail()!;
    this.openEndDialog({
      title: 'End reporting line',
      subject: `${line.subordinate} reports to ${line.superior} from ${dmy(line.startDate)}`,
      startDate: line.startDate,
      currentEnd: line.endDate,
      today: detail.today,
    }).subscribe((endDate) => this.run(this.service.endLine(line, endDate), 'Reporting line saved.'));
  }

  protected deleteLine(line: ReportingLine): void {
    confirmAction(this.dialog, {
      title: 'Delete reporting line',
      message: `${line.subordinate} will no longer report to ${line.superior} from ${dmy(line.startDate)}. The line has not taken effect before today, so it is removed; the deletion is recorded in the history.`,
      confirmLabel: 'Delete',
      danger: true,
    })
      .pipe(filter((confirmed) => confirmed))
      .subscribe(() => this.run(this.service.deleteLine(line), 'Reporting line deleted.'));
  }

  protected addActing(): void {
    const detail = this.detail()!;
    this.dialog
      .open<ActingDialog, ActingDialogData, ActingDialogResult>(ActingDialog, {
        data: { positionName: detail.position.description, today: detail.today },
        autoFocus: 'first-tabbable',
      })
      .afterClosed()
      .pipe(filter((result): result is ActingDialogResult => !!result))
      .subscribe((result) =>
        this.run(this.service.addActing(detail.position.id, result.employeeId, result.startDate, result.endDate), 'Acting appointment saved.'),
      );
  }

  protected endActing(appointment: ActingAppointment): void {
    const detail = this.detail()!;
    this.openEndDialog({
      title: 'End acting appointment',
      subject: `${appointment.employeeName} acts in ${detail.position.description} from ${dmy(appointment.startDate)}`,
      startDate: appointment.startDate,
      currentEnd: appointment.endDate,
      today: detail.today,
    }).subscribe((endDate) => this.run(this.service.endActing(appointment, endDate), 'Acting appointment saved.'));
  }

  protected deleteActing(appointment: ActingAppointment): void {
    confirmAction(this.dialog, {
      title: 'Delete acting appointment',
      message: `${appointment.employeeName}'s acting appointment from ${dmy(appointment.startDate)} has not taken effect before today, so it is removed; the deletion is recorded in the history.`,
      confirmLabel: 'Delete',
      danger: true,
    })
      .pipe(filter((confirmed) => confirmed))
      .subscribe(() => this.run(this.service.deleteActing(appointment), 'Acting appointment deleted.'));
  }

  protected readonly dmy = dmy;

  protected roleText(value: boolean | null): string {
    return value === null ? '—' : value ? 'Yes' : 'No';
  }

  protected changeLabel(changeType: string): string {
    return changeType === 'EndDateChanged' ? 'End date changed' : changeType;
  }

  private openLineDialog(data: ReportingLineDialogData): Observable<ReportingLineDialogResult> {
    return this.dialog
      .open<ReportingLineDialog, ReportingLineDialogData, ReportingLineDialogResult>(ReportingLineDialog, {
        data,
        autoFocus: 'first-tabbable',
      })
      .afterClosed()
      .pipe(filter((result): result is ReportingLineDialogResult => !!result));
  }

  private openEndDialog(data: EndDateDialogData): Observable<string | null> {
    return this.dialog
      .open<EndDateDialog, EndDateDialogData, { endDate: string | null }>(EndDateDialog, { data })
      .afterClosed()
      .pipe(
        filter((result): result is { endDate: string | null } => !!result),
        map((result) => result.endDate),
      );
  }

  /**
   * Sends a change, then reloads the position. A refused change shows the server's message in a pop-up, so it is seen
   * wherever the user is working on the page (not in a banner at the top that may be scrolled out of view).
   */
  private run(request: Observable<ChangeResult>, done: string): void {
    this.saving.set(true);
    request.subscribe({
      next: () => {
        this.saving.set(false);
        this.snackBar.open(done, 'Close', { duration: 4000 });
        this.load();
      },
      error: (error: unknown) => {
        this.saving.set(false);
        showMessage(this.dialog, 'Not saved', errorMessage(error, 'The change could not be saved. Please try again.')).subscribe();
        this.load();
      },
    });
  }

  private show(detail: PositionApprovalDetail): void {
    this.detail.set(detail);
    this.isRecommender.set(detail.roles.isRecommender);
    this.isApprover.set(detail.roles.isApprover);
    this.loading.set(false);
  }
}

/** ISO yyyy-MM-dd as dd/MM/yyyy (no time-zone conversion). */
export function dmy(iso: string | null): string {
  return iso ? iso.split('-').reverse().join('/') : '';
}
