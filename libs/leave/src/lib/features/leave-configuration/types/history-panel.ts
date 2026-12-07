import { DatePipe } from '@angular/common';
import { Component, input, output } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';

import { HistoryFieldChange } from './leave-types.models';

/** One recorded change as the panel shows it (Leave Type, rule and scheme history all fit this shape). */
export interface HistoryRow {
  /** Unique key when ids from several history tables are merged; otherwise `id` is used. */
  key?: string;
  id?: number;
  changeType: string;
  effectiveDate: string;
  /** Null when no user made the change (a Public Holiday baseline). */
  changedBy: number | null;
  changedByName: string | null;
  changedDate: string;
  deductionPriority?: number | null;
  ruleDescription?: string | null;
  subject?: string | null;
  /** Overrides the Changed By text (e.g. a baseline observed by V2, which no user made). */
  changedByLabel?: string | null;
  /** Explanation shown under the change type (e.g. what a baseline means). */
  note?: string | null;
  changes: HistoryFieldChange[];
}

/**
 * Inline history grid (V3 "History" panels): one row per changed field, grouped per change with its effective date,
 * change type, user and timestamp; most recent change first.
 */
@Component({
  selector: 'app-history-panel',
  imports: [DatePipe, MatIconModule, MatProgressSpinnerModule],
  template: `
    <section class="history-panel" [attr.aria-label]="title()">
      <header class="history-header">
        <mat-icon>history</mat-icon>
        <h3>{{ title() }}</h3>
        <span class="spacer"></span>
        <button class="btn btn-sm" type="button" (click)="closed.emit()">
          <mat-icon>expand_less</mat-icon>Hide
        </button>
      </header>

      @if (loading()) {
        <div class="history-loading">
          <mat-spinner diameter="24" aria-label="Loading history" />
        </div>
      } @else if (failed()) {
        <p class="history-empty">The history could not be loaded.</p>
      } @else if (entries().length === 0) {
        <p class="history-empty">No changes have been recorded yet.</p>
      } @else {
        <div class="history-scroll">
          <table class="history-table">
            <thead>
              <tr>
                <th>Effective Date</th>
                <th>Change</th>
                @if (showRule()) {
                  <th>Deduction Priority</th>
                }
                @if (subjectHeader(); as header) {
                  <th>{{ header }}</th>
                }
                <th>Field</th>
                <th>Previous Value</th>
                <th>New Value</th>
                <th>Changed By</th>
                <th>Changed On</th>
              </tr>
            </thead>
            <tbody>
              @for (entry of entries(); track entry.key ?? entry.id) {
                @for (change of rowsOf(entry); track $index; let first = $first) {
                  <tr [class.group-start]="first">
                    @if (first) {
                      <td [attr.rowspan]="rowsOf(entry).length">
                        {{ entry.effectiveDate | date: 'dd/MM/yyyy' }}
                      </td>
                      <td [attr.rowspan]="rowsOf(entry).length">
                        <span class="status-badge" [class]="badgeClass(entry)">{{
                          entry.changeType
                        }}</span>
                        @if (entry.note) {
                          <div class="cell-note">{{ entry.note }}</div>
                        }
                      </td>
                      @if (showRule()) {
                        <td [attr.rowspan]="rowsOf(entry).length">
                          <span class="cell-strong">{{ entry.deductionPriority }}</span>
                          <div class="cell-sub">{{ entry.ruleDescription }}</div>
                        </td>
                      }
                      @if (subjectHeader()) {
                        <td [attr.rowspan]="rowsOf(entry).length">
                          @if (entry.subject) {
                            <span class="cell-strong">{{ entry.subject }}</span>
                          } @else {
                            <span class="cell-sub">Scheme details</span>
                          }
                        </td>
                      }
                    }
                    <td class="field">{{ change.field }}</td>
                    <td class="previous">{{ change.previousValue ?? '—' }}</td>
                    <td class="new">{{ change.newValue ?? '—' }}</td>
                    @if (first) {
                      <td [attr.rowspan]="rowsOf(entry).length">
                        {{ changedBy(entry) }}
                      </td>
                      <td [attr.rowspan]="rowsOf(entry).length">
                        {{ entry.changedDate | date: 'dd/MM/yyyy HH:mm:ss' }}
                      </td>
                    }
                  </tr>
                }
              }
            </tbody>
          </table>
        </div>
      }
    </section>
  `,
  styles: `
    .history-panel {
      margin-top: 16px;
      border: 1px solid #e2e8f0;
      border-radius: 10px;
      background: #fbfcfe;
      overflow: hidden;
    }
    .history-header {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 10px 14px;
      border-bottom: 1px solid #e2e8f0;
      background: #f8fafc;
      color: #475569;
    }
    .history-header h3 {
      margin: 0;
      font-size: 13px;
      font-weight: 700;
      color: #1e293b;
    }
    .history-loading,
    .history-empty {
      display: flex;
      justify-content: center;
      padding: 18px;
      margin: 0;
      font-size: 13px;
      color: #64748b;
    }
    .history-scroll {
      overflow-x: auto;
      max-height: 420px;
    }
    .history-table {
      width: 100%;
      border-collapse: collapse;
      font-size: 12px;
    }
    .history-table th {
      position: sticky;
      top: 0;
      padding: 8px 12px;
      text-align: left;
      font-size: 11px;
      font-weight: 600;
      color: #64748b;
      text-transform: uppercase;
      letter-spacing: 0.5px;
      background: #f8fafc;
      border-bottom: 2px solid #e2e8f0;
      white-space: nowrap;
    }
    .history-table td {
      padding: 6px 12px;
      border-bottom: 1px solid #f1f5f9;
      color: #1e293b;
      vertical-align: top;
    }
    .history-table tr.group-start td {
      border-top: 1px solid #e2e8f0;
    }
    .history-table .field {
      font-weight: 500;
      white-space: nowrap;
    }
    .history-table .previous {
      color: #94a3b8;
    }
    .history-table .new {
      color: #0f2b46;
      font-weight: 500;
    }
    .cell-strong {
      font-weight: 600;
    }
    .cell-sub {
      font-size: 11px;
      color: #94a3b8;
    }
    .cell-note {
      margin-top: 6px;
      max-width: 280px;
      font-size: 11px;
      line-height: 1.4;
      color: #64748b;
    }
  `,
})
export class HistoryPanel {
  readonly title = input.required<string>();
  readonly entries = input<HistoryRow[]>([]);
  readonly loading = input(false);
  readonly failed = input(false);
  /** Adds the deduction-priority column (rule history). */
  readonly showRule = input(false);
  /** Adds a column with this header showing each entry's subject (e.g. the Leave Type on a scheme). */
  readonly subjectHeader = input<string | null>(null);
  readonly closed = output<void>();

  /** A change with no field rows still gets one row so it is visible. */
  protected rowsOf(
    entry: HistoryRow,
  ): { field: string; previousValue: string | null; newValue: string | null }[] {
    return entry.changes.length
      ? entry.changes
      : [{ field: 'No field changes', previousValue: null, newValue: null }];
  }

  protected changedBy(entry: HistoryRow): string {
    return entry.changedByLabel ?? entry.changedByName ?? `User ${entry.changedBy}`;
  }

  protected badgeClass(entry: HistoryRow): string {
    switch (entry.changeType) {
      case 'Created':
      case 'Added':
      case 'Enabled':
        return 'status-active';
      case 'Deleted':
      case 'Removed':
      case 'Ended':
      case 'Disabled':
        return 'status-rejected';
      case 'Migrated':
      case 'Baseline':
        return 'status-locked';
      default:
        return 'status-submitted';
    }
  }
}
