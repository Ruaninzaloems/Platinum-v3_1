import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatRadioModule } from '@angular/material/radio';

import type {
  ExtraImpactItem,
  ExtraResolution,
  ExtrasConfirmation,
  ExtrasImpact,
} from './extras-impact';

export interface ExtrasImpactDialogData {
  impact: ExtrasImpact;
  /** The server's explanation (first preview, changed preview or what is still missing). */
  message: string | null;
}

const OUTCOME: Record<string, string> = {
  StaysActive: 'Stays active',
  Superseded: 'Superseded: provided by',
  Reinstated: 'Reinstated',
  Cancelled: 'Cancelled',
};

/** Shows what a save does to additional Leave Types and collects Reinstate/Cancel for lost scheme coverage. */
@Component({
  selector: 'app-extras-impact-dialog',
  imports: [FormsModule, MatDialogModule, MatIconModule, MatRadioModule],
  template: `
    <div class="impact-dialog">
      <h2 class="title"><mat-icon>call_split</mat-icon>Additional Leave Types affected</h2>
      @if (data.message) {
        <p class="message">{{ data.message }}</p>
      }
      <div class="data-grid">
        <table>
          <thead>
            <tr>
              @if (manyEmployees) {
                <th>Employee</th>
              }
              <th>Leave Type</th>
              <th>Period</th>
              <th>Outcome</th>
            </tr>
          </thead>
          <tbody>
            @for (item of data.impact.items; track $index) {
              <tr [class.lost]="item.kind === 'CoverageLost'">
                @if (manyEmployees) {
                  <td>{{ item.employeeName }}</td>
                }
                <td>{{ item.leaveType }}</td>
                <td class="nowrap">{{ period(item) }}</td>
                <td>
                  @if (item.kind === 'CoverageLost') {
                    <span class="lost-text">No longer provided by the scheme. Choose:</span>
                    @if (isFirstLost(item)) {
                      <mat-radio-group
                        class="choice"
                        [attr.aria-label]="'Resolution for ' + item.leaveType"
                        [ngModel]="choices()[item.extraId!]"
                        (ngModelChange)="choose(item.extraId!, $event)"
                      >
                        <mat-radio-button value="Reinstate"
                          >Reinstate (additional Leave Type applies again)</mat-radio-button
                        >
                        <mat-radio-button value="Cancel"
                          >Cancel (entitlement ends)</mat-radio-button
                        >
                      </mat-radio-group>
                    } @else {
                      <span class="lost-text">(same choice as above)</span>
                    }
                  } @else {
                    {{ outcome[item.kind] }} {{ item.kind === 'Superseded' ? item.providedBy : '' }}
                  }
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <div class="form-group">
        <label for="impactReason"
          >Reason
          @if (data.impact.requiresResolution) {
            <span class="required">*</span>
          }
        </label>
        <textarea
          id="impactReason"
          class="form-control"
          rows="2"
          maxlength="500"
          [(ngModel)]="reason"
          [class.error]="!!error()"
        ></textarea>
        @if (error(); as message) {
          <span class="form-error">{{ message }}</span>
        } @else {
          <span class="form-hint"
            >Recorded in the history of every affected additional Leave Type.</span
          >
        }
      </div>
      <div class="actions">
        <button class="btn" type="button" (click)="ref.close()">Back</button>
        <button class="btn btn-primary" type="button" (click)="confirm()">
          <mat-icon>check</mat-icon>Confirm and save
        </button>
      </div>
    </div>
  `,
  styles: `
    .impact-dialog {
      padding: 20px 22px 18px;
    }
    .title {
      display: flex;
      align-items: center;
      gap: 8px;
      margin: 0 0 8px;
      font-size: 15px;
      font-weight: 700;
    }
    .message {
      margin: 0 0 12px;
      font-size: 13px;
      color: #475569;
    }
    .data-grid {
      margin-bottom: 14px;
      max-height: 320px;
      overflow: auto;
    }
    tr.lost td {
      background: #fffbeb;
    }
    .lost-text {
      display: block;
      color: #92400e;
      font-size: 12px;
    }
    .choice {
      display: flex;
      flex-direction: column;
    }
    .nowrap {
      white-space: nowrap;
    }
    .actions {
      display: flex;
      justify-content: flex-end;
      gap: 8px;
      margin-top: 14px;
    }
  `,
})
export class ExtrasImpactDialog {
  protected readonly data = inject<ExtrasImpactDialogData>(MAT_DIALOG_DATA);
  protected readonly ref =
    inject<MatDialogRef<ExtrasImpactDialog, ExtrasConfirmation>>(MatDialogRef);

  protected readonly outcome = OUTCOME;
  protected readonly manyEmployees =
    new Set(this.data.impact.items.map((i) => i.employeeId)).size > 1;
  protected readonly choices = signal<Record<number, ExtraResolution>>({});
  protected readonly error = signal<string | null>(null);
  protected reason = '';

  private readonly lostIds = computed(() => [
    ...new Set(
      this.data.impact.items
        .filter((i) => i.kind === 'CoverageLost' && i.extraId !== null)
        .map((i) => i.extraId!),
    ),
  ]);

  protected isFirstLost(item: ExtraImpactItem): boolean {
    return (
      this.data.impact.items.find(
        (i) => i.kind === 'CoverageLost' && i.extraId === item.extraId,
      ) === item
    );
  }

  protected choose(extraId: number, action: ExtraResolution): void {
    this.choices.update((current) => ({ ...current, [extraId]: action }));
  }

  protected period(item: ExtraImpactItem): string {
    const date = (iso: string) => iso.split('-').reverse().join('/');
    return item.endDate.startsWith('9999')
      ? `from ${date(item.startDate)}`
      : `${date(item.startDate)} – ${date(item.endDate)}`;
  }

  protected confirm(): void {
    const choices = this.choices();
    const reason = this.reason.trim();
    if (this.lostIds().some((id) => !choices[id])) {
      this.error.set(
        'Choose Reinstate or Cancel for every Leave Type the scheme no longer provides.',
      );
      return;
    }
    if (this.data.impact.requiresResolution && !reason) {
      this.error.set('A reason is required when resolving lost scheme coverage.');
      return;
    }
    this.ref.close({
      token: this.data.impact.token,
      resolutions: this.lostIds().map((extraId) => ({ extraId, action: choices[extraId] })),
      changeReason: reason || null,
    });
  }
}
