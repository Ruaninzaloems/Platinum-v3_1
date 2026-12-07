import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { ApprovalWorkflowListPage } from './approval-workflow-list';
import { approvalOverview } from './approval-workflows.testing';

describe('ApprovalWorkflowListPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<ApprovalWorkflowListPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ApprovalWorkflowListPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ApprovalWorkflowListPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/approval-workflows').flush(approvalOverview());
    await settle();
  });

  afterEach(() => http.verify());

  async function settle(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function select(id: string, value: string): void {
    const element = page.querySelector<HTMLSelectElement>(`#${id}`)!;
    element.value = value;
    element.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  }

  it('shows each type\'s method read-only, linking to Setup, and lists the workflows, with nothing about Overtime', () => {
    const summary = page.querySelector('.methods-summary')!;
    expect(summary.querySelectorAll('.method-list li')).toHaveLength(5);
    expect(summary.textContent).toContain('Configured workflow');
    expect(summary.textContent).toContain('Not configured');
    expect(summary.querySelector('select')).toBeNull();
    expect(summary.querySelector('a')?.getAttribute('href')).toBe('/configuration/approvals/setup');
    expect(page.querySelectorAll('section')[1].querySelectorAll('tbody tr')).toHaveLength(2);
    expect(page.textContent?.toLowerCase()).not.toContain('overtime');
  });

  it('filters the workflows by status', () => {
    select('workflowStatusFilter', 'inactive');

    const rows = page.querySelectorAll('section')[1].querySelectorAll('tbody tr');
    expect(rows).toHaveLength(1);
    expect(rows[0].textContent).toContain('Finance Workflow');
  });

  it('previews who would approve an employee\'s transaction', async () => {
    const input = page.querySelector<HTMLInputElement>('#previewEmployee')!;
    input.value = 'pat';
    input.dispatchEvent(new Event('input'));
    await new Promise((resolve) => setTimeout(resolve, 300));
    http.expectOne('/api/leave/approval-workflows/employees?search=pat').flush([{ id: 1000, empCode: 'E1000', name: 'Pat Payroll' }]);
    await settle();

    page.querySelector<HTMLButtonElement>('[role="option"]')!.click();
    http.expectOne('/api/leave/approval-workflows/preview?transactionType=CaptureLeave&employeeId=1000').flush({
      transactionType: 'CaptureLeave',
      transactionTypeLabel: 'Capture Leave',
      employeeId: 1000,
      employeeName: 'Pat Payroll',
      position: 'Payroll Clerk (5)',
      department: 'Finance',
      division: null,
      method: 'Configured',
      organogramLevels: null,
      workflow: { id: 7, name: 'Default Leave Request Workflow' },
      matchedBy: 'Default',
      levels: [
        {
          levelNo: 1,
          positions: [{ positionId: 100, description: 'Payroll Manager (100)', isActive: true, holderName: 'Pat Payroll', holderIsActing: false, isVacant: false }],
        },
      ],
      message: 'The default Capture Leave workflow applies.',
    });
    await settle();

    const preview = page.querySelector('.preview-result')!.textContent!;
    expect(preview).toContain('Matched by Default');
    expect(preview).toContain('Payroll Manager (100)');
  });
});
