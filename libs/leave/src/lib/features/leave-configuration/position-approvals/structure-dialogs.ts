import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { Subject, debounceTime, switchMap } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { ActingEmployeeOption, PositionOption } from './position-approvals.models';
import { PositionApprovalsService } from './position-approvals.service';
import { PositionPicker } from './position-picker';

/** Earliest date a change may take effect: today (no backdating) and not before `notBefore`. */
function minimum(today: string, notBefore?: string | null): Date {
  return fromIsoDate(notBefore && notBefore > today ? notBefore : today);
}

// ---- Reporting line -----------------------------------------------------------------------------------------------

/**
 * Add Position: choose a position that reports to this one. Reporting lines are maintained only from the superior's
 * page (a position's own Reports To section is view only), and a position that already reports elsewhere is refused.
 */
export interface ReportingLineDialogData {
  positionName: string;
  options: PositionOption[];
  excludeIds: number[];
  today: string;
}

export interface ReportingLineDialogResult {
  positionId: number;
  effectiveDate: string;
}

@Component({
  selector: 'app-reporting-line-dialog',
  imports: [FormsModule, MatDatepickerModule, MatDialogModule, MatIconModule, PositionPicker],
  template: `
    <div class="dialog">
      <h2 class="title"><mat-icon>account_tree</mat-icon>Add a position reporting here</h2>
      <p class="message">
        Choose a position that reports to <strong>{{ data.positionName }}</strong> from the effective date. A position
        that already reports to another position cannot be added: end or delete its reporting line on that position's
        page first.
      </p>

      <div class="form-group">
        <label for="linePosition">Position <span class="required">*</span></label>
        <app-position-picker
          inputId="linePosition"
          [options]="data.options"
          [excludeIds]="data.excludeIds"
          [selectedId]="positionId()"
          (picked)="pick($event?.id ?? null)"
        />
      </div>

      <div class="form-group">
        <label for="effectiveDate">Effective date <span class="required">*</span></label>
        <div class="date-field">
          <input
            id="effectiveDate"
            class="form-control"
            [matDatepicker]="picker"
            [min]="minDate"
            [(ngModel)]="effectiveDate"
            placeholder="dd/mm/yyyy"
            autocomplete="off"
          />
          <mat-datepicker-toggle [for]="picker" />
          <mat-datepicker #picker />
        </div>
        <span class="form-hint">Today or later; changes cannot be backdated.</span>
      </div>

      @if (error()) {
        <span class="form-error" role="alert">{{ error() }}</span>
      }
      <div class="actions">
        <button class="btn" type="button" (click)="ref.close()">Cancel</button>
        <button class="btn btn-primary" type="button" (click)="confirm()"><mat-icon>save</mat-icon>Save</button>
      </div>
    </div>
  `,
  styleUrl: './structure-dialogs.scss',
})
export class ReportingLineDialog {
  protected readonly data = inject<ReportingLineDialogData>(MAT_DIALOG_DATA);
  protected readonly ref = inject<MatDialogRef<ReportingLineDialog, ReportingLineDialogResult>>(MatDialogRef);

  protected readonly minDate = minimum(this.data.today);
  protected readonly positionId = signal<number | null>(null);
  protected readonly error = signal<string | null>(null);
  protected effectiveDate: Date | null = fromIsoDate(this.data.today);

  protected pick(id: number | null): void {
    this.positionId.set(id);
    this.error.set(null);
  }

  /**
   * Whether the position already reports elsewhere is checked by the server, as at the chosen effective date (a line
   * that ends before it does not block), so the refusal is never based on stale or today-only data.
   */
  protected confirm(): void {
    const positionId = this.positionId();
    if (positionId === null) {
      this.error.set('Choose a position.');
      return;
    }
    if (!this.effectiveDate || this.effectiveDate < this.minDate) {
      this.error.set('Enter an effective date of today or later.');
      return;
    }
    this.ref.close({ positionId, effectiveDate: toIsoDate(this.effectiveDate) });
  }
}

// ---- Acting appointment -------------------------------------------------------------------------------------------

export interface ActingDialogData {
  positionName: string;
  today: string;
}

export interface ActingDialogResult {
  employeeId: number;
  startDate: string;
  endDate: string | null;
}

