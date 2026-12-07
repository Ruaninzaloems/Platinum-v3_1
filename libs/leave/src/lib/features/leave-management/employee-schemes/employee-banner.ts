import { Component, computed, input } from '@angular/core';

import { EMPLOYMENT_LABELS, EmployeeLeaveItem, formatIsoDate } from './employee-schemes.models';

/** The employee header band: current Payroll_Employee values, read-only. */
@Component({
  selector: 'app-employee-banner',
  template: `
    @let e = employee();
    <header class="banner">
      <span class="avatar" aria-hidden="true">{{ initials() }}</span>
      <div class="identity">
        <h2>{{ e.fullName }}</h2>
        <span class="sub">{{ e.employeeType ?? 'Employee' }} · {{ e.employeeSubtype ?? '—' }}</span>
        <span class="chips">
          <span class="chip"
            >{{ e.employeeNumber }}
            @if (e.empCode) {
              | {{ e.empCode }}
            }
          </span>
          @if (e.gender) {
            <span class="chip">{{ e.gender }}</span>
          }
          @if (e.shiftRotation) {
            <span class="chip" [title]="'Rotation pattern: ' + (e.shift ?? '—')"
              >{{ e.shiftRotation }}
              @if (e.rotationWeek) {
                · {{ e.rotationWeek }}
              }
            </span>
          }
        </span>
      </div>
      <dl class="facts">
        <div>
          <dt>Condition of Service</dt>
          <dd>{{ e.conditionOfService ?? 'Not set' }}</dd>
        </div>
        <div>
          <dt>Start Date</dt>
          <dd>{{ date(e.joiningDate) }}</dd>
        </div>
        @if (e.endDate) {
          <div>
            <dt>End Date</dt>
            <dd>{{ date(e.endDate) }}</dd>
          </div>
        }
        <div>
          <dt>Communication</dt>
          <dd>{{ e.communicationMethods.length ? e.communicationMethods.join(', ') : 'None' }}</dd>
        </div>
        <div>
          <dt>Email Address</dt>
          <dd [class.missing]="!e.emailAddress">{{ e.emailAddress ?? 'Not captured' }}</dd>
        </div>
        <div>
          <dt>Cell Number</dt>
          <dd [class.missing]="!e.cellNumber">{{ e.cellNumber ?? 'Not captured' }}</dd>
        </div>
        <div>
          <dt>Status</dt>
          <dd>
            <span class="status" [class.inactive]="e.employmentStatus !== 'Active'">{{
              employmentLabels[e.employmentStatus]
            }}</span>
          </dd>
        </div>
      </dl>
    </header>
  `,
  styles: `
    .banner {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 16px 24px;
      margin-bottom: 16px;
      padding: 18px 24px;
      border-radius: 12px;
      background: linear-gradient(120deg, var(--platinum-primary), var(--platinum-primary-light));
      color: #fff;
    }
    .avatar {
      display: grid;
      place-items: center;
      flex: none;
      width: 60px;
      height: 60px;
      border: 3px solid rgba(255, 255, 255, 0.85);
      border-radius: 50%;
      background: rgba(255, 255, 255, 0.12);
      font-size: 18px;
      font-weight: 700;
      letter-spacing: 1px;
    }
    .identity {
      display: flex;
      flex-direction: column;
      gap: 4px;
      min-width: 0;
    }
    h2 {
      margin: 0;
      font-size: 16px;
      font-weight: 700;
    }
    .sub {
      font-size: 12px;
      color: rgba(255, 255, 255, 0.75);
    }
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 6px;
      margin-top: 4px;
    }
    .chip {
      padding: 2px 10px;
      border-radius: 999px;
      background: rgba(255, 255, 255, 0.14);
      font-size: 11px;
      font-weight: 600;
    }
    .facts {
      display: flex;
      flex-wrap: wrap;
      margin: 0 0 0 auto;
    }
    .facts div {
      padding: 2px 18px;
      text-align: center;
    }
    .facts div + div {
      border-left: 1px solid rgba(255, 255, 255, 0.18);
    }
    dt {
      font-size: 10px;
      font-weight: 700;
      letter-spacing: 0.6px;
      text-transform: uppercase;
      color: rgba(255, 255, 255, 0.6);
    }
    dd {
      margin: 4px 0 0;
      font-size: 13px;
      font-weight: 600;
    }
    dd.missing {
      font-weight: 400;
      font-style: italic;
      color: rgba(255, 255, 255, 0.6);
    }
    .status {
      padding: 2px 10px;
      border-radius: 999px;
      background: rgba(76, 175, 80, 0.2);
      color: #86efac;
      font-size: 11px;
    }
    .status.inactive {
      background: rgba(255, 255, 255, 0.14);
      color: #e2e8f0;
    }
    @media (max-width: 720px) {
      .facts {
        margin-left: 0;
      }
      .facts div {
        padding-left: 0;
        text-align: left;
      }
    }
  `,
})
export class EmployeeBanner {
  readonly employee = input.required<EmployeeLeaveItem>();

  protected readonly employmentLabels = EMPLOYMENT_LABELS;

  protected readonly initials = computed(() =>
    this.employee()
      .fullName.split(/\s+/)
      .filter(Boolean)
      .map((part) => part[0])
      .filter((_, index, parts) => index === 0 || index === parts.length - 1)
      .join('')
      .toUpperCase(),
  );

  protected date(iso: string | null): string {
    return iso ? formatIsoDate(iso) : '—';
  }
}
