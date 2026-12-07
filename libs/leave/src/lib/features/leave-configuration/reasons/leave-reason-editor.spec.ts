import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';

import { buttonWithText, selectOption, typeInto } from '../types/leave-types.testing';
import { LeaveReasonEditorPage } from './leave-reason-editor';
import { LeaveReason } from './leave-reasons.models';
import { TYPES, reason } from './leave-reasons.testing';

describe('LeaveReasonEditorPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveReasonEditorPage>;
  let page: HTMLElement;

  async function create(params: { id?: string; edit?: boolean } = {}): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [LeaveReasonEditorPage],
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
    fixture = TestBed.createComponent(LeaveReasonEditorPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  async function loadReason(value: LeaveReason, edit = false): Promise<void> {
    await create({ id: String(value.id), edit });
    http.expectOne('/api/leave/reasons/leave-types').flush(TYPES);
    http.expectOne(`/api/leave/reasons/${value.id}`).flush(value);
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

  it('offers only leave types that have not ended and creates a trimmed reason', async () => {
    await create();
    http.expectOne('/api/leave/reasons/leave-types').flush(TYPES);
    await render();

    const options = Array.from(page.querySelectorAll<HTMLOptionElement>('#leaveTypeId option')).map(
      (option) => option.text.trim(),
    );
    expect(options).toEqual(['Select…', 'Annual Leave', 'Sick Leave']);

    selectOption(page, 'leaveTypeId', 'Sick Leave');
    typeInto(page, 'description', '  Doctor visit  ');
    await render();
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    submit();

    const request = http.expectOne('/api/leave/reasons');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({
      leaveTypeId: 69,
      description: 'Doctor visit',
      enabled: true,
    });
    request.flush(reason());
  });

  it('shows the server duplicate message on the description', async () => {
    await create();
    http.expectOne('/api/leave/reasons/leave-types').flush(TYPES);
    await render();
    selectOption(page, 'leaveTypeId', 'Sick Leave');
    typeInto(page, 'description', 'hospital');
    await render();

    submit();
    http.expectOne('/api/leave/reasons').flush(
      {
        errors: {
          description: [
            'A disabled reason "Hospital" already exists for this Leave Type (ID 3). Re-enable it instead of adding a new one.',
          ],
        },
      },
      { status: 400, statusText: 'Bad Request' },
    );
    await render();

    expect(page.textContent).toContain('Re-enable it instead of adding a new one.');
  });

  it('opens read-only and keeps the leave type fixed when editing', async () => {
    await loadReason(reason());

    expect(page.textContent).toContain('Read-only');
    expect(page.querySelector<HTMLInputElement>('#description')!.disabled).toBe(true);

    buttonWithText(page, 'Edit').click();
    await render();

    expect(page.querySelector('select#leaveTypeId')).toBeNull();
    expect(page.querySelector('#leaveTypeId')!.textContent).toContain('Sick Leave');
    expect(page.textContent).toContain('Fixed after creation.');
    expect(page.querySelector<HTMLInputElement>('#description')!.disabled).toBe(false);
  });

  it('disables a reason after confirmation, sending its version and fixed leave type', async () => {
    await loadReason(reason(), true);

    page.querySelector<HTMLInputElement>('mat-checkbox input')!.click();
    await render();
    submit();
    await render();
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();

    const request = http.expectOne('/api/leave/reasons/2');
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toEqual({
      leaveTypeId: 69,
      description: 'Doctor visit',
      enabled: false,
      version: 638950000000000000,
    });
    request.flush(reason({ enabled: false }));
    await render();
    expect(page.textContent).toContain('Disabled');
  });

  it('reports a concurrent change with a reload action', async () => {
    await loadReason(reason(), true);
    typeInto(page, 'description', 'Doctor appointment');
    await render();

    submit();
    await render();
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();
    http
      .expectOne('/api/leave/reasons/2')
      .flush(
        { title: 'This reason was changed by another user.' },
        { status: 409, statusText: 'Conflict' },
      );
    await render();

    const popup = document.querySelector<HTMLElement>('app-message-dialog')!;
    expect(popup.textContent).toContain('This reason was changed by another user.');
    buttonWithText(popup, 'Reload').click();
    await render();
    http.expectOne('/api/leave/reasons/leave-types').flush(TYPES);
    http.expectOne('/api/leave/reasons/2').flush(reason());
  });
});
