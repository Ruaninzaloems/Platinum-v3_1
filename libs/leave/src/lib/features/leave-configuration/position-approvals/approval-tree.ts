import { PositionListItem } from './position-approvals.models';

/**
 * Where the upward walk for an occupied position stops, as organogram routing will walk it: skip positions without the
 * role, vacant positions (or ones with conflicting acting appointments) and positions held by the same person.
 * - recommender: no Leave Recommender above (a one-level workflow cannot route).
 * - approver: a Leave Recommender is found, but no Leave Approver above it (a two-level workflow cannot complete).
 */
export type ChainGap = 'recommender' | 'approver' | null;

export interface TreeNode {
  position: PositionListItem;
  children: TreeNode[];
  depth: number;
  gap: ChainGap;
  /** Part of a reporting loop (invalid data): shown at the top level so it is not lost. */
  inLoop: boolean;
}

export interface ApprovalTree {
  roots: TreeNode[];
  /** Every node by position id. */
  nodes: Map<number, TreeNode>;
  /** Positions that are not in any current reporting line. */
  unlinkedCount: number;
}

function canAct(candidate: PositionListItem, requester: PositionListItem): boolean {
  const holder = candidate.holder;
  return !holder.isVacant && !holder.isAmbiguous && holder.employeeId !== null && holder.employeeId !== requester.holder.employeeId;
}

/** The first position above `start` (exclusive) that satisfies `match`, or null. */
function firstAbove(
  start: PositionListItem,
  byId: Map<number, PositionListItem>,
  match: (candidate: PositionListItem) => boolean,
): PositionListItem | null {
  const seen = new Set<number>([start.id]);
  let current = start.superiorPositionId !== null ? byId.get(start.superiorPositionId) : undefined;
  while (current && !seen.has(current.id)) {
    if (match(current)) {
      return current;
    }
    seen.add(current.id);
    current = current.superiorPositionId !== null ? byId.get(current.superiorPositionId) : undefined;
  }
  return null;
}

/** The chain gap of an occupied position; vacant positions have no requester, so no gap. */
export function chainGap(position: PositionListItem, byId: Map<number, PositionListItem>): ChainGap {
  if (position.holder.isVacant || position.holder.isAmbiguous) {
    return null;
  }
  const recommender = firstAbove(position, byId, (p) => p.isLeaveRecommender && canAct(p, position));
  if (!recommender) {
    return 'recommender';
  }
  const approver = firstAbove(recommender, byId, (p) => p.isLeaveApprover && canAct(p, position));
  return approver ? null : 'approver';
}

/** Builds the reporting tree of the positions that are in a current reporting line (today's single superior). */
export function buildApprovalTree(positions: PositionListItem[]): ApprovalTree {
  const byId = new Map(positions.map((p) => [p.id, p]));
  const childIds = new Map<number, number[]>();
  for (const p of positions) {
    if (p.superiorPositionId !== null && byId.has(p.superiorPositionId)) {
      const list = childIds.get(p.superiorPositionId) ?? [];
      list.push(p.id);
      childIds.set(p.superiorPositionId, list);
    }
  }

  const linked = positions.filter(
    (p) => (p.superiorPositionId !== null && byId.has(p.superiorPositionId)) || childIds.has(p.id),
  );
  const byName = (a: PositionListItem, b: PositionListItem) =>
    a.description.trim().localeCompare(b.description.trim(), undefined, { sensitivity: 'base' });

  const nodes = new Map<number, TreeNode>();
  const build = (position: PositionListItem, depth: number, path: Set<number>): TreeNode => {
    const node: TreeNode = { position, children: [], depth, gap: chainGap(position, byId), inLoop: false };
    nodes.set(position.id, node);
    const next = new Set(path).add(position.id);
    node.children = (childIds.get(position.id) ?? [])
      .map((id) => byId.get(id)!)
      .filter((child) => !next.has(child.id))
      .sort(byName)
      .map((child) => build(child, depth + 1, next));
    return node;
  };

  const roots = linked
    .filter((p) => p.superiorPositionId === null || !byId.has(p.superiorPositionId))
    .sort(byName)
    .map((p) => build(p, 0, new Set()));

  // Positions in a loop are not reachable from a top position: show them at the top so they are not lost.
  for (const p of linked.filter((candidate) => !nodes.has(candidate.id)).sort(byName)) {
    if (!nodes.has(p.id)) {
      const node = build(p, 0, new Set());
      node.inLoop = true;
      roots.push(node);
    }
  }

  return { roots, nodes, unlinkedCount: positions.length - linked.length };
}

/** The node and its descendants, depth first. */
export function* walk(node: TreeNode): Generator<TreeNode> {
  yield node;
  for (const child of node.children) {
    yield* walk(child);
  }
}
