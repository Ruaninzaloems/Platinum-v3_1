import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { RouterLink } from '@angular/router';

import { TreeNode, buildApprovalTree, walk } from './approval-tree';
import { PositionApprovalOverview } from './position-approvals.models';
import { PositionApprovalsService } from './position-approvals.service';

interface TreeRow {
  node: TreeNode;
  hasChildren: boolean;
  expanded: boolean;
}

/**
 * Configuration › Leave › Position Approvals › Approval Tree: the current reporting hierarchy with each position's
 * holder and Leave roles, and the occupied positions whose leave could not be routed (no Leave Recommender above, or no
 * Leave Approver above that recommender).
 */
@Component({
  selector: 'app-position-tree',
  imports: [MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './position-tree.html',
  styleUrl: './position-tree.scss',
})
export class PositionTreePage {
  private readonly service = inject(PositionApprovalsService);

  protected readonly overview = signal<PositionApprovalOverview | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly filter = signal('');
  protected readonly gapsOnly = signal(false);
  protected readonly expanded = signal(new Set<number>());

  protected readonly tree = computed(() => buildApprovalTree(this.overview()?.positions ?? []));

  protected readonly summary = computed(() => {
    const nodes = [...this.tree().nodes.values()];
    return {
      inTree: nodes.length,
      withRole: nodes.filter((n) => n.position.isLeaveRecommender || n.position.isLeaveApprover).length,
      missingRecommender: nodes.filter((n) => n.gap === 'recommender').length,
      missingApprover: nodes.filter((n) => n.gap === 'approver').length,
      unlinked: this.tree().unlinkedCount,
    };
  });

  /** Ids to show while filtering or showing gaps: the matches and every position above them. Null = everything. */
  private readonly kept = computed(() => {
    const term = this.filter().trim().toLowerCase();
    const gapsOnly = this.gapsOnly();
    if (!term && !gapsOnly) {
      return null;
    }
    const tree = this.tree();
    const parentOf = new Map<number, number>();
    for (const node of tree.nodes.values()) {
      for (const child of node.children) {
        parentOf.set(child.position.id, node.position.id);
      }
    }
    const kept = new Set<number>();
    for (const node of tree.nodes.values()) {
      const p = node.position;
      const matches =
        (!term ||
          p.description.toLowerCase().includes(term) ||
          String(p.id) === term ||
          String(p.holder.employeeId) === term ||
          (p.holder.employeeName?.toLowerCase().includes(term) ?? false)) &&
        (!gapsOnly || node.gap !== null);
      if (matches) {
        let id: number | undefined = p.id;
        while (id !== undefined && !kept.has(id)) {
          kept.add(id);
          id = parentOf.get(id);
        }
      }
    }
    return kept;
  });

  protected readonly rows = computed(() => {
    const kept = this.kept();
    const expanded = this.expanded();
    const rows: TreeRow[] = [];
    const add = (node: TreeNode) => {
      if (kept && !kept.has(node.position.id)) {
        return;
      }
      const children = kept ? node.children.filter((c) => kept.has(c.position.id)) : node.children;
      // While filtering, everything that is kept is open so the matches are visible.
      const open = kept !== null || expanded.has(node.position.id);
      rows.push({ node, hasChildren: children.length > 0, expanded: open });
      if (open) {
        children.forEach(add);
      }
    };
    this.tree().roots.forEach(add);
    return rows;
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.service.overview().subscribe({
      next: (overview) => {
        this.overview.set(overview);
        // Start with the top two levels open.
        this.expanded.set(new Set(buildApprovalTree(overview.positions).roots.map((r) => r.position.id)));
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected toggle(row: TreeRow): void {
    if (this.kept()) {
      return;
    }
    this.expanded.update((set) => {
      const next = new Set(set);
      if (next.has(row.node.position.id)) {
        next.delete(row.node.position.id);
      } else {
        next.add(row.node.position.id);
      }
      return next;
    });
  }

  protected expandAll(): void {
    const ids = new Set<number>();
    for (const root of this.tree().roots) {
      for (const node of walk(root)) {
        if (node.children.length) {
          ids.add(node.position.id);
        }
      }
    }
    this.expanded.set(ids);
  }

  protected collapseAll(): void {
    this.expanded.set(new Set());
  }

  protected onFilter(event: Event): void {
    this.filter.set((event.target as HTMLInputElement).value);
  }

  protected bar(node: TreeNode): string {
    const p = node.position;
    if (p.isLeaveRecommender && p.isLeaveApprover) {
      return 'bar-both';
    }
    if (p.isLeaveRecommender) {
      return 'bar-recommender';
    }
    return p.isLeaveApprover ? 'bar-approver' : '';
  }
}
