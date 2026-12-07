import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ChangeDetectionStrategy } from '@angular/core';
import { NEVER } from 'rxjs';
import { vi, describe, it, expect, beforeEach } from 'vitest';
import { ScenariosPage } from './scenarios.page';
import { ApiService } from '../../../core/services/api.service';
import {
  ScenarioComparisonSnapshot,
  TariffScenario,
} from '../../../core/models/budget.models';

// ---------------------------------------------------------------------------
// Minimal ApiService stub.
// getTariffScenarios / getFinancialYears return NEVER so their subscription
// callbacks never fire and never mutate state inside fixture.detectChanges().
// ---------------------------------------------------------------------------
function buildApiStub() {
  const noop = vi.fn(() => NEVER);
  return {
    getTariffScenarios: () => NEVER,
    getFinancialYears: () => NEVER,
    getTariffScenario: noop,
    getComparisonSnapshot: noop,
    getWaterProjectBudget: noop,
    getElectricityProjectBudget: noop,
    getSanitationProjectBudget: noop,
    getRefuseProjectBudget: noop,
    getPropertyRatesProjectBudget: noop,
    createTariffScenario: noop,
    updateTariffScenario: noop,
    deleteTariffScenario: noop,
    submitScenario: noop,
    approveScenario: noop,
    compareScenarios: noop,
    pushScenarioToDraft: noop,
    archiveScenario: noop,
    rejectScenario: noop,
  };
}

// ---------------------------------------------------------------------------
// Minimal TariffScenario – satisfies the *ngIf="selectedScenario" wrapper
// that gates the entire detail view, including the snapshot table.
// ---------------------------------------------------------------------------
const STUB_SCENARIO: TariffScenario = {
  id: 1,
  name: 'Test Scenario',
  description: null,
  financialYearId: 1,
  financialYear: '2025/26',
  status: 'Draft',
  baseIncreasePercentage: 5,
  justification: null,
  createdBy: 'test',
  createdOn: '2025-07-01T00:00:00',
  approvedBy: null,
  approvedOn: null,
  lines: [],
  serviceIncreases: [],
};

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------
function makeSnapshot(
  lines: ScenarioComparisonSnapshot['lines'],
): ScenarioComparisonSnapshot {
  return {
    id: 1,
    tariffScenarioId: 1,
    snapshotOn: '2025-07-01T08:00:00',
    snapshotBy: 'test-user',
    baseIncreasePercentage: 5,
    totalCurrentRevenue: lines.reduce((s, l) => s + l.currentRevenue, 0),
    totalProjectedRevenue: lines.reduce((s, l) => s + l.projectedRevenue, 0),
    totalVariance: 0,
    totalVariancePercent: 0,
    materialShiftCount: 0,
    lines,
  };
}

function cellText(row: HTMLTableRowElement, colIndex: number): string {
  return (row.cells[colIndex]?.textContent ?? '').trim();
}

// Column order: Service | Current Rate | Projected Rate |
//               Current Basic Charge | Projected Basic Charge | ...
const COL = {
  service: 0,
  currentRate: 1,
  projectedRate: 2,
  currentBasic: 3,
  projectedBasic: 4,
} as const;

