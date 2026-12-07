/**
 * Spec: Project-budget panels — loading-error state rendering
 *
 * Verifies that the water, electricity, and sanitation project-budget panels
 * in the scenario detail view correctly surface a failure rather than silently
 * leaving the panel in a permanent loading state when the API returns 500.
 *
 * Confirmed behaviours per panel:
 *  1. 500 response → loading flag clears, error flag is set, and the
 *     ".wpb-load-error" div is rendered in the template.
 *  2. 200 response → loading flag clears, data is stored, error div absent.
 *  3. Calling viewScenario a second time resets the error flag before the new
 *     request is made (so a retry can recover).
 *
 * Runner: @angular/build:unit-test with vitest (ng test).
 * Async model: flushPromises() drains microtasks after req.flush() so the
 * component's RxJS subscribe/error callbacks have run before assertions.
 */

import { TestBed, ComponentFixture } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ChangeDetectorRef, NO_ERRORS_SCHEMA } from '@angular/core';
import { ScenariosPage as ScenariosPageComponent } from './scenarios.page';
import { ApiService } from '../../../core/services/api.service';

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/** Drain the microtask queue so RxJS subscribe/error callbacks run after req.flush(). */
const flushPromises = () => new Promise<void>(resolve => setTimeout(resolve, 0));

/** Minimal TariffScenario stub — just enough for the template's status badge. */
const STUB_SCENARIO = {
  id: 99,
  name: 'Test',
  status: 'Draft',
  baseIncreasePercentage: 0,
  financialYear: '2026/27',
};

/** Minimal project-budget fixture. */
const STUB_BUDGET = {
  scoaVersion: '6.4',
  matchedScoaCodes: 3,
  matchedProjectItems: 2,
  year1: 1_000_000,
  year2: 1_050_000,
  year3: 1_100_000,
  items: [],
};

// URL patterns for each panel
const WATER_RE       = /tariff-scenarios\/\d+\/water-project-budget/;
const ELECTRICITY_RE = /tariff-scenarios\/\d+\/electricity-project-budget/;
const SANITATION_RE  = /tariff-scenarios\/\d+\/sanitation-project-budget/;
const SNAPSHOT_RE    = /tariff-scenarios\/\d+\/comparison-snapshot/;
const SCENARIO_RE    = /tariff-scenarios\/\d+$/;

// ---------------------------------------------------------------------------
// Shared test-bed setup
// ---------------------------------------------------------------------------

function setupTestBed() {
  return TestBed.configureTestingModule({
    imports: [ScenariosPageComponent],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      ApiService,
      { provide: ChangeDetectorRef, useValue: { detectChanges: () => {} } },
    ],
    schemas: [NO_ERRORS_SCHEMA],
  }).compileComponents();
}

function createFixture(): ComponentFixture<ScenariosPageComponent> {
  const fixture = TestBed.createComponent(ScenariosPageComponent);
  fixture.detectChanges(); // ngOnInit
  return fixture;
}

// ---------------------------------------------------------------------------
// Flush helpers
// ---------------------------------------------------------------------------

/**
 * Flush the first pending request whose URL matches `pattern`.
 * Extra requests for the same pattern are flushed with 200/{}.
 */
function flushOne(
  http: HttpTestingController,
  pattern: RegExp,
  opts: { status: number; body?: unknown },
) {
  const reqs = http.match(r => pattern.test(r.url));
  if (!reqs.length) {
    throw new Error(`No pending request matched ${pattern}`);
  }
  const [req, ...rest] = reqs;
  if (opts.status === 200) {
    req.flush(opts.body ?? {}, { status: 200, statusText: 'OK' });
  } else {
    req.flush({ message: 'Server error' }, {
      status: opts.status,
      statusText: 'Internal Server Error',
    });
  }
  rest.forEach(r => r.flush({}, { status: 200, statusText: 'OK' }));
}

