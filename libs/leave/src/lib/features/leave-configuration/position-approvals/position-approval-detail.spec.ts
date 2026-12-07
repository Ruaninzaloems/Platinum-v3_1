import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DateAdapter, MAT_DATE_LOCALE, provideNativeDateAdapter } from '@angular/material/core';
import { MatDialog } from '@angular/material/dialog';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, ParamMap, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject, of } from 'rxjs';

import { DayFirstDateAdapter } from '../../../core/dates';
import { PositionApprovalDetailPage } from './position-approval-detail';
import { PositionApprovalDetail } from './position-approvals.models';
import { detail, line, listItem, overview } from './position-approvals.testing';

describe('PositionApprovalDetailPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<PositionApprovalDetailPage>;
  let page: HTMLElement;
  let dialogResult: unknown;
  let params: BehaviorSubject<ParamMap>;

  async function create(data: PositionApprovalDetail = detail()): Promise<void> {
    fixture = TestBed.createComponent(PositionApprovalDetailPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/position-approvals').flush(overview());
    http.expectOne('/api/leave/position-approvals/2').flush(data);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  beforeEach(async () => {
    dialogResult = undefined;
    params = new BehaviorSubject(convertToParamMap({ id: '2' }));
    await TestBed.configureTestingModule({
      imports: [PositionApprovalDetailPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideNativeDateAdapter(),
        { provide: DateAdapter, useClass: DayFirstDateAdapter },
        { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
        { provide: ActivatedRoute, useFactory: () => ({ paramMap: params }) },
        { provide: MatSnackBar, useValue: { open: vi.fn() } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    // Dialogs answer with the value the test sets.
    vi.spyOn(TestBed.inject(MatDialog), 'open').mockImplementation(
      () => ({ afterClosed: () => of(dialogResult) }) as never,
    );
  });

  afterEach(() => http?.verify());

  function button(label: string): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      (b.getAttribute('aria-label') ?? b.textContent ?? '').includes(label),
    )!;
  }

  /** The message of the last pop-up opened (the error pop-up after a refused change). */
  function popupMessage(): string | undefined {
    const calls = vi.mocked(TestBed.inject(MatDialog).open).mock.calls;
    return (calls.at(-1)?.[1]?.data as { message?: string } | undefined)?.message;
  }

  async function reloaded(data: PositionApprovalDetail = detail()): Promise<void> {
    http.expectOne('/api/leave/position-approvals/2').flush(data);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('shows the holder, the Leave roles and the reporting lines, with nothing about Overtime', async () => {
    await create();

    expect(page.textContent).toContain('Manny Manager');
    expect(page.textContent).not.toContain('Overtime');
    expect(page.textContent).toContain('Director Technical (1)');
    expect(page.textContent).toContain('Supervisor Electrical (3)');
    expect(page.textContent).toContain('can also be changed outside Leave');
  });

  it('saves the Leave roles with the version that was opened', async () => {
    await create();

    const approver = page.querySelectorAll<HTMLInputElement>('mat-checkbox input')[1];
    approver.click();
    fixture.detectChanges();
    button('Save Roles').click();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/position-approvals/2/roles' });
    expect(request.request.body).toEqual({ version: 3, isRecommender: true, isApprover: true });
    request.flush({ changeSetId: 'x' });
    await reloaded();
  });

  it('opens another position when a link is followed', async () => {
    await create();

    params.next(convertToParamMap({ id: '3' }));
    http.expectOne('/api/leave/position-approvals/3').flush(detail({ position: listItem({ id: 3, description: 'Supervisor Electrical (3)' }) }));
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('Supervisor Electrical (3)');
  });

  it('shows the server message in a pop-up when the roles changed meanwhile', async () => {
    await create();

    page.querySelectorAll<HTMLInputElement>('mat-checkbox input')[0].click();
    fixture.detectChanges();
    button('Save Roles').click();
    http
      .expectOne({ method: 'PUT', url: '/api/leave/position-approvals/2/roles' })
      .flush({ title: 'The position configuration was changed by someone else after you opened it.' }, { status: 409, statusText: 'Conflict' });
    await reloaded();

    expect(popupMessage()).toContain('changed by someone else');
    expect(page.querySelector('.form-banner-error')).toBeNull();
  });

  it('shows Reports To as view only, even for a line that may be ended or deleted', async () => {
    await create(detail({ reportsTo: [line({ canEnd: true, canDelete: true })] }));

    expect(page.textContent).toContain('Director Technical (1)');
    expect(button('Change Reporting Line')).toBeUndefined();
    expect(page.querySelector('button[aria-label$="to Director Technical (1)"]')).toBeNull();
    // Lines of the positions reporting here keep their actions.
    expect(button('Delete reporting line of Supervisor Electrical (3)')).toBeDefined();
  });

  it('adds a subordinate as a new line only (never moving an existing one)', async () => {
    await create();
    dialogResult = { positionId: 4, effectiveDate: '2026-10-26' };

    button('Add Position').click();

    const request = http.expectOne({ method: 'POST', url: '/api/leave/position-approvals/4/superior' });
    expect(request.request.body).toEqual({
      superiorPositionId: 2,
      effectiveDate: '2026-10-26',
      expectedSuperiorPositionId: null,
      newLineOnly: true,
    });
    request.flush({ changeSetId: 'x' });
    await reloaded();
  });

  it('shows why a position that already reports elsewhere was not added', async () => {
    await create();
    dialogResult = { positionId: 4, effectiveDate: '2026-10-26' };

    button('Add Position').click();
    http
      .expectOne({ method: 'POST', url: '/api/leave/position-approvals/4/superior' })
      .flush(
        { errors: { '': ['Stores Admin Assistant already reports to Logistics Officer. A position reports to one position only.'] } },
        { status: 400, statusText: 'Bad Request' },
      );
    await reloaded();

    expect(popupMessage()).toContain('already reports to Logistics Officer');
  });

  it('deletes a line that starts today after confirmation', async () => {
    await create();
    dialogResult = true;

    button('Delete reporting line of Supervisor Electrical (3)').click();

    const request = http.expectOne({ method: 'POST', url: '/api/leave/position-approvals/reporting-lines/delete' });
    expect(request.request.body).toEqual({
      superiorPositionId: 2,
      subordinatePositionId: 3,
      startDate: '2026-10-26',
      expectedEndDate: null,
    });
    request.flush({ changeSetId: 'x' });
    await reloaded();
  });

  it('hides shared changes when the shared tables cannot be edited', async () => {
    await create(detail({ canEditStructure: false, reportsTo: [line({ canEnd: false })], reportingHere: [] }));

    expect(button('Add Position')).toBeUndefined();
    expect(button('Add Acting Appointment')).toBeUndefined();
    expect(page.querySelector('button[aria-label^="End reporting line"]')).toBeNull();
  });
});
