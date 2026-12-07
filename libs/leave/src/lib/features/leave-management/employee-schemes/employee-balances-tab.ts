import { Component, OnInit, inject, input, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';

import { RuleBalance, formatIsoDate } from '../leave-requests/leave-requests.models';
import { EmployeeBalanceType, EmployeeBalances } from './employee-schemes.models';
import { EmployeeSchemesService } from './employee-schemes.service';

type Figure = 'opening' | 'accrued' | 'carriedForward' | 'adjusted' | 'taken' | 'forfeited' | 'encashed' | 'balance' | 'pending' | 'available';

/**
 * Employee Leave Schemes › employee › Leave Balances: every Leave Type the employee is entitled to, one row per
 * deduction priority with the ledger totals by kind. Balance includes approved future leave; Available is the balance
 * less pending (submitted, not yet decided) transactions and less credits dated after today (they serve leave on or
 * after their own date). Taken, forfeited and encashed are shown as positive amounts.
 */
@Component({
  selector: 'app-employee-balances-tab',
  imports: [MatIconModule, MatProgressSpinnerModule],
  template: `
    @if (loading()) {
      <div class="state"><mat-spinner diameter="28" aria-label="Loading balances" /></div>
    } @else if (failed()) {
      <div class="state">
        <span>The balances could not be loaded.</span>
        <button class="btn" type="button" (click)="load()"><mat-icon>refresh</mat-icon>Try again</button>
      </div>
    } @else if (data(); as d) {
      @for (notice of d.notices; track notice) {
        <p class="note">{{ notice }}</p>
      }
      @if (d.leaveTypes.length === 0) {
        <p class="empty">The employee is not entitled to any Leave Type, so there are no balances.</p>
      } @else {
        <p class="hint">
          Balances today{{ d.leaveStartDate ? ', from the Leave Start Date ' + date(d.leaveStartDate) : '' }}. Balance
          includes approved leave still to come; Available is the balance less pending transactions and less accruals
          dated after today, which can only be used for leave on or after their date.
        </p>
        @for (type of d.leaveTypes; track type.id) {
          <section class="type">
            <header>
              <h4>{{ type.description }}</h4>
              <span class="type-total" [class.negative]="total(type, 'available') < 0">
                {{ amount(total(type, 'available')) }} {{ unit(type) }} available
              </span>
            </header>
            <div class="data-grid">
              <table>
                <thead>
                  <tr>
                    <th>Deduction priority</th>
                    <th>Period</th>
                    <th class="num">Opening</th>
                    <th class="num">Accrued</th>
                    <th class="num">Carried fwd</th>
                    <th class="num">Adjusted</th>
                    <th class="num">Taken</th>
                    <th class="num">Forfeited</th>
                    <th class="num">Encashed</th>
                    <th class="num">Balance</th>
                    <th class="num">Pending</th>
                    <th class="num">Available</th>
                  </tr>
                </thead>
                <tbody>
                  @for (row of type.balances; track row.leaveTypeRuleId) {
                    <tr>
                      <td>{{ row.deductionPriority }}. {{ row.description }}</td>
                      <td class="period">{{ period(row) }}</td>
                      @for (figure of figures; track figure) {
                        <td class="num" [class.strong]="figure === 'available'" [class.negative]="shown(row, figure) < 0">
                          {{ amount(shown(row, figure)) }}
                        </td>
                      }
                    </tr>
                  }
                </tbody>
                @if (type.balances.length > 1) {
                  <tfoot>
                    <tr>
                      <td colspan="2">Total</td>
                      @for (figure of figures; track figure) {
                        <td class="num" [class.negative]="total(type, figure) < 0">{{ amount(total(type, figure)) }}</td>
                      }
                    </tr>
                  </tfoot>
                }
              </table>
            </div>
            @if (type.allowNegativeBalance) {
              <p class="hint">
                Negative leave allowed{{ type.negativeBalanceLimit !== null ? ', down to -' + amount(type.negativeBalanceLimit) + ' ' + unit(type) : '' }}.
              </p>
            }
          </section>
        }
      }
    }
  `,
  styles: `
    .state { display: flex; align-items: center; justify-content: center; gap: 12px; padding: 24px; color: #64748b; font-size: 13px; }
    .hint, .empty, .note { margin: 0 0 10px; font-size: 12px; color: #64748b; }
    .note { color: #92400e; }
    .type { margin-bottom: 18px; }
    .type header { display: flex; align-items: baseline; justify-content: space-between; gap: 12px; margin-bottom: 6px; }
    .type h4 { margin: 0; font-size: 13px; font-weight: 700; color: #0f2b46; }
    .type-total { font-size: 13px; font-weight: 700; color: #047857; }
    .type .hint { margin-top: 6px; }
    .num { text-align: right; white-space: nowrap; }
    .period { white-space: nowrap; color: #64748b; }
    .strong { font-weight: 700; }
    .negative { color: #b91c1c; }
    tfoot td { font-weight: 700; border-top: 1px solid #e2e8f0; }
  `,
})
export class EmployeeBalancesTab implements OnInit {
  private readonly service = inject(EmployeeSchemesService);

  readonly employeeId = input.required<number>();

  protected readonly data = signal<EmployeeBalances | null>(null);
  protected readonly loading = signal(true);
  protected readonly failed = signal(false);
  protected readonly date = formatIsoDate;
  protected readonly figures: Figure[] = ['opening', 'accrued', 'carriedForward', 'adjusted', 'taken', 'forfeited', 'encashed', 'balance', 'pending', 'available'];

  ngOnInit(): void {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.failed.set(false);
    this.service.balances(this.employeeId()).subscribe({
      next: (data) => {
        this.data.set(data);
        this.loading.set(false);
      },
      error: () => {
        this.failed.set(true);
        this.loading.set(false);
      },
    });
  }

  /** Deductions (stored negative in the ledger) read as positive amounts. */
  protected shown(row: RuleBalance, figure: Figure): number {
    const value = row[figure];
    return figure === 'taken' || figure === 'forfeited' || figure === 'encashed' ? -value : value;
  }

  protected total(type: EmployeeBalanceType, figure: Figure): number {
    return type.balances.reduce((sum, row) => sum + this.shown(row, figure), 0);
  }

  protected amount(value: number): string {
    return (Math.abs(value) < 0.00005 ? 0 : value).toFixed(2);
  }

  protected unit(type: EmployeeBalanceType): string {
    return type.balanceUnit === 'Hours' ? 'hours' : 'days';
  }

  protected period(row: RuleBalance): string {
    return row.ruleEndDate.startsWith('9999') ? `from ${this.date(row.ruleStartDate)}` : `${this.date(row.ruleStartDate)} – ${this.date(row.ruleEndDate)}`;
  }
}