/**
 * Flush all remaining pending requests so http.verify() passes.
 *
 * - Scenario detail → STUB_SCENARIO (template needs id, status, etc.)
 * - Comparison snapshot → 404  (avoids template trying to render snapshot.lines)
 * - Everything else → 200/[]
 */
function flushRemaining(http: HttpTestingController) {
  http.match(() => true).forEach(r => {
    if (SCENARIO_RE.test(r.request.url)) {
      r.flush(STUB_SCENARIO, { status: 200, statusText: 'OK' });
    } else if (SNAPSHOT_RE.test(r.request.url)) {
      r.flush({ message: 'Not Found' }, { status: 404, statusText: 'Not Found' });
    } else {
      r.flush([], { status: 200, statusText: 'OK' });
    }
  });
}

// ---------------------------------------------------------------------------
// Water project-budget panel
// ---------------------------------------------------------------------------

describe('ScenariosPageComponent — water project-budget panel', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await setupTestBed();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('clears the loading flag, sets waterBudgetLoadError, and renders the error div on a 500 response', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    flushOne(http, WATER_RE, { status: 500 });
    flushRemaining(http);
    await flushPromises();
    fixture.detectChanges();

    expect(comp.waterBudgetLoading).toBe(false);
    expect(comp.waterBudgetLoadError).toBe(true);
    expect(comp.waterProjectBudget).toBeNull();

    const el: HTMLElement = fixture.nativeElement;
    const errorDivs = el.querySelectorAll('.wpb-load-error');
    const waterError = Array.from(errorDivs).some(d =>
      d.textContent?.includes('Water project budget')
    );
    expect(waterError).toBe(true);
  });

  it('clears the loading flag, stores data, and does not render the error div on a 200 response', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    flushOne(http, WATER_RE, { status: 200, body: STUB_BUDGET });
    flushRemaining(http);
    await flushPromises();
    fixture.detectChanges();

    expect(comp.waterBudgetLoading).toBe(false);
    expect(comp.waterBudgetLoadError).toBe(false);
    expect(comp.waterProjectBudget).toEqual(STUB_BUDGET);

    const el: HTMLElement = fixture.nativeElement;
    const errorDivs = Array.from(el.querySelectorAll('.wpb-load-error'));
    const waterError = errorDivs.some(d => d.textContent?.includes('Water project budget'));
    expect(waterError).toBe(false);
  });

  it('resets waterBudgetLoadError when viewScenario is called a second time', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;

    // First call — API fails.
    comp.viewScenario(99);
    flushOne(http, WATER_RE, { status: 500 });
    flushRemaining(http);
    await flushPromises();
    expect(comp.waterBudgetLoadError).toBe(true);

    // Second call — error flag resets synchronously, then API succeeds.
    comp.viewScenario(99);
    expect(comp.waterBudgetLoadError).toBe(false);
    flushOne(http, WATER_RE, { status: 200, body: STUB_BUDGET });
    flushRemaining(http);
    await flushPromises();
    expect(comp.waterBudgetLoadError).toBe(false);
  });
});

// ---------------------------------------------------------------------------
// Electricity project-budget panel
// ---------------------------------------------------------------------------

