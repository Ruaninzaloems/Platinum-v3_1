import { Component, computed, input } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';

import {
  EmployeeLeaveItem,
  EmployeeLeaveState,
  ExtraRow,
  SchemeLeaveType,
  formatIsoDate,
} from './employee-schemes.models';

const ENTITLEMENT: Record<EmployeeLeaveState, { label: string; tone: string }> = {
  Assigned: { label: 'Entitled', tone: 'ok' },
  NotEntitled: { label: 'Not entitled', tone: 'muted' },
  NotConfigured: { label: 'Not configured', tone: 'warn' },
  RequiresReview: { label: 'Requires review', tone: 'bad' },
};

const HEX_COLOUR = /^#[0-9a-f]{3,8}$/i;
const FALLBACK_COLOUR = '#64748b';

/**
 * The employee's current V2 leave position: scheme, entitlement and the scheme's Leave Types (with their
 * classification colour). Actions are projected into the header with the `cardAction` attribute.
 */
@Component({
  selector: 'app-scheme-assignment-card',
  imports: [MatIconModule],
  template: `
    @let e = employee();
    @let current = e.currentAssignment;
    <section class="card">
      <div class="head">
        <h3>Leave Scheme Assignment</h3>
        <ng-content select="[cardAction]" />
      </div>
      <div class="grid">
        <div>
          <span class="label">Leave Scheme</span>
          <span class="value">
            @if (current?.assignmentType === 'Scheme') {
              {{ current!.leaveScheme ?? 'Scheme ' + current!.leaveSchemeId }}
            } @else {
              —
            }
          </span>
          @if (current) {
            <span class="period">{{ period(current.startDate, current.endDate) }}</span>
          } @else if (e.nextAssignmentStart) {
            <span class="period">Next assignment from {{ date(e.nextAssignmentStart) }}</span>
          }
        </div>
        <div>
          <span class="label">V2 Leave Entitlement</span>
          <span class="pill" [class]="'pill ' + entitlement[e.state].tone">
            {{ entitlement[e.state].label }}
            @if (e.paused) {
              · Paused (V2)
            }
          </span>
          @if (current?.assignmentType === 'NotEntitled' && current!.reason) {
            <span class="period">Reason: {{ current!.reason }}</span>
          }
        </div>
      </div>

      @if (current?.assignmentType === 'Scheme') {
        <span class="label">Leave Types in Scheme</span>
        @if (leaveTypes().length) {
          <div class="chips">
            @for (type of leaveTypes(); track type.leaveTypeId) {
              <span
                class="chip"
                [class.na]="!type.appliesToEmployee"
                [style.--c]="colour(type)"
                [title]="
                  type.appliesToEmployee
                    ? type.description
                    : 'Not applicable: limited to another gender'
                "
                ><i></i>{{ type.description }}
                @if (type.abbreviation) {
                  <small>({{ type.abbreviation }})</small>
                }
              </span>
            }
          </div>
        } @else {
          <span class="period">The scheme has no Leave Types on this date.</span>
        }
      }

      @if (currentExtras().length) {
        <span class="label extras-label">Additional Leave Types</span>
        <div class="chips">
          @for (extra of currentExtras(); track extra.id) {
            <span class="chip extra" [style.--c]="colour(extra)" [title]="extra.reason"
              ><i></i>+ {{ extra.leaveType }}
              @if (extra.abbreviation) {
                <small>({{ extra.abbreviation }})</small>
              }
            </span>
          }
        </div>
      }

      <p class="context"><span class="label">Rotation pattern</span>{{ e.shift ?? '—' }}</p>

      @if (e.reasons.length || e.paused || e.notes.length) {
        <div class="issues">
          @for (reason of e.reasons; track $index) {
            <div><mat-icon>report_problem</mat-icon>{{ reason.message }}</div>
          }
          @if (e.paused) {
            <div>
              <mat-icon>pause_circle</mat-icon>V2 eligibility is blocked: new V2 leave requests and
              accruals are paused until the scheme is resolved. This does not stop legacy EMS
              processing.
            </div>
          }
          @for (note of e.notes; track $index) {
            <div class="note">{{ note }}</div>
          }
        </div>
      }
    </section>
  `,
  styles: `
    .card {
      margin-bottom: 16px;
      padding: 18px 22px;
      border: 1px solid #e2e8f0;
      border-left: 3px solid #3b82f6;
      border-radius: 12px;
      background: #fff;
    }
    .head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
      margin-bottom: 14px;
    }
    h3 {
      margin: 0;
      font-size: 13px;
      font-weight: 700;
      letter-spacing: 0.6px;
      text-transform: uppercase;
      color: var(--platinum-text);
    }
    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
      gap: 14px 32px;
      margin-bottom: 14px;
    }
    .grid > div {
      display: flex;
      flex-direction: column;
      gap: 4px;
    }
    .label {
      display: block;
      margin-bottom: 6px;
      font-size: 11px;
      font-weight: 600;
      letter-spacing: 0.4px;
      text-transform: uppercase;
      color: var(--platinum-text-secondary);
    }
    .grid .label {
      margin: 0;
    }
    .value {
      font-size: 13px;
      font-weight: 600;
      color: var(--platinum-text);
    }
    .period {
      font-size: 12px;
      color: var(--platinum-text-secondary);
    }
    .pill {
      padding: 4px 10px;
      border-radius: 999px;
      font-size: 11px;
      font-weight: 700;
      letter-spacing: 0.4px;
      text-transform: uppercase;
    }
    .ok {
      background: #ecfdf5;
      color: #065f46;
    }
    .muted {
      background: #f1f5f9;
      color: #475569;
    }
    .warn {
      background: #fffbeb;
      color: #92400e;
    }
    .bad {
      background: #fef2f2;
      color: #b91c1c;
    }
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 8px;
    }
    .chip {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      padding: 4px 12px;
      border: 1px solid color-mix(in srgb, var(--c) 45%, #fff);
      border-radius: 999px;
      background: color-mix(in srgb, var(--c) 10%, #fff);
      /* Half black, so light Leave Type colours stay readable; the dot and tint keep the configured colour. */
      color: color-mix(in srgb, var(--c) 50%, #000);
      font-size: 12px;
      font-weight: 500;
    }
    .chip i {
      width: 7px;
      height: 7px;
      border-radius: 50%;
      background: var(--c);
    }
    .chip small {
      opacity: 0.75;
    }
    .chip.extra {
      border-style: dashed;
    }
    .extras-label {
      margin-top: 12px;
    }
    .chip.na {
      opacity: 0.5;
      text-decoration: line-through;
    }
    .context {
      margin: 14px 0 0;
      font-size: 13px;
      color: var(--platinum-text);
    }
    .issues {
      margin-top: 12px;
      font-size: 13px;
      color: #b45309;
    }
    .issues div {
      display: flex;
      gap: 6px;
      margin-bottom: 6px;
    }
    .issues mat-icon {
      flex: none;
      font-size: 18px;
      width: 18px;
      height: 18px;
    }
    .issues .note {
      color: var(--platinum-text-secondary);
    }
  `,
})
export class SchemeAssignmentCard {
  readonly employee = input.required<EmployeeLeaveItem>();
  readonly leaveTypes = input<SchemeLeaveType[]>([]);
  readonly extras = input<ExtraRow[]>([]);

  /** Active additional Leave Types on the evaluation date. */
  protected readonly currentExtras = computed(() =>
    this.extras().filter((extra) => extra.isCurrent),
  );

  protected readonly entitlement = ENTITLEMENT;

  protected colour(type: { color: string | null }): string {
    return type.color && HEX_COLOUR.test(type.color) ? type.color : FALLBACK_COLOUR;
  }

  protected date(iso: string): string {
    return formatIsoDate(iso);
  }

  protected period(start: string, end: string | null): string {
    return end ? `${formatIsoDate(start)} – ${formatIsoDate(end)}` : `From ${formatIsoDate(start)}`;
  }
}
