/**
 * Spec: Comparison Snapshot panel — empty-state and error-state rendering
 *
 * Verifies that the snapshot panel in the scenario detail view shows:
 *  1. The "No comparison snapshot yet" info banner when the API returns 404
 *     (i.e. the scenario has never been pushed to draft).
 *  2. An error message (not the empty-state banner) when the API returns a
 *     non-404 error such as 500.
 *  3. The snapshot data when the API returns 200.
 *
 * Test runner: @angular/build:unit-test (Vitest, jsdom).
 * Run with: npx ng test --watch=false
 */

import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ChangeDetectionStrategy, NO_ERRORS_SCHEMA } from '@angular/core';
import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { ScenariosPage as ScenariosPageComponent } from './scenarios.page';
import { ApiService } from '../../../core/services/api.service';
import {
  ScenarioComparisonSnapshot,
  TariffScenario,
} from '../../../core/models/budget.models';

// ---------------------------------------------------------------------------
// Stubs
// ---------------------------------------------------------------------------

const SNAPSHOT_URL_RE = /tariff-scenarios\/(\d+)\/comparison-snapshot/;

// URL ends with /<id> — distinguishes getTariffScenario from sub-resource
// endpoints (water-project-budget, comparison-snapshot, etc.)
const SCENARIO_DETAIL_URL_RE = /tariff-scenarios\/\d+$/;

const STUB_SCENARIO: TariffScenario = {
  id: 99,
  name: 'Stub Scenario',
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

function makeSnapshot(overrides: Partial<ScenarioComparisonSnapshot> = {}): ScenarioComparisonSnapshot {
  return {
    id: 1,
    tariffScenarioId: 99,
    snapshotOn: '2026-07-01T10:00:00',
    snapshotBy: 'Jane Officer',
    baseIncreasePercentage: 5,
    totalCurrentRevenue: 1_000_000,
    totalProjectedRevenue: 1_050_000,
    totalVariance: 50_000,
    totalVariancePercent: 5,
    materialShiftCount: 0,
    lines: [],
    ...overrides,
  };
}

// ---------------------------------------------------------------------------
// Suite
// ---------------------------------------------------------------------------

describe('ScenariosPageComponent — comparison snapshot panel', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ScenariosPageComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        ApiService,
      ],
      schemas: [NO_ERRORS_SCHEMA],
    })
      .overrideComponent(ScenariosPageComponent, {
        set: { changeDetection: ChangeDetectionStrategy.Default },
      })
      .compileComponents();

    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
  });

  // ---------------------------------------------------------------------------
  // Flush every pending request that is not the snapshot endpoint.
  //
  // URL shapes (all prefixed with /api/billing/):
  //   tariff-scenarios            → getTariffScenarios()  needs []
  //   tariff-scenarios/99         → getTariffScenario(id) needs STUB_SCENARIO
  //   tariff-scenarios/99/...     → budget sub-resources  null is fine
  //   /api/financialyears         → getFinancialYears()   needs []
  // ---------------------------------------------------------------------------
  function absorbOtherRequests(): void {
    http.match(req => !SNAPSHOT_URL_RE.test(req.url)).forEach(req => {
      const url = req.request.url;
      if (SCENARIO_DETAIL_URL_RE.test(url)) {
        // getTariffScenario(id) — template reads .status.toLowerCase()
        req.flush(STUB_SCENARIO, { status: 200, statusText: 'OK' });
      } else if (/tariff-scenarios$/.test(url) || /financialyears/.test(url)) {
        // getTariffScenarios() / getFinancialYears() — subscriptions iterate the result
        req.flush([], { status: 200, statusText: 'OK' });
      } else {
        // Budget sub-resources — component guards with *ngIf, null is safe
        req.flush(null, { status: 200, statusText: 'OK' });
      }
    });
  }

  function flushSnapshotRequest(
    scenarioId: number,
    response: { status: number; body?: ScenarioComparisonSnapshot },
  ): void {
    const reqs = http.match(req => SNAPSHOT_URL_RE.test(req.url));
    const req = reqs.find(r => r.request.url.includes(`tariff-scenarios/${scenarioId}/`));
    if (!req) {
      throw new Error(`No pending request matched tariff-scenarios/${scenarioId}/comparison-snapshot`);
    }
    if (response.status === 200 && response.body) {
      req.flush(response.body, { status: 200, statusText: 'OK' });
    } else {
      req.flush(
        { message: `No comparison snapshot found for scenario ${scenarioId}.` },
        { status: response.status, statusText: response.status === 404 ? 'Not Found' : 'Internal Server Error' },
      );
    }
  }

  // ---------------------------------------------------------------------------

  it('shows the "No comparison snapshot yet" banner when the API returns 404', () => {
    const fixture = TestBed.createComponent(ScenariosPageComponent);
    fixture.detectChanges();

    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    absorbOtherRequests();
    flushSnapshotRequest(99, { status: 404 });

    expect(comp.snapshotLoading).toBe(false);
    expect(comp.comparisonSnapshot).toBeNull();
    expect(comp.snapshotLoadError).toBe(false);
  });

  it('shows an error state (not the empty-state banner) when the API returns 500', () => {
    const fixture = TestBed.createComponent(ScenariosPageComponent);
    fixture.detectChanges();

    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    absorbOtherRequests();
    flushSnapshotRequest(99, { status: 500 });

    expect(comp.snapshotLoading).toBe(false);
    expect(comp.comparisonSnapshot).toBeNull();
    expect(comp.snapshotLoadError).toBe(true);
  });

  it('shows snapshot data and clears error flags when the API returns 200', () => {
    const fixture = TestBed.createComponent(ScenariosPageComponent);
    fixture.detectChanges();

    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    absorbOtherRequests();
    const snapshot = makeSnapshot();
    flushSnapshotRequest(99, { status: 200, body: snapshot });

    expect(comp.snapshotLoading).toBe(false);
    expect(comp.comparisonSnapshot).toEqual(snapshot);
    expect(comp.snapshotLoadError).toBe(false);
  });

  it('resets snapshotLoadError when viewScenario is called a second time', () => {
    const fixture = TestBed.createComponent(ScenariosPageComponent);
    fixture.detectChanges();

    const comp = fixture.componentInstance;

    // First call — API fails with 500.
    comp.viewScenario(99);
    absorbOtherRequests();
    flushSnapshotRequest(99, { status: 500 });
    expect(comp.snapshotLoadError).toBe(true);

    // Second call — API now returns 404 (scenario has no snapshot yet).
    comp.viewScenario(99);
    absorbOtherRequests();
    flushSnapshotRequest(99, { status: 404 });

    expect(comp.snapshotLoadError).toBe(false);
    expect(comp.comparisonSnapshot).toBeNull();
  });
});
