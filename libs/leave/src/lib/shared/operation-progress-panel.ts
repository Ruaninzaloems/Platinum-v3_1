import { DecimalPipe } from '@angular/common';
import { Component, DestroyRef, computed, effect, inject, input, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Subscription, timer } from 'rxjs';

import { OperationProgress, OperationProgressService } from '../core/operation-progress';

/** Shown only after this many seconds (or as soon as progress is reported), so quick actions do not flash a panel. */
const SHOW_AFTER_SECONDS = 2;

/**
 * Progress of a long-running request (see OperationProgressService): a spinner, the current phase, a bar with
 * "x of y", the time elapsed and an estimate of the time left. Put it on the page while the request is running.
 */
@Component({
  selector: 'app-operation-progress',
  imports: [DecimalPipe, MatIconModule, MatProgressBarModule, MatProgressSpinnerModule],
  template: `
    @if (visible()) {
      <div class="operation" role="status" aria-live="polite">
        <div class="operation-head">
          <mat-spinner diameter="18" />
          <span class="operation-title">{{ title() }}</span>
          <span class="operation-time">{{ clock(elapsed()) }} elapsed</span>
        </div>
        <div class="operation-phase">{{ progress()?.phase ?? 'Starting…' }}</div>
        @if (percent(); as pct) {
          <mat-progress-bar mode="determinate" [value]="pct" />
          <div class="operation-counts">
            <span>{{ progress()!.done | number }} of {{ progress()!.total | number }} ({{ pct | number: '1.0-0' }}%)</span>
            @if (remaining(); as left) {
              <span>about {{ clock(left) }} left in this step</span>
            }
          </div>
        } @else {
          <mat-progress-bar mode="indeterminate" />
        }
        <p class="operation-note">
          <mat-icon>info</mat-icon>
          Keep this page open to see the result. The work carries on on the server even if you leave, but do not start it
          again.
        </p>
      </div>
    }
  `,
  styles: `
    .operation {
      margin: 12px 0;
      padding: 12px 14px;
      border: 1px solid #bfdbfe;
      border-radius: 10px;
      background: #eff6ff;
      font-size: 13px;
      color: #1e3a8a;
    }
    .operation-head {
      display: flex;
      align-items: center;
      gap: 8px;
      margin-bottom: 4px;
    }
    .operation-title {
      font-weight: 600;
    }
    .operation-time {
      margin-left: auto;
      font-size: 12px;
      color: #3b82f6;
      font-variant-numeric: tabular-nums;
    }
    .operation-phase {
      margin: 2px 0 8px;
      color: #1e40af;
    }
    .operation-counts {
      display: flex;
      justify-content: space-between;
      gap: 12px;
      margin-top: 6px;
      font-size: 12px;
      font-variant-numeric: tabular-nums;
    }
    .operation-note {
      display: flex;
      align-items: center;
      gap: 6px;
      margin: 10px 0 0;
      font-size: 11px;
      color: #475569;
    }
    .operation-note mat-icon {
      font-size: 14px;
      width: 14px;
      height: 14px;
    }
  `,
})
export class OperationProgressPanel {
  private readonly operations = inject(OperationProgressService);

  /** The id the running request was sent with. */
  readonly operationId = input.required<string>();

  /** What is running, e.g. "Loading the opening balances". */
  readonly title = input('Working…');

  protected readonly progress = signal<OperationProgress | null>(null);
  protected readonly elapsed = signal(0);

  protected readonly visible = computed(() => this.elapsed() >= SHOW_AFTER_SECONDS || this.progress() !== null);

  protected readonly percent = computed(() => {
    const p = this.progress();
    return p?.total ? Math.min(100, Math.max(0.5, (p.done / p.total) * 100)) : null;
  });

  /** Seconds left in the current phase at its rate so far (from the server's timestamps); null until it can tell. */
  protected readonly remaining = computed(() => {
    const p = this.progress();
    if (!p?.total || p.done < 5) {
      return null;
    }

    const seconds = (Date.parse(p.updatedAt) - Date.parse(p.phaseStartedAt)) / 1000;
    if (seconds < 3) {
      return null;
    }

    return Math.max(1, Math.round(((p.total - p.done) * seconds) / p.done));
  });

  constructor() {
    let polling: Subscription | undefined;
    const ticking = timer(1000, 1000).subscribe(() => this.elapsed.update((s) => s + 1));
    effect(() => {
      const id = this.operationId();
      polling?.unsubscribe();
      this.progress.set(null);
      this.elapsed.set(0);
      polling = this.operations.poll(id).subscribe((p) => {
        if (p) {
          this.progress.set(p);
        }
      });
    });
    inject(DestroyRef).onDestroy(() => {
      polling?.unsubscribe();
      ticking.unsubscribe();
    });
  }

  protected clock(totalSeconds: number): string {
    const minutes = Math.floor(totalSeconds / 60);
    const seconds = totalSeconds % 60;
    return minutes >= 60
      ? `${Math.floor(minutes / 60)}:${String(minutes % 60).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`
      : `${minutes}:${String(seconds).padStart(2, '0')}`;
  }
}
