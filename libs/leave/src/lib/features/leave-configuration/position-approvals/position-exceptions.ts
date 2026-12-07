import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { RouterLink } from '@angular/router';

import { PositionExceptions } from './position-approvals.models';
import { PositionApprovalsService } from './position-approvals.service';

/**
 * Configuration › Leave › Position Approvals › Configuration Exceptions: problems in the current and future position
 * configuration (shared reporting lines and acting appointments, Leave roles, the Master Approver). Leave reports them;
 * it never corrects them itself.
 */
@Component({
  selector: 'app-position-exceptions',
  imports: [MatIconModule, MatProgressSpinnerModule, RouterLink],
  template: `
    <a class="back-link" routerLink="/leave/configuration/approvals/positions"><mat-icon>arrow_back</mat-icon>Position Approvals</a>

    @if (loading()) {
      <div class="form-card loading"><mat-spinner diameter="32" aria-label="Loading exceptions" /></div>
    } @else if (loadFailed()) {
      <div class="form-card">
        <div class="empty-state">
          <mat-icon>cloud_off</mat-icon>
          <span class="empty-title">The exceptions could not be loaded</span>
          <button class="btn" type="button" (click)="load()"><mat-icon>refresh</mat-icon>Try again</button>
        </div>
      </div>
    } @else if (data(); as d) {
      @if (!d.canEditStructure) {
        <div class="form-banner-error" role="alert">
          The shared position tables in this database differ from what Leave expects, so reporting lines and acting
          appointments cannot be changed from Leave. {{ d.schemaProblems.join(' ') }}
        </div>
      }
      <section class="form-card">
        <div class="section-header">
          <h3 class="form-section-title"><mat-icon>report</mat-icon>Configuration Exceptions</h3>
          <span class="spacer"></span>
          <span class="badge badge-danger">{{ errors().length }} errors</span>
          <span class="badge badge-warning">{{ warnings().length }} warnings</span>
        </div>
        @if (d.exceptions.length === 0) {
          <div class="empty-state">
            <mat-icon>task_alt</mat-icon>
            <span class="empty-title">No configuration exceptions</span>
          </div>
        } @else {
          <ul class="issue-list">
            @for (issue of d.exceptions; track $index) {
              <li [class]="issue.severity === 'Error' ? 'error' : 'warning'">
                <mat-icon>{{ issue.severity === 'Error' ? 'error' : 'warning' }}</mat-icon>
                <span>
                  {{ issue.message }}
                  <br />
                  @for (position of issue.positions; track position.id) {
                    <a [routerLink]="['/leave/configuration/approvals/positions', position.id]">{{ position.description }}</a>
                  }
                </span>
              </li>
            }
          </ul>
        }
        <p class="risk-note">
          <mat-icon>info</mat-icon>
          Only current and future configuration is checked. Leave never corrects these automatically: open the position
          to end or delete the incorrect line or appointment.
        </p>
      </section>
    }
  `,
  styleUrl: './position-approvals.scss',
})
export class PositionExceptionsPage {
  private readonly service = inject(PositionApprovalsService);

  protected readonly data = signal<PositionExceptions | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly errors = computed(() => (this.data()?.exceptions ?? []).filter((e) => e.severity === 'Error'));
  protected readonly warnings = computed(() => (this.data()?.exceptions ?? []).filter((e) => e.severity === 'Warning'));

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.service.exceptions().subscribe({
      next: (data) => {
        this.data.set(data);
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }
}
