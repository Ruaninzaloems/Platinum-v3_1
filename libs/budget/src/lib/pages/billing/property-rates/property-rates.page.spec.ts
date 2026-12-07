import { Subject, of } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PropertyRatesPage } from './property-rates.page';

const ITEM_ROW = {
  scoaID: 101,
  scoaCode: 'IR001',
  scoaShortDesc: 'Property rates',
  scoaParentID: null,
  levelID: 12,
  enabled: true,
  postingLevel: 'Yes',
  finYearText: '2026/2027',
};

function createPage(overrides: Record<string, unknown> = {}) {
  const financialYears = [
    { id: 1, yearCode: '2026/2027' } as any,
    { id: 2, yearCode: '2027/2028' } as any,
  ];
  const searchItems = vi.fn(() => of([ITEM_ROW]));
  const constants = {
    searchScoaStructureConsolidated: searchItems,
    searchScoaFundsConsolidated: vi.fn(() => of([])),
    searchScoaFunctionConsolidated: vi.fn(() => of([])),
    searchScoaRegionalConsolidated: vi.fn(() => of([])),
    searchScoaCostingConsolidated: vi.fn(() => of([])),
    searchScoaProjectConsolidated: vi.fn(() => of([])),
    getScoaStructureConsolidatedById: vi.fn(() => of(ITEM_ROW)),
    getScoaFundsConsolidatedById: vi.fn(() => of(null)),
    getScoaFunctionConsolidatedById: vi.fn(() => of(null)),
    getScoaRegionalConsolidatedById: vi.fn(() => of(null)),
    getScoaCostingConsolidatedById: vi.fn(() => of(null)),
    getScoaProjectConsolidatedById: vi.fn(() => of(null)),
    getMunicipalClassificationTree: vi.fn(() => of([])),
    getBudgetUsedScoaSegments: vi.fn(() => of({
      items: [ITEM_ROW],
      funds: [],
      functions: [],
      regions: [],
      costings: [],
      projects: [],
      mscs: [],
    })),
    ...overrides,
  };
  const api = {
    getPropertyRatesProjections: () => of([]),
    getFinancialYears: () => of(financialYears),
    getServiceCategories: () => of([]),
  };
  const page = new PropertyRatesPage(api as any, constants as any, { markForCheck: vi.fn() } as any);
  page.ngOnInit();
  return { page, constants, searchItems };
}

describe('PropertyRatesPage mSCOA type-ahead', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('searches the same term again after it is cleared', async () => {
    const { page, searchItems } = createPage();

    page.searchScoa('item', 'rates');
    await vi.advanceTimersByTimeAsync(300);
    page.searchScoa('item', '');
    page.searchScoa('item', 'rates');
    await vi.advanceTimersByTimeAsync(300);

    expect(searchItems).toHaveBeenCalledTimes(2);
    expect(searchItems).toHaveBeenLastCalledWith('rates', 'Yes', 50, '2026/2027');
  });

  it('ignores an in-flight response after the query is cleared', async () => {
    const pending = new Subject<any[]>();
    const { page } = createPage({
      searchScoaStructureConsolidated: vi.fn(() => pending.asObservable()),
    });

    page.searchScoa('item', 'rates');
    await vi.advanceTimersByTimeAsync(300);
    page.searchScoa('item', '');
    pending.next([ITEM_ROW]);

    expect(page.scoaItems).toEqual([]);
  });

  it('clears selected IDs and stale results when the financial year changes', async () => {
    const pending = new Subject<any[]>();
    const { page } = createPage({
      searchScoaStructureConsolidated: vi.fn(() => pending.asObservable()),
    });
    Object.assign(page.form, {
      scoaItemId: 1,
      scoaFundId: 2,
      scoaFunctionId: 3,
      scoaRegionId: 4,
      scoaCostingId: 5,
      scoaProjectId: 6,
      scoaMscId: 7,
    });
    page.searchScoa('item', 'rates');
    await vi.advanceTimersByTimeAsync(300);

    page.form.financialYearId = 2;
    page.onFinancialYearChange();
    pending.next([ITEM_ROW]);

    expect(page.form.scoaItemId).toBeNull();
    expect(page.form.scoaFundId).toBeNull();
    expect(page.form.scoaFunctionId).toBeNull();
    expect(page.form.scoaRegionId).toBeNull();
    expect(page.form.scoaCostingId).toBeNull();
    expect(page.form.scoaProjectId).toBeNull();
    expect(page.form.scoaMscId).toBeNull();
    expect(page.scoaItems).toEqual([]);
  });

  it('hydrates saved selections only when they belong to the selected year', () => {
    const { page } = createPage();
    page.form.scoaItemId = 101;

    page.loadScoaSegments(true);

    expect(page.scoaQueries.item).toBe('IR001 — Property rates');
    expect(page.scoaItems).toHaveLength(1);

    const wrongYear = { ...ITEM_ROW, finYearText: '2025/2026' };
    const second = createPage({
      getScoaStructureConsolidatedById: vi.fn(() => of(wrongYear)),
    }).page;
    second.form.scoaItemId = 101;
    second.loadScoaSegments(true);

    expect(second.scoaQueries.item).toBe('');
    expect(second.scoaItems).toEqual([]);
  });
});