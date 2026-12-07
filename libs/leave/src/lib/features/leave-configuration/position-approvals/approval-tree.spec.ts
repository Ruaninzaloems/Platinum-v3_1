import { buildApprovalTree, chainGap } from './approval-tree';
import { PositionListItem } from './position-approvals.models';
import { holder, listItem } from './position-approvals.testing';

function position(id: number, superior: number | null, overrides: Partial<PositionListItem> = {}): PositionListItem {
  return listItem({
    id,
    description: `Position ${id}`,
    superiorPositionId: superior,
    holder: holder({ employeeId: id * 10, employeeName: `Holder ${id}` }),
    ...overrides,
  });
}

const vacant = holder({ employeeId: null, employeeName: null, isVacant: true, incumbentEmployeeId: null, incumbentName: null });

describe('chainGap', () => {
  it('finds the first occupied recommender above, then an approver above it', () => {
    const all = [
      position(1, null, { isLeaveApprover: true }),
      position(2, 1, { isLeaveRecommender: true }),
      position(3, 2),
      position(4, 3),
    ];
    const byId = new Map(all.map((p) => [p.id, p]));

    expect(chainGap(byId.get(4)!, byId)).toBeNull();
    expect(chainGap(byId.get(2)!, byId)).toBe('recommender'); // nobody above 2 recommends
  });

  it('skips vacant positions and positions held by the requester', () => {
    const all = [
      position(1, null, { isLeaveRecommender: true, isLeaveApprover: true }),
      position(2, 1, { isLeaveRecommender: true, holder: vacant }),
      position(3, 2, { isLeaveRecommender: true, holder: holder({ employeeId: 40, employeeName: 'Acting self' }) }),
      position(4, 3),
    ];
    const byId = new Map(all.map((p) => [p.id, p]));

    // 3 is held (acting) by 4's own holder and 2 is vacant: the recommender is 1, but no approver above 1.
    expect(chainGap(byId.get(4)!, byId)).toBe('approver');
  });

  it('reports no gap for vacant positions (nobody requests their leave)', () => {
    const p = position(5, null, { holder: vacant });
    expect(chainGap(p, new Map([[5, p]]))).toBeNull();
  });
});

describe('buildApprovalTree', () => {
  it('nests positions under their superior and counts positions outside any reporting line', () => {
    const tree = buildApprovalTree([position(1, null), position(2, 1), position(3, 1), position(9, null)]);

    expect(tree.roots.map((r) => r.position.id)).toEqual([1]);
    expect(tree.roots[0].children.map((c) => c.position.id)).toEqual([2, 3]);
    expect(tree.nodes.get(3)!.depth).toBe(1);
    expect(tree.unlinkedCount).toBe(1);
  });

  it('shows positions in a reporting loop at the top level instead of losing them', () => {
    const tree = buildApprovalTree([position(1, 2), position(2, 1)]);

    expect(tree.nodes.size).toBe(2);
    expect(tree.roots[0].inLoop).toBe(true);
  });
});
