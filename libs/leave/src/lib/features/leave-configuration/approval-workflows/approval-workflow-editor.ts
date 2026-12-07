import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Observable, forkJoin, of } from 'rxjs';

import { ErrorPopup } from '../../../shared/error-popup';
import { PositionOption, errorMessage } from '../position-approvals/position-approvals.models';
import { PositionPicker } from '../position-approvals/position-picker';
import {
  ApprovalHistoryEntry,
  ApprovalOverview,
  MAX_LEVELS,
  TransactionType,
  WorkflowDetail,
  WorkflowRequest,
  WorkflowSaved,
  isBatchType,
} from './approval-workflows.models';
import { ApprovalWorkflowsService } from './approval-workflows.service';

export type ScopeKind = 'default' | 'department' | 'division';

/** How a level position is shown: its description and who holds it today. */
interface PositionView {
  description: string;
  holder: string;
}

/**
 * A Configured Approval Workflow: its name, transaction type (fixed once created), scope (the default, a department or
 * a division) and up to four sequential levels, each with one or more positions; any holder of a level's positions
 * completes that level. Saving never changes whether the workflow is active: Activate and Deactivate do.
 */
@Component({
  selector: 'app-approval-workflow-editor',
  imports: [DatePipe, ErrorPopup, MatIconModule, MatProgressSpinnerModule, PositionPicker, RouterLink],
  templateUrl: './approval-workflow-editor.html',
  styleUrl: './approval-workflow-editor.scss',
})
export class ApprovalWorkflowEditorPage {
  private readonly service = inject(ApprovalWorkflowsService);
  private readonly router = inject(Router);
  private readonly snackBar = inject(MatSnackBar);

  protected readonly maxLevels = MAX_LEVELS;
  protected readonly workflowId = signal<number | null>(null);
  protected readonly detail = signal<WorkflowDetail | null>(null);
  protected readonly overview = signal<ApprovalOverview | null>(null);
  protected readonly positions = signal<Map<number, PositionView>>(new Map());
  protected readonly options = signal<PositionOption[]>([]);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly history = signal<ApprovalHistoryEntry[]>([]);

  protected readonly name = signal('');
  protected readonly transactionType = signal<TransactionType>('CaptureLeave');
  protected readonly scopeKind = signal<ScopeKind>('default');
  protected readonly departmentId = signal<number | null>(null);
  protected readonly divisionId = signal<number | null>(null);
  protected readonly levels = signal<number[][]>([[]]);

  protected readonly isNew = computed(() => this.workflowId() === null);

  protected readonly divisions = computed(() => {
    const department = this.departmentId();
    return (this.overview()?.divisions ?? []).filter((d) => department !== null && d.departmentId === department);
  });

  protected readonly usedPositionIds = computed(() => this.levels().flat());

  /** Empty levels at the end are not sent (a new workflow starts with one); an empty level before a filled one is refused. */
  protected readonly request = computed<WorkflowRequest>(() => {
    const kind = this.scopeKind();
    const levels = [...this.levels()];
    while (levels.length && levels[levels.length - 1].length === 0) {
      levels.pop();
    }
    return {
      version: this.detail()?.version ?? null,
      transactionType: this.transactionType(),
      name: this.name(),
      departmentId: kind === 'default' ? null : this.departmentId(),
      divisionId: kind === 'division' ? this.divisionId() : null,
      levels: levels.map((positionIds, index) => ({ levelNo: index + 1, positionIds })),
    };
  });

  protected readonly dirty = computed(() => {
    const detail = this.detail();
    if (!detail) {
      return true;
    }
    const request = this.request();
    const saved = detail.levels.map((l) => sortedIds(l.positions.map((p) => p.positionId)));
    const edited = request.levels.map((l) => sortedIds(l.positionIds));
    return (
      request.transactionType !== detail.transactionType ||
      request.name.trim() !== detail.name ||
      request.departmentId !== detail.departmentId ||
      request.divisionId !== detail.divisionId ||
      saved.join('|') !== edited.join('|')
    );
  });