@Component({
  selector: 'app-acting-dialog',
  imports: [FormsModule, MatDatepickerModule, MatDialogModule, MatIconModule],
  template: `
    <div class="dialog">
      <h2 class="title"><mat-icon>badge</mat-icon>Add acting appointment</h2>
      <p class="message">
        While the appointment is active, the acting employee holds the Leave approval authority of
        <strong>{{ data.positionName }}</strong> instead of its permanent incumbent. Acting appointments of a position
        may not overlap.
      </p>

      <div class="form-group">
        <label for="actingEmployee">Acting employee <span class="required">*</span></label>
        @if (employee(); as chosen) {
          <div class="picked">
            <span>{{ chosen.name }} ({{ chosen.empCode ?? chosen.id }})</span>
            <button type="button" class="action-btn" aria-label="Change employee" (click)="employee.set(null)">
              <mat-icon>close</mat-icon>
            </button>
          </div>
        } @else {
          <input
            id="actingEmployee"
            class="form-control"
            type="search"
            placeholder="Search by name, employee code or ID"
            autocomplete="off"
            (input)="searches.next($any($event.target).value)"
          />
          @if (options().length) {
            <ul class="options" role="listbox" aria-label="Matching employees">
              @for (option of options(); track option.id) {
                <li>
                  <button type="button" role="option" (click)="employee.set(option)">
                    {{ option.name }} ({{ option.empCode ?? option.id }})
                  </button>
                </li>
              }
            </ul>
          }
        }
      </div>

      <div class="form-group">
        <label for="actingStart">Start date <span class="required">*</span></label>
        <div class="date-field">
          <input id="actingStart" class="form-control" [matDatepicker]="start" [min]="minDate" [(ngModel)]="startDate" placeholder="dd/mm/yyyy" autocomplete="off" />
          <mat-datepicker-toggle [for]="start" />
          <mat-datepicker #start />
        </div>
      </div>
      <div class="form-group">
        <label for="actingEnd">End date</label>
        <div class="date-field">
          <input id="actingEnd" class="form-control" [matDatepicker]="end" [min]="startDate ?? minDate" [(ngModel)]="endDate" placeholder="dd/mm/yyyy" autocomplete="off" />
          <mat-datepicker-toggle [for]="end" />
          <mat-datepicker #end />
        </div>
        <span class="form-hint">Leave blank for an open-ended appointment.</span>
      </div>

      @if (error()) {
        <span class="form-error" role="alert">{{ error() }}</span>
      }
      <div class="actions">
        <button class="btn" type="button" (click)="ref.close()">Cancel</button>
        <button class="btn btn-primary" type="button" (click)="confirm()"><mat-icon>save</mat-icon>Save</button>
      </div>
    </div>
  `,
  styleUrl: './structure-dialogs.scss',
})
export class ActingDialog {
  protected readonly data = inject<ActingDialogData>(MAT_DIALOG_DATA);
  protected readonly ref = inject<MatDialogRef<ActingDialog, ActingDialogResult>>(MatDialogRef);
  private readonly service = inject(PositionApprovalsService);

  protected readonly minDate = minimum(this.data.today);
  protected readonly searches = new Subject<string>();
  protected readonly options = signal<ActingEmployeeOption[]>([]);
  protected readonly employee = signal<ActingEmployeeOption | null>(null);
  protected readonly error = signal<string | null>(null);
  protected startDate: Date | null = fromIsoDate(this.data.today);
  protected endDate: Date | null = null;

  constructor() {
    this.searches
      .pipe(
        debounceTime(250),
        switchMap((text) => this.service.searchEmployees(text.trim())),
        takeUntilDestroyed(),
      )
      .subscribe({ next: (options) => this.options.set(options), error: () => this.options.set([]) });
  }

  protected confirm(): void {
    const employee = this.employee();
    if (!employee) {
      this.error.set('Choose the acting employee.');
      return;
    }
    if (!this.startDate || this.startDate < this.minDate) {
      this.error.set('Enter a start date of today or later.');
      return;
    }
    if (this.endDate && this.endDate < this.startDate) {
      this.error.set('The end date cannot be before the start date.');
      return;
    }
    this.ref.close({
      employeeId: employee.id,
      startDate: toIsoDate(this.startDate),
      endDate: this.endDate ? toIsoDate(this.endDate) : null,
    });
  }
}

// ---- End date -----------------------------------------------------------------------------------------------------

export interface EndDateDialogData {
  title: string;
  subject: string;
  startDate: string;
  currentEnd: string | null;
  today: string;
}

/** Closes with the new end date (ISO, or null for open-ended), or undefined when cancelled. */
@Component({
  selector: 'app-end-date-dialog',
  imports: [FormsModule, MatCheckboxModule, MatDatepickerModule, MatDialogModule, MatIconModule],
  template: `
    <div class="dialog">
      <h2 class="title"><mat-icon>event_busy</mat-icon>{{ data.title }}</h2>
      <p class="message">
        {{ data.subject }}. The record is kept as history; only its end date changes. The end date cannot be before
        today.
      </p>
      <mat-checkbox [(ngModel)]="openEnded" color="primary">No end date (open-ended)</mat-checkbox>
      @if (!openEnded) {
        <div class="form-group">
          <label for="endDate">Last day <span class="required">*</span></label>
          <div class="date-field">
            <input id="endDate" class="form-control" [matDatepicker]="picker" [min]="minDate" [(ngModel)]="endDate" placeholder="dd/mm/yyyy" autocomplete="off" />
            <mat-datepicker-toggle [for]="picker" />
            <mat-datepicker #picker />
          </div>
        </div>
      }
      @if (error()) {
        <span class="form-error" role="alert">{{ error() }}</span>
      }
      <div class="actions">
        <button class="btn" type="button" (click)="ref.close()">Cancel</button>
        <button class="btn btn-primary" type="button" (click)="confirm()"><mat-icon>save</mat-icon>Save</button>
      </div>
    </div>
  `,
  styleUrl: './structure-dialogs.scss',
})
export class EndDateDialog {
  protected readonly data = inject<EndDateDialogData>(MAT_DIALOG_DATA);
  protected readonly ref = inject<MatDialogRef<EndDateDialog, { endDate: string | null }>>(MatDialogRef);

  protected readonly minDate = minimum(this.data.today, this.data.startDate);
  protected readonly error = signal<string | null>(null);
  protected openEnded = false;
  protected endDate: Date | null = this.data.currentEnd ? fromIsoDate(this.data.currentEnd) : this.minDate;

  protected confirm(): void {
    if (this.openEnded) {
      this.ref.close({ endDate: null });
      return;
    }
    if (!this.endDate || this.endDate < this.minDate) {
      this.error.set('Enter a last day of today or later, not before the start date.');
      return;
    }
    this.ref.close({ endDate: toIsoDate(this.endDate) });
  }
}
