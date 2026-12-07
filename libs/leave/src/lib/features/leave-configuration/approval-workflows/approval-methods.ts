import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { RouterLink } from '@angular/router';
import { catchError, concatMap, from, map, of, toArray } from 'rxjs';

import { ErrorPopup } from '../../../shared/error-popup';
import { errorMessage } from '../position-approvals/position-approvals.models';
import {
  ApprovalMethod,
  METHOD_LABELS,
  TransactionType,
  TransactionTypeView,
  WorkflowListItem,
} from './approval-workflows.models';
import { ApprovalWorkflowsService } from './approval-workflows.service';

/** The method of a transaction type as edited on the page; an empty method means none chosen yet. */
interface MethodDraft {
  method: ApprovalMethod | '';
  levels: number;
}

/**
 * Leave Setup › Approval Methods: how each transaction type is approved, a Configured Approval Workflow or the
 * organogram (1 or 2 levels). Saved apart from the rest of Leave Setup: each type has its own version, so only the
 * changed types are sent, one after the other, and a refused type does not stop the others.
 */
@Component({
  selector: 'app-approval-methods',
  imports: [ErrorPopup, MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './approval-methods.html',
  styleUrl: './approval-methods.scss',
})
export class ApprovalMethods {
  private readonly service = inject(ApprovalWorkflowsService);
  private readonly snackBar = inject(MatSnackBar);

  protected readonly methodLabels = METHOD_LABELS;
  protected readonly types = signal<TransactionTypeView[] | null>(null);
  private readonly workflows = signal<WorkflowListItem[]>([]);
  protected readonly loadFailed = signal(false);
  protected readonly drafts = signal<Partial<Record<TransactionType, MethodDraft>>>({});
  protected readonly saving = signal(false);
  protected readonly errors = signal<string[]>([]);
  /** The refused types' messages, one per line, for the pop-up. */
  protected readonly errorText = computed(() => this.errors().join('\n'));

  protected readonly changed = computed(() => (this.types() ?? []).filter((type) => this.isChanged(type)));

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loadFailed.set(false);
    this.service.overview().subscribe({
      next: (overview) => {
        this.types.set(overview.transactionTypes);
        this.workflows.set(overview.workflows);
        this.drafts.set(
          Object.fromEntries(
            overview.transactionTypes.map((t) => [
              t.transactionType,
              { method: t.setup?.method ?? '', levels: t.setup?.organogramLevels ?? 1 },
            ]),
          ),
        );
      },
      error: () => this.loadFailed.set(true),
    });
  }

  protected draft(type: TransactionTypeView): MethodDraft {
    return this.drafts()[type.transactionType] ?? { method: '', levels: 1 };
  }

  /** A default-scope workflow of the type that exists but is not active, when the type has no active default. */
  protected inactiveDefault(type: TransactionTypeView): WorkflowListItem | null {
    if (type.activeDefault || this.draft(type).method !== 'Configured') {
      return null;
    }
    return (
      this.workflows().find(
        (w) => w.transactionType === type.transactionType && !w.isActive && w.departmentId === null && w.divisionId === null,
      ) ?? null
    );
  }

  protected onMethod(type: TransactionTypeView, event: Event): void {
    const method = (event.target as HTMLSelectElement).value as ApprovalMethod | '';
    this.drafts.update((d) => ({ ...d, [type.transactionType]: { ...this.draft(type), method } }));
  }

  protected onLevels(type: TransactionTypeView, event: Event): void {
    const levels = Number((event.target as HTMLSelectElement).value);
    this.drafts.update((d) => ({ ...d, [type.transactionType]: { ...this.draft(type), levels } }));
  }

  protected discard(): void {
    this.errors.set([]);
    this.load();
  }

  protected save(): void {
    const changed = this.changed();
    if (!changed.length) {
      return;
    }
    this.saving.set(true);
    this.errors.set([]);
    from(changed)
      .pipe(
        concatMap((type) => {
          const draft = this.draft(type);
          return this.service
            .saveSetup(
              type.transactionType,
              type.setup?.version ?? null,
              draft.method as ApprovalMethod,
              draft.method === 'Organogram' ? draft.levels : null,
            )
            .pipe(
              map(() => null),
              catchError((error: unknown) =>
                of(`${type.label}: ${errorMessage(error, 'The approval method could not be saved.')}`),
              ),
            );
        }),
        toArray(),
      )
      .subscribe((results) => {
        const errors = results.filter((r): r is string => r !== null);
        this.saving.set(false);
        this.errors.set(errors);
        if (errors.length < changed.length) {
          this.snackBar.open('Approval methods saved.', 'Close', { duration: 3000 });
        }
        // Reload so saved types carry their new versions; refused types keep what was entered.
        const kept = Object.fromEntries(
          changed.filter((t) => errors.some((e) => e.startsWith(`${t.label}:`))).map((t) => [t.transactionType, this.draft(t)]),
        );
        this.service.overview().subscribe({
          next: (overview) => {
            this.types.set(overview.transactionTypes);
            this.workflows.set(overview.workflows);
            this.drafts.set({
              ...Object.fromEntries(
                overview.transactionTypes.map((t) => [
                  t.transactionType,
                  { method: t.setup?.method ?? '', levels: t.setup?.organogramLevels ?? 1 },
                ]),
              ),
              ...kept,
            });
          },
          error: () => this.loadFailed.set(true),
        });
      });
  }

  private isChanged(type: TransactionTypeView): boolean {
    const draft = this.draft(type);
    return (
      !!draft.method &&
      (draft.method !== type.setup?.method ||
        (draft.method === 'Organogram' && draft.levels !== (type.setup?.organogramLevels ?? null)))
    );
  }
}
