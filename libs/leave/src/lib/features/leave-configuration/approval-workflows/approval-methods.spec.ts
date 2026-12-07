import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { MatSnackBar } from '@angular/material/snack-bar';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { ApprovalMethods } from './approval-methods';
import { approvalOverview, typeView, workflowItem } from './approval-workflows.testing';

describe('ApprovalMethods', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<ApprovalMethods>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ApprovalMethods],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MatSnackBar, useValue: { open: vi.fn() } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    vi.spyOn(TestBed.inject(MatDialog), 'open').mockImplementation(() => ({ afterClosed: () => of('ok') }) as never);
    fixture = TestBed.createComponent(ApprovalMethods);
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

  /** The message of the last pop-up opened. */
  function popupMessage(): string | undefined {
    const calls = vi.mocked(TestBed.inject(MatDialog).open).mock.calls;
    return (calls.at(-1)?.[1]?.data as { message?: string } | undefined)?.message;
  }

  function select(id: string, value: string): void {
    const element = page.querySelector<HTMLSelectElement>(`#${id}`)!;
    element.value = value;
    element.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  }

  function saveButton(): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.includes('Save approval methods'))!;
  }

  it('shows the method of each of the five transaction types, with nothing about Overtime', () => {
    const rows = page.querySelectorAll('tbody tr');
    expect(rows).toHaveLength(5);
    expect(rows[0].textContent).toContain('Default Leave Request Workflow');
    expect(page.querySelector<HTMLSelectElement>('#method-SelfService')!.value).toBe('');
    expect(saveButton().disabled).toBe(true);
    expect(page.textContent?.toLowerCase()).not.toContain('overtime');
  });

  it('saves only the changed types, one after the other, and keeps a refused type as entered', async () => {
    select('method-SelfService', 'Organogram');
    select('levels-SelfService', '2');
    select('method-Adjustment', 'Configured');
    expect(page.querySelector('a[href*="/configuration/approvals/workflows/new"]')?.getAttribute('href')).toContain('type=Adjustment');

    saveButton().click();
    const first = http.expectOne('/api/leave/approval-workflows/setup/SelfService');
    expect(first.request.body).toEqual({ version: null, method: 'Organogram', organogramLevels: 2 });
    first.flush({ method: 'Organogram', organogramLevels: 2, version: 1, lastChanged: '2026-10-28T09:00:00Z' });
    const second = http.expectOne('/api/leave/approval-workflows/setup/Adjustment');
    expect(second.request.body).toEqual({ version: null, method: 'Configured', organogramLevels: null });
    second.flush(
      { errors: { method: ['Activate a default Adjustment workflow before choosing the Configured method.'] } },
      { status: 400, statusText: 'Bad Request' },
    );
    http.expectOne('/api/leave/approval-workflows').flush(approvalOverview());
    await settle();

    expect(popupMessage()).toContain('Adjustment: Activate a default Adjustment workflow');
    expect(popupMessage()).not.toContain('Self-Service');
    expect(page.querySelector<HTMLSelectElement>('#method-Adjustment')!.value).toBe('Configured');
  });

  it('marks an active default workflow as not in use while the type has no Configured method', () => {
    fixture.destroy();
    fixture = TestBed.createComponent(ApprovalMethods);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/approval-workflows').flush(
      approvalOverview({
        transactionTypes: [
          typeView({ activeDefault: { id: 2, name: 'Transactions' }, workflowCount: 1, activeCount: 1 }),
          typeView({ transactionType: 'SelfService', label: 'Self-Service' }),
        ],
      }),
    );
    fixture.detectChanges();

    const row = page.querySelectorAll('tbody tr')[0];
    expect(row.textContent).toContain('Not in use');
    expect(row.textContent).toContain('Choose Configured workflow and save to use it.');
    expect(row.querySelector('a.cell-strong')).toBeNull();

    select('method-CaptureLeave', 'Configured');
    expect(row.textContent).not.toContain('Not in use');
    expect(row.querySelector('a.cell-strong')?.textContent).toContain('Transactions');

    select('method-CaptureLeave', 'Organogram');
    expect(row.textContent).toContain('approved through the organogram');
  });

  it('links to an inactive default workflow of the type instead of offering to create one', () => {
    fixture.destroy();
    fixture = TestBed.createComponent(ApprovalMethods);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/approval-workflows').flush(
      approvalOverview({
        workflows: [
          workflowItem(),
          workflowItem({ id: 9, transactionType: 'Adjustment', name: 'Leave Adjustments', isActive: false }),
        ],
      }),
    );
    fixture.detectChanges();

    select('method-Adjustment', 'Configured');

    const row = page.querySelectorAll('tbody tr')[2];
    expect(row.textContent).toContain('Inactive');
    expect(row.querySelector('a')?.getAttribute('href')).toBe('/configuration/approvals/workflows/9');
    expect(row.textContent).not.toContain('Create and activate');
  });
});
