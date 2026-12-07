import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { LegacyConversionPage } from './legacy-conversion';
import { ConversionPreview, PlannedLeaveType } from './legacy-conversion.models';
import { LegacyConversionService } from './legacy-conversion.service';

const BASE = '/api/leave/legacy-conversion';

function type(id: number, name: string, overrides: Partial<PlannedLeaveType> = {}): PlannedLeaveType {
  return {
    absenceTypeId: id,
    legacyName: name,
    canConvert: true,
    reasons: [],
    warnings: [],
    description: name,
    classification: 'Annual Leave',
    startDate: '2026-07-01',
    endDate: null,
    settings: [{ label: 'Leave Base Type', value: 'Working Days' }],
    rules: [
      {
        priority: 1,
        description: name,
        servicePeriod: '0 months onwards',
        accrual: '2 days, Monthly',
        maxAccumulation: '48',
        forfeit: 'No',
        paymentType: 'Full Pay',
        paymentNeedsCheck: false,
        commitment: 'Yes',
        startDate: '2026-07-01',
        endDate: null,
        warnings: [],
      },
    ],
    skippedRules: [],
    ...overrides,
  };
}

const PREVIEW: ConversionPreview = {
  leaveStartDate: '2026-07-01',
  notes: ['Every converted Leave Type starts on the Leave Start Date.'],
  leaveTypes: [
    type(2, 'Annual Leave 24 Days'),
    type(4, 'Sick Leave', {
      classification: 'Sick Leave',
      rules: [{ ...type(4, 'Sick Leave 80').rules[0], paymentType: 'No Pay', paymentNeedsCheck: true, warnings: ['The legacy payment type is No Pay; check it.'] }],
    }),
    type(22, 'Long Service 25 Yrs', {
      canConvert: false,
      reasons: ['It ended on 30/06/2023, before the Leave Start Date (01/07/2026).'],
      description: null,
      rules: [],
      settings: [],
    }),
  ],
  schemes: [
    {
      legacySchemeId: 4,
      legacyName: 'Permanent Employees 24',
      canConvert: true,
      reasons: [],
      warnings: [],
      description: 'Permanent Employees 24',
      conditionOfService: 'SALGBC – Bargaining Council Agreement',
      startDate: '2026-07-01',
      endDate: null,
      links: [
        { absenceTypeId: 2, name: 'Annual Leave 24 Days', leaveTypeCanConvert: true },
        { absenceTypeId: 4, name: 'Sick Leave', leaveTypeCanConvert: true },
        { absenceTypeId: 22, name: 'Long Service 25 Yrs', leaveTypeCanConvert: false },
      ],
    },
  ],
};

describe('LegacyConversionPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LegacyConversionPage>;
  let page: HTMLElement;
  const confirmed = { value: true };

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LegacyConversionPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MatDialog, useValue: { open: vi.fn(() => ({ afterClosed: () => of(confirmed.value) })) } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LegacyConversionPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  async function loadPreview(): Promise<void> {
    http.expectOne(`${BASE}/status`).flush({ available: true, reason: null, leaveStartDate: '2026-07-01' });
    http.expectOne(`${BASE}/preview`).flush(PREVIEW);
    await render();
  }

  function button(text: string): HTMLButtonElement {
    const found = [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes(text));
    if (!found) throw new Error(`No button "${text}"`);
    return found;
  }

  it('explains why the conversion is not available and does not load a preview', async () => {
    http.expectOne(`${BASE}/status`).flush({
      available: false,
      reason: 'Complete Leave Setup first: switch Enable Leave on and save a Leave Start Date.',
      leaveStartDate: null,
    });
    await render();

    expect(page.textContent).toContain('The legacy conversion is not available');
    expect(page.textContent).toContain('Complete Leave Setup first');
    http.expectNone(`${BASE}/preview`);
  });

  it('preselects everything that can convert and lists what cannot, with the reason', async () => {
    await loadPreview();

    const boxes = page.querySelectorAll<HTMLInputElement>('tbody input[type="checkbox"]');
    expect(boxes.length).toBe(2);
    expect([...boxes].every((box) => box.checked)).toBe(true);
    expect(page.textContent).toContain('Cannot be converted (1)');
    expect(page.textContent).toContain('It ended on 30/06/2023');
    expect(page.textContent).toContain('1 payment type');
  });

  it('drops a scheme link when its Leave Type is unticked, then converts the selection', async () => {
    await loadPreview();
    page.querySelector<HTMLInputElement>('input[aria-label="Convert Sick Leave"]')!.click();
    await render();

    button('Next: Leave Schemes').click();
    await render();
    const dropped = [...page.querySelectorAll('.chip-dropped')].map((chip) => chip.textContent?.trim());
    expect(dropped).toEqual(['Sick Leave', 'Long Service 25 Yrs']);

    button('Next: Review').click();
    await render();
    expect(page.textContent).toContain('Check every Leave Type and Leave Scheme after the conversion');

    button('Convert').click();
    const request = http.expectOne(`${BASE}/convert`);
    expect(request.request.body).toEqual({ absenceTypeIds: [2], schemeIds: [4] });
    request.flush({
      leaveStartDate: '2026-07-01',
      leaveTypes: [{ id: 1, absenceTypeId: 2, description: 'Annual Leave 24 Days', ruleCount: 1 }],
      schemes: [{ id: 1, legacySchemeId: 4, description: 'Permanent Employees 24', linkCount: 1, droppedLinks: ['Sick Leave', 'Long Service 25 Yrs'] }],
      skippedLeaveTypes: 2,
      skippedSchemes: 0,
    });
    await render();

    expect(page.textContent).toContain('Converted 1 Leave Type and 1 Leave Scheme');
    expect(TestBed.inject(LegacyConversionService).available()).toBe(false);
  });

  it('shows why the conversion did not run', async () => {
    await loadPreview();
    button('Next: Leave Schemes').click();
    await render();
    button('Next: Review').click();
    await render();

    button('Convert').click();
    http.expectOne(`${BASE}/convert`).flush(
      { title: 'Leave Types or Leave Schemes already exist in Platinum Leave.' },
      { status: 409, statusText: 'Conflict' },
    );
    await render();

    const popup = vi.mocked(TestBed.inject(MatDialog).open).mock.calls.at(-1)?.[1]?.data as
      | { title?: string; message?: string }
      | undefined;
    expect(popup?.title).toBe('Not converted');
    expect(popup?.message).toContain('already exist in Platinum Leave');
  });
});
