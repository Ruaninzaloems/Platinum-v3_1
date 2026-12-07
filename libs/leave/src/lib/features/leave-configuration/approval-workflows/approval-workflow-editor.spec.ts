import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject, of } from 'rxjs';

import { ApprovalWorkflowEditorPage } from './approval-workflow-editor';
import { WorkflowDetail } from './approval-workflows.models';
import { SETUP_POSITIONS, approvalOverview, workflowDetail } from './approval-workflows.testing';

describe('ApprovalWorkflowEditorPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<ApprovalWorkflowEditorPage>;
  let page: HTMLElement;

  async function create(id: string, detail?: WorkflowDetail): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [ApprovalWorkflowEditorPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        {
          provide: ActivatedRoute,
          useValue: { paramMap: new BehaviorSubject(convertToParamMap({ id })), snapshot: { queryParamMap: convertToParamMap({}) } },
        },
        { provide: MatSnackBar, useValue: { open: vi.fn() } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    vi.spyOn(TestBed.inject(MatDialog), 'open').mockImplementation(() => ({ afterClosed: () => of('ok') }) as never);
    fixture = TestBed.createComponent(ApprovalWorkflowEditorPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/approval-workflows').flush(approvalOverview());
    http.expectOne('/api/leave/setup/positions').flush(SETUP_POSITIONS);
    if (detail) {
      http.expectOne(`/api/leave/approval-workflows/${detail.id}`).flush(detail);
      http.expectOne(`/api/leave/approval-workflows/history?workflowId=${detail.id}`).flush([
        {
          id: 1,
          changeSetId: 'a',
          transactionType: 'CaptureLeave',
          transactionTypeLabel: 'Capture Leave',
          workflowId: detail.id,
          field: 'Status',
          previousValue: 'Inactive',
          newValue: 'Active',
          changedBy: 17,
          changedByName: 'Thandi Mokoena',
          changedDate: '2026-10-27T08:00:00Z',
        },
      ]);
    }
    await settle();
  }

  afterEach(() => http.verify());

  /** The message of the last pop-up opened. */
  function popupMessage(): string | undefined {
    const calls = vi.mocked(TestBed.inject(MatDialog).open).mock.calls;
    return (calls.at(-1)?.[1]?.data as { message?: string } | undefined)?.message;
  }

  async function settle(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function button(label: string): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) =>
      (b.getAttribute('aria-label') ?? b.textContent ?? '').trim().includes(label),
    )!;
  }

  function type(selector: string, value: string, event = 'input'): void {
    const element = page.querySelector<HTMLInputElement | HTMLSelectElement>(selector)!;
    element.value = value;
    element.dispatchEvent(new Event(event));
    fixture.detectChanges();
  }

  function pickPosition(level: number, search: string): void {
    type(`#levelSearch${level}`, search);
    page.querySelectorAll('app-position-picker')[level - 1].querySelector<HTMLButtonElement>('[role="option"]')!.click();
    fixture.detectChanges();
  }

  it('creates a division workflow with two levels and several positions on a level', async () => {
    await create('new');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    type('#workflowName', 'Electrical Leave Workflow');
    type('#workflowType', 'SelfService', 'change');
    page.querySelector<HTMLInputElement>('input[value="division"]')!.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    type('#workflowDepartment', '10', 'change');
    type('#workflowDivision', '20', 'change');
    pickPosition(1, 'HR Manager');
    pickPosition(1, 'Chief');
    button('Add level').click();
    fixture.detectChanges();
    pickPosition(2, 'Payroll');
    expect(page.textContent).toContain('Casey Finance (acting)');

    button('Save').click();
    const request = http.expectOne((r) => r.method === 'POST' && r.url === '/api/leave/approval-workflows');
    expect(request.request.body).toEqual({
      version: null,
      transactionType: 'SelfService',
      name: 'Electrical Leave Workflow',
      departmentId: 10,
      divisionId: 20,
      levels: [
        { levelNo: 1, positionIds: [101, 102] },
        { levelNo: 2, positionIds: [100] },
      ],
    });
    request.flush({ id: 9, version: 1 }, { status: 201, statusText: 'Created' });
    await settle();

    expect(navigate).toHaveBeenCalledWith(['/configuration/approvals/workflows', 9]);
  });

  it('keeps the transaction fixed, and the default in use cannot be deactivated', async () => {
    await create('7', workflowDetail());

    expect(page.querySelector<HTMLInputElement>('#workflowType')!.disabled).toBe(true);
    expect(button('Deactivate').disabled).toBe(true);
    expect(button('Save').disabled).toBe(true);
    expect(page.textContent).toContain('Thandi Mokoena');
    expect(page.textContent?.toLowerCase()).not.toContain('overtime');
  });

  it('lets an unused inactive workflow move to another transaction', async () => {
    await create('7', workflowDetail({ isActive: false, isDefaultInUse: false, canChangeTransactionType: true }));

    const type = page.querySelector<HTMLSelectElement>('#workflowType')!;
    expect(type.tagName).toBe('SELECT');
    expect(page.textContent).toContain('has not approved anything yet');
    type.value = 'SelfService';
    type.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    button('Save').click();
    const update = http.expectOne((r) => r.method === 'PUT' && r.url === '/api/leave/approval-workflows/7');
    expect(update.request.body.transactionType).toBe('SelfService');
  });

  it('explains why an inactive workflow that routed approvals keeps its transaction', async () => {
    await create('7', workflowDetail({ isActive: false, isDefaultInUse: false, canChangeTransactionType: false }));

    expect(page.querySelector<HTMLInputElement>('#workflowType')!.disabled).toBe(true);
    expect(page.textContent).toContain('Approvals were already routed through this workflow');
  });

  it('saves changes with the version it read and reloads, then activates an inactive workflow', async () => {
    await create('7', workflowDetail({ isActive: false, isDefaultInUse: false }));

    button('Remove Payroll Manager (100)').click();
    fixture.detectChanges();
    button('Save').click();
    const update = http.expectOne((r) => r.method === 'PUT' && r.url === '/api/leave/approval-workflows/7');
    expect(update.request.body.version).toBe(2);
    expect(update.request.body.levels).toEqual([{ levelNo: 1, positionIds: [101] }]);
    update.flush({ id: 7, version: 3 });
    http.expectOne('/api/leave/approval-workflows').flush(approvalOverview());
    http.expectOne('/api/leave/setup/positions').flush(SETUP_POSITIONS);
    http.expectOne('/api/leave/approval-workflows/7').flush(workflowDetail({ isActive: false, isDefaultInUse: false, version: 3 }));
    http.expectOne('/api/leave/approval-workflows/history?workflowId=7').flush([]);
    await settle();

    button('Activate').click();
    const activate = http.expectOne('/api/leave/approval-workflows/7/activate');
    expect(activate.request.body).toEqual({ version: 3 });
    activate.flush({ errors: { levels: ['Level 1 has no positions. Add a position or remove the level.'] } }, { status: 400, statusText: 'Bad Request' });
    await settle();

    expect(popupMessage()).toContain('Level 1 has no positions');
  });
});