// ---------------------------------------------------------------------------
// Test suite
// ---------------------------------------------------------------------------
describe('ScenariosPage – snapshot table basic charge columns', () => {
  let fixture: ComponentFixture<ScenariosPage>;
  let component: ScenariosPage;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ScenariosPage],
      providers: [{ provide: ApiService, useValue: buildApiStub() }],
    })
      .overrideComponent(ScenariosPage, {
        set: { changeDetection: ChangeDetectionStrategy.Default },
      })
      .compileComponents();

    fixture = TestBed.createComponent(ScenariosPage);
    component = fixture.componentInstance;
    // Intentionally do NOT call fixture.detectChanges() here.
    // Each test sets component state before the first detectChanges() call so
    // the initial render already has the correct values; no second mutation
    // occurs between Angular's render pass and its no-changes check pass,
    // which would otherwise cause NG0100.
  });

  // Sets state then triggers the single detectChanges(); returns snapshot rows.
  function renderSnapshot(lines: ScenarioComparisonSnapshot['lines']): HTMLTableRowElement[] {
    component.selectedScenario = STUB_SCENARIO; // unlocks *ngIf="selectedScenario"
    component.comparisonSnapshot = makeSnapshot(lines);
    fixture.detectChanges(); // ngOnInit fires here; NEVER stubs emit nothing
    return Array.from(
      fixture.nativeElement.querySelectorAll('table.data-table tbody tr'),
    ) as HTMLTableRowElement[];
  }

  // -------------------------------------------------------------------------
  // Case A: zero unit rate, non-zero basic charge (Sanitation / Refuse)
  // -------------------------------------------------------------------------
  it('shows R 0 in rate columns and the correct amount in basic-charge columns when unit rate is zero', () => {
    const rows = renderSnapshot([
      {
        id: 1,
        serviceCategoryId: 5,
        serviceCategoryName: 'Sanitation',
        currentUnitRate: 0,
        projectedUnitRate: 0,
        currentBasicCharge: 145_000,
        projectedBasicCharge: 152_250,
        currentRevenue: 1_740_000,
        projectedRevenue: 1_827_000,
        varianceAmount: 87_000,
        variancePercent: 5,
        isMaterialShift: false,
      },
    ]);

    expect(rows).toHaveLength(1);
    const row = rows[0];

    expect(cellText(row, COL.service)).toContain('Sanitation');
    // formatCurrency(0) === 'R 0'
    expect(cellText(row, COL.currentRate)).toBe('R 0');
    expect(cellText(row, COL.projectedRate)).toBe('R 0');
    // 145 000 → 'R 145K',  152 250 → 'R 152K'
    expect(cellText(row, COL.currentBasic)).toBe('R 145K');
    expect(cellText(row, COL.projectedBasic)).toBe('R 152K');
  });

  // -------------------------------------------------------------------------
  // Case B: both unit rate and basic charge non-zero (Water)
  // -------------------------------------------------------------------------
  it('shows correct values in both rate and basic-charge columns when both are non-zero', () => {
    const rows = renderSnapshot([
      {
        id: 2,
        serviceCategoryId: 3,
        serviceCategoryName: 'Water',
        currentUnitRate: 12_500,
        projectedUnitRate: 13_125,
        currentBasicCharge: 85_000,
        projectedBasicCharge: 89_250,
        currentRevenue: 5_200_000,
        projectedRevenue: 5_460_000,
        varianceAmount: 260_000,
        variancePercent: 5,
        isMaterialShift: false,
      },
    ]);

    expect(rows).toHaveLength(1);
    const row = rows[0];

    expect(cellText(row, COL.service)).toContain('Water');
    // 12 500 → 'R 13K',  13 125 → 'R 13K'
    expect(cellText(row, COL.currentRate)).toBe('R 13K');
    expect(cellText(row, COL.projectedRate)).toBe('R 13K');
    // 85 000 → 'R 85K',  89 250 → 'R 89K'
    expect(cellText(row, COL.currentBasic)).toBe('R 85K');
    expect(cellText(row, COL.projectedBasic)).toBe('R 89K');
  });

  // -------------------------------------------------------------------------
  // Case C: mixed snapshot – one zero-rate service + one dual-charge service.
  // Verifies column alignment across multiple rows.
  // -------------------------------------------------------------------------
  it('renders each row independently with the correct column values in a mixed-service snapshot', () => {
    const rows = renderSnapshot([
      {
        id: 1,
        serviceCategoryId: 6,
        serviceCategoryName: 'Refuse Removal',
        currentUnitRate: 0,
        projectedUnitRate: 0,
        currentBasicCharge: 200_000,
        projectedBasicCharge: 210_000,
        currentRevenue: 2_400_000,
        projectedRevenue: 2_520_000,
        varianceAmount: 120_000,
        variancePercent: 5,
        isMaterialShift: false,
      },
      {
        id: 2,
        serviceCategoryId: 1,
        serviceCategoryName: 'Electricity',
        currentUnitRate: 1_800_000,
        projectedUnitRate: 1_890_000,
        currentBasicCharge: 50_000,
        projectedBasicCharge: 52_500,
        currentRevenue: 18_000_000,
        projectedRevenue: 18_900_000,
        varianceAmount: 900_000,
        variancePercent: 5,
        isMaterialShift: false,
      },
    ]);

    expect(rows).toHaveLength(2);

    // Row 0 – Refuse Removal: zero unit rate, basic charge only
    const refuseRow = rows[0];
    expect(cellText(refuseRow, COL.service)).toContain('Refuse Removal');
    expect(cellText(refuseRow, COL.currentRate)).toBe('R 0');
    expect(cellText(refuseRow, COL.projectedRate)).toBe('R 0');
    expect(cellText(refuseRow, COL.currentBasic)).toBe('R 200K');
    expect(cellText(refuseRow, COL.projectedBasic)).toBe('R 210K');

    // Row 1 – Electricity: both unit rate and basic charge present
    const elecRow = rows[1];
    expect(cellText(elecRow, COL.service)).toContain('Electricity');
    // 1 800 000 → 'R 1.8M',  1 890 000 → 'R 1.9M'
    expect(cellText(elecRow, COL.currentRate)).toBe('R 1.8M');
    expect(cellText(elecRow, COL.projectedRate)).toBe('R 1.9M');
    // 50 000 → 'R 50K',  52 500 → 'R 53K'
    expect(cellText(elecRow, COL.currentBasic)).toBe('R 50K');
    expect(cellText(elecRow, COL.projectedBasic)).toBe('R 53K');
  });
});
