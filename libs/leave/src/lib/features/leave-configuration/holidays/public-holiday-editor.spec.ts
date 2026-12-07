import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';

import { buttonWithText, chooseRadio, selectOption, typeInto } from '../types/leave-types.testing';
import { PublicHolidayEditorPage, toHistoryRow } from './public-holiday-editor';
import { LEAP_DAY_MESSAGE, PublicHoliday } from './public-holidays.models';
import { holiday } from './public-holidays.testing';

describe('PublicHolidayEditorPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<PublicHolidayEditorPage>;
  let page: HTMLElement;

  async function create(params: { id?: string; edit?: boolean } = {}): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [PublicHolidayEditorPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: {
              paramMap: convertToParamMap(params.id ? { id: params.id } : {}),
              queryParamMap: convertToParamMap(params.edit ? { edit: '1' } : {}),
            },
          },
        },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PublicHolidayEditorPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  async function loadHoliday(value: PublicHoliday, edit = false): Promise<void> {
    await create({ id: String(value.id), edit });
    http.expectOne(`/api/leave/public-holidays/${value.id}`).flush(value);
    await render();
  }

  function dialogText(): string {
    return document.querySelector('app-confirm-dialog')?.textContent ?? '';
  }

  async function confirmDialog(): Promise<void> {
    await render();
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();
  }

  async function fillNew(
    description: string,
    day: string,
    month: string,
    year: string,
  ): Promise<void> {
    typeInto(page, 'description', description);
    selectOption(page, 'month', month);
    fixture.detectChanges();
    selectOption(page, 'day', day);
    typeInto(page, 'yearFrom', year);
    await render();
  }

  function submit(): void {
    page.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit'));
  }

  afterEach(() => {
    http?.verify();
    document
      .querySelectorAll('.cdk-overlay-container')
      .forEach((element) => (element.innerHTML = ''));
  });

  it('creates a recurring holiday as every year from the chosen year', async () => {
    await create();
    await fillNew('Founders Day', '7', 'March', '2099');
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    submit();
    await render();

    const request = http.expectOne('/api/leave/public-holidays');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({
      description: 'Founders Day',
      month: 3,
      day: 7,
      yearFrom: 2099,
      yearTo: 9999,
      enabled: true,
    });
    request.flush(holiday({ id: 40 }));
  });

  it('warns before saving a change to past holiday dates and confirms it explicitly', async () => {
    await create();
    await fillNew('Founders Day', '7', 'March', '2000');
    chooseRadio(page, 'Only in');
    await render();

    submit();
    await render();
    expect(dialogText()).toContain('Change past public holidays?');
    expect(dialogText()).toContain('07/03/2000');
    expect(dialogText()).toContain('not recalculated');
    await confirmDialog();

    const request = http.expectOne('/api/leave/public-holidays');
    expect(request.request.body).toMatchObject({
      yearFrom: 2000,
      yearTo: 2000,
      confirmHistoricalChange: true,
    });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    request.flush(holiday({ id: 41 }));
  });

  it('explains that 29 February needs a leap Year From', async () => {
    await create();
    await fillNew('Leap Day', '29', 'February', '2099');

    submit();
    await render();

    expect(page.textContent).toContain(LEAP_DAY_MESSAGE);
    http.expectNone('/api/leave/public-holidays');
  });

  it('opens read-only with upcoming dates including the observed Monday', async () => {
    await loadHoliday(holiday());

    expect(page.textContent).toContain('Read-only');
    expect(page.querySelector<HTMLInputElement>('#description')!.disabled).toBe(true);
    const upcoming = page.querySelector('.upcoming')!.textContent ?? '';
    expect(upcoming).toContain('10/08/2026');
    expect(upcoming).toContain('Observed Monday');
    expect(buttonWithText(page, 'End After Year')).toBeTruthy();
  });

  it('ends a recurring holiday after a chosen year by setting Year To', async () => {
    await loadHoliday(holiday());

    buttonWithText(page, 'End After Year').click();
    await render();
    const input = document.querySelector<HTMLInputElement>('#lastYear')!;
    input.value = '2030';
    input.dispatchEvent(new Event('input'));
    document
      .querySelector<HTMLButtonElement>('app-end-holiday-dialog button[type="submit"]')!
      .click();
    await render();

    const request = http.expectOne('/api/leave/public-holidays/6');
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toMatchObject({
      yearFrom: 1900,
      yearTo: 2030,
      version: 638950000000000000,
    });
    request.flush(holiday({ yearTo: '2030', yearToValue: 2030, applicability: '1900 to 2030' }));
    await render();
    expect(page.textContent).toContain('1900 to 2030');
  });

  it('asks for confirmation when the server reports a past-date change, then resubmits', async () => {
    await loadHoliday(holiday({ yearFrom: '2099', yearFromValue: 2099 }), true);
    typeInto(page, 'description', 'Renamed');
    await render();

    submit();
    await confirmDialog(); // ordinary update confirmation
    http
      .expectOne('/api/leave/public-holidays/6')
      .flush(
        { errors: { confirmHistoricalChange: ['Server says past dates change.'] } },
        { status: 400, statusText: 'Bad Request' },
      );
    await render();

    expect(dialogText()).toContain('Server says past dates change.');
    await confirmDialog();
    const retry = http.expectOne('/api/leave/public-holidays/6');
    expect(retry.request.body).toMatchObject({
      description: 'Renamed',
      confirmHistoricalChange: true,
    });
    retry.flush(holiday({ description: 'Renamed' }));
  });

  it('shows a conflict with a reload action', async () => {
    await loadHoliday(holiday({ yearFrom: '2099', yearFromValue: 2099 }), true);
    typeInto(page, 'description', 'Renamed');
    await render();

    submit();
    await confirmDialog();
    http
      .expectOne('/api/leave/public-holidays/6')
      .flush(
        { title: 'This public holiday was changed by another user.' },
        { status: 409, statusText: 'Conflict' },
      );
    await render();

    const popup = document.querySelector<HTMLElement>('app-message-dialog')!;
    expect(popup.textContent).toContain('This public holiday was changed by another user.');
    buttonWithText(popup, 'Reload').click();
    await render();
    http.expectOne('/api/leave/public-holidays/6').flush(holiday());
  });

  it('marks a stored record whose year range needs correction', async () => {
    await loadHoliday(
      holiday({
        yearTo: null,
        yearFromValue: null,
        yearToValue: null,
        applicability: 'Needs correction',
        rangeIssue: 'Year To is missing.',
        upcoming: [],
      }),
    );

    expect(page.textContent).toContain(
      'The stored year range needs correction: Year To is missing.',
    );
    expect(page.textContent).toContain('Needs correction');
    expect(page.textContent).not.toContain('End After Year');
  });

  it('labels a baseline as observed by V2 rather than changed by the user', () => {
    const row = toHistoryRow({
      id: 1,
      changeType: 'Baseline',
      effectiveDate: '2026-10-15',
      changedBy: null,
      changedByName: null,
      recordedBy: 42,
      recordedByName: 'Test User',
      changedDate: '2026-10-15T09:30:15Z',
      isBaseline: true,
      note: 'The effective date and time show when V2 observed this state.',
      changes: [],
    });

    expect(row.changedBy).toBeNull();
    expect(row.changedByLabel).toBe("Not recorded (observed by V2 during Test User's save)");
    expect(row.note).toContain('observed');
  });
});