  constructor() {
    const route = inject(ActivatedRoute);
    route.paramMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      const id = params.get('id');
      this.workflowId.set(id && id !== 'new' ? Number(id) : null);
      const type = route.snapshot.queryParamMap.get('type') as TransactionType | null;
      if (type) {
        this.transactionType.set(type);
      }
      this.error.set(null);
      this.load();
    });
  }

  protected load(): void {
    const id = this.workflowId();
    this.loading.set(true);
    this.loadFailed.set(false);
    forkJoin({
      overview: this.service.overview(),
      positions: this.service.positions(),
      detail: id === null ? of(null) : this.service.get(id),
      history: id === null ? of([]) : this.service.history(null, id),
    }).subscribe({
      next: ({ overview, positions, detail, history }) => {
        this.overview.set(overview);
        this.history.set(history);
        const views = new Map<number, PositionView>();
        for (const position of detail?.levels.flatMap((l) => l.positions) ?? []) {
          views.set(position.positionId, {
            description: position.description,
            holder: holderText(position.isVacant, position.holderName, position.holderIsActing),
          });
        }
        for (const position of positions) {
          views.set(position.positionId, {
            description: position.description,
            holder: holderText(position.isVacant, position.holderName, position.holderIsActing),
          });
        }
        this.positions.set(views);
        this.options.set(
          positions.map((p) => ({
            id: p.positionId,
            description: p.description,
            detail: [p.code, holderText(p.isVacant, p.holderName, p.holderIsActing)].filter(Boolean).join(' · '),
          })),
        );
        this.detail.set(detail);
        if (detail) {
          this.reset(detail);
        }
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected position(id: number): PositionView {
    return this.positions().get(id) ?? { description: `Position ${id}`, holder: '' };
  }

  protected onName(event: Event): void {
    this.name.set((event.target as HTMLInputElement).value);
  }

  protected onType(event: Event): void {
    const type = (event.target as HTMLSelectElement).value as TransactionType;
    this.transactionType.set(type);
    if (isBatchType(type)) {
      this.onScopeKind('default');
    }
  }

  protected readonly isBatch = computed(() => isBatchType(this.transactionType()));

  protected onScopeKind(kind: ScopeKind): void {
    this.scopeKind.set(kind);
    if (kind !== 'division') {
      this.divisionId.set(null);
    }
  }

  protected onDepartment(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.departmentId.set(value ? Number(value) : null);
    this.divisionId.set(null);
  }

  protected onDivision(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.divisionId.set(value ? Number(value) : null);
  }

  protected addLevel(): void {
    this.levels.update((levels) => (levels.length < MAX_LEVELS ? [...levels, []] : levels));
  }

  protected removeLevel(index: number): void {
    this.levels.update((levels) => levels.filter((_, i) => i !== index));
  }

  protected addPosition(index: number, option: PositionOption | null): void {
    if (option) {
      this.levels.update((levels) => levels.map((ids, i) => (i === index ? [...ids, option.id] : ids)));
    }
  }

  protected removePosition(index: number, positionId: number): void {
    this.levels.update((levels) => levels.map((ids, i) => (i === index ? ids.filter((id) => id !== positionId) : ids)));
  }

  protected save(): void {
    const id = this.workflowId();
    const request = this.request();
    this.run(id === null ? this.service.create(request) : this.service.update(id, request), 'Workflow saved.', (saved) => {
      if (id === null) {
        void this.router.navigate(['/leave/configuration/approvals/workflows', saved.id]);
      } else {
        this.load();
      }
    });
  }

  protected setActive(active: boolean): void {
    const detail = this.detail();
    if (!detail) {
      return;
    }
    const call = active ? this.service.activate(detail.id, detail.version) : this.service.deactivate(detail.id, detail.version);
    this.run(call, active ? 'Workflow activated.' : 'Workflow deactivated.', () => this.load());
  }

  protected cancel(): void {
    const detail = this.detail();
    if (detail) {
      this.reset(detail);
      this.error.set(null);
    } else {
      void this.router.navigate(['/leave/configuration/approvals/workflows']);
    }
  }

  private reset(detail: WorkflowDetail): void {
    this.name.set(detail.name);
    this.transactionType.set(detail.transactionType);
    this.scopeKind.set(detail.divisionId !== null ? 'division' : detail.departmentId !== null ? 'department' : 'default');
    this.departmentId.set(detail.departmentId);
    this.divisionId.set(detail.divisionId);
    this.levels.set(detail.levels.length ? detail.levels.map((l) => l.positions.map((p) => p.positionId)) : [[]]);
  }

  private run(call: Observable<WorkflowSaved>, message: string, done: (saved: WorkflowSaved) => void): void {
    this.saving.set(true);
    this.error.set(null);
    call.subscribe({
      next: (saved) => {
        this.saving.set(false);
        this.snackBar.open(message, 'Close', { duration: 3000 });
        done(saved);
      },
      error: (error: unknown) => {
        this.saving.set(false);
        this.error.set(errorMessage(error, 'The change could not be saved. Please try again.'));
      },
    });
  }
}

function sortedIds(ids: number[]): string {
  return [...ids].sort((a, b) => a - b).join(',');
}

function holderText(isVacant: boolean, holderName: string | null, isActing: boolean): string {
  return isVacant ? 'Vacant' : `${holderName ?? ''}${isActing ? ' (acting)' : ''}`;
}
