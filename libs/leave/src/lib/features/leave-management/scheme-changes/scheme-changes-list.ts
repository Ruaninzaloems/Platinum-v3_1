import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { RouterLink } from '@angular/router';

import { formatIsoDate } from '../employee-schemes/employee-schemes.models';
import { SchemeChangeSummary, documentNumber } from './scheme-changes.models';
import { SchemeChangesService } from './scheme-changes.service';

/**
 * Leave Management › Scheme Changes: every scheme change, newest effective date first. A change is started from the
 * employee's page on Employee Leave Schemes (Change Scheme).
 */
@Component({
  selector: 'app-scheme-changes-list',
  imports: [MatIconModule, MatProgressSpinnerModule, RouterLink],
  template: `
    <div class="page-header">
      <div>
        <h1 class="page-title">Scheme Changes</h1>
        <p class="page-subtitle">
          Employees moved to another Leave Scheme or to Not Entitled, and what happened to the balances of the Leave Types they lost.
          Start a change from the employee's page on Employee Leave Schemes.
        </p>
      </div>
    </div>

    <div class="form-card">
      <div class="toolbar">
        <input
          class="form-control search"
          type="search"
          placeholder="Search employee, number or scheme"
          aria-label="Search scheme changes"
          [value]="search()"
          (input)="search.set($any($event.target).value)"
        />
      </div>

      @if (rows() === null && !failed()) {
        <mat-spinner diameter="28" aria-label="Loading scheme changes" />
      } @else if (failed()) {
        <div class="empty-state">
          <mat-icon>cloud_off</mat-icon>
          <span class="empty-title">The scheme changes could not be loaded</span>
          <button class="btn" type="button" (click)="load()"><mat-icon>refresh</mat-icon>Try again</button>
        </div>
      } @else if (filtered().length === 0) {
        <div class="empty-state">
          <mat-icon>swap_horiz</mat-icon>
          <span class="empty-title">No scheme changes</span>
        </div>
      } @else {
        <div class="data-grid">
          <table>
            <thead>
              <tr>
                <th>Number</th>
                <th>Employee</th>
                <th>Change</th>
                <th>Effective</th>
                <th>Status</th>
              </tr>
            </thead>
            <tbody>
              @for (row of filtered(); track row.id) {
                <tr>
                  <td><a [routerLink]="['/leave/leave-management/scheme-changes', row.id]">{{ number(row.id) }}</a></td>
                  <td>
                    {{ row.employeeName }}
                    @if (row.empCode) {
                      <div class="cell-sub">{{ row.empCode }}</div>
                    }
                  </td>
                  <td>{{ row.fromScheme ?? 'Not Entitled' }} → {{ row.toAssignmentType === 'NotEntitled' ? 'Not Entitled' : row.toScheme }}</td>
                  <td>{{ date(row.effectiveDate) }}</td>
                  <td><span class="status-badge" [class]="'status-' + row.status.toLowerCase()">{{ row.status }}</span></td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    </div>
  `,
  styles: `
    .toolbar { margin-bottom: 12px; }
    .search { max-width: 320px; }
    .status-declined { background: #ffebee; color: #c62828; }
  `,
})
export class SchemeChangesList {
  private readonly service = inject(SchemeChangesService);

  protected readonly rows = signal<SchemeChangeSummary[] | null>(null);
  protected readonly failed = signal(false);
  protected readonly search = signal('');

  protected readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    const rows = this.rows() ?? [];
    return term
      ? rows.filter((r) =>
          [documentNumber(r.id), r.employeeName, r.empCode ?? '', r.fromScheme ?? '', r.toScheme ?? ''].some((v) => v.toLowerCase().includes(term)),
        )
      : rows;
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.failed.set(false);
    this.rows.set(null);
    this.service.list().subscribe({
      next: (rows) => this.rows.set(rows),
      error: () => this.failed.set(true),
    });
  }

  protected number(id: number): string {
    return documentNumber(id);
  }

  protected date(iso: string): string {
    return formatIsoDate(iso);
  }
}