describe('ScenariosPageComponent — electricity project-budget panel', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await setupTestBed();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('clears the loading flag, sets electricityBudgetLoadError, and renders the error div on a 500 response', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    flushOne(http, ELECTRICITY_RE, { status: 500 });
    flushRemaining(http);
    await flushPromises();
    fixture.detectChanges();

    expect(comp.electricityBudgetLoading).toBe(false);
    expect(comp.electricityBudgetLoadError).toBe(true);
    expect(comp.electricityProjectBudget).toBeNull();

    const el: HTMLElement = fixture.nativeElement;
    const errorDivs = el.querySelectorAll('.wpb-load-error');
    const elecError = Array.from(errorDivs).some(d =>
      d.textContent?.includes('Electricity project budget')
    );
    expect(elecError).toBe(true);
  });

  it('clears the loading flag, stores data, and does not render the error div on a 200 response', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    flushOne(http, ELECTRICITY_RE, { status: 200, body: STUB_BUDGET });
    flushRemaining(http);
    await flushPromises();
    fixture.detectChanges();

    expect(comp.electricityBudgetLoading).toBe(false);
    expect(comp.electricityBudgetLoadError).toBe(false);
    expect(comp.electricityProjectBudget).toEqual(STUB_BUDGET);

    const el: HTMLElement = fixture.nativeElement;
    const errorDivs = Array.from(el.querySelectorAll('.wpb-load-error'));
    const elecError = errorDivs.some(d => d.textContent?.includes('Electricity project budget'));
    expect(elecError).toBe(false);
  });

  it('resets electricityBudgetLoadError when viewScenario is called a second time', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;

    // First call — API fails.
    comp.viewScenario(99);
    flushOne(http, ELECTRICITY_RE, { status: 500 });
    flushRemaining(http);
    await flushPromises();
    expect(comp.electricityBudgetLoadError).toBe(true);

    // Second call — error flag resets synchronously, then API succeeds.
    comp.viewScenario(99);
    expect(comp.electricityBudgetLoadError).toBe(false);
    flushOne(http, ELECTRICITY_RE, { status: 200, body: STUB_BUDGET });
    flushRemaining(http);
    await flushPromises();
    expect(comp.electricityBudgetLoadError).toBe(false);
  });
});

// ---------------------------------------------------------------------------
// Sanitation project-budget panel
// ---------------------------------------------------------------------------

describe('ScenariosPageComponent — sanitation project-budget panel', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await setupTestBed();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('clears the loading flag, sets sanitationBudgetLoadError, and renders the error div on a 500 response', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    flushOne(http, SANITATION_RE, { status: 500 });
    flushRemaining(http);
    await flushPromises();
    fixture.detectChanges();

    expect(comp.sanitationBudgetLoading).toBe(false);
    expect(comp.sanitationBudgetLoadError).toBe(true);
    expect(comp.sanitationProjectBudget).toBeNull();

    const el: HTMLElement = fixture.nativeElement;
    const errorDivs = el.querySelectorAll('.wpb-load-error');
    const sanError = Array.from(errorDivs).some(d =>
      d.textContent?.includes('Sanitation project budget')
    );
    expect(sanError).toBe(true);
  });

  it('clears the loading flag, stores data, and does not render the error div on a 200 response', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;
    comp.viewScenario(99);

    flushOne(http, SANITATION_RE, { status: 200, body: STUB_BUDGET });
    flushRemaining(http);
    await flushPromises();
    fixture.detectChanges();

    expect(comp.sanitationBudgetLoading).toBe(false);
    expect(comp.sanitationBudgetLoadError).toBe(false);
    expect(comp.sanitationProjectBudget).toEqual(STUB_BUDGET);

    const el: HTMLElement = fixture.nativeElement;
    const errorDivs = Array.from(el.querySelectorAll('.wpb-load-error'));
    const sanError = errorDivs.some(d => d.textContent?.includes('Sanitation project budget'));
    expect(sanError).toBe(false);
  });

  it('resets sanitationBudgetLoadError when viewScenario is called a second time', async () => {
    const fixture = createFixture();
    const comp = fixture.componentInstance;

    // First call — API fails.
    comp.viewScenario(99);
    flushOne(http, SANITATION_RE, { status: 500 });
    flushRemaining(http);
    await flushPromises();
    expect(comp.sanitationBudgetLoadError).toBe(true);

    // Second call — error flag resets synchronously, then API succeeds.
    comp.viewScenario(99);
    expect(comp.sanitationBudgetLoadError).toBe(false);
    flushOne(http, SANITATION_RE, { status: 200, body: STUB_BUDGET });
    flushRemaining(http);
    await flushPromises();
    expect(comp.sanitationBudgetLoadError).toBe(false);
  });
});
