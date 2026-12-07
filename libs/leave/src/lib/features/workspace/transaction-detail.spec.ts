import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { TransactionDetailPage } from './transaction-detail';
import { actions, detail, listItem } from './workspace.testing';

describe('TransactionDetailPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<TransactionDetailPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [TransactionDetailPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MatSnackBar, useValue: { open: vi.fn() } },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { paramMap: convertToParamMap({ type: 'SelfService', id: '47' }), queryParamMap: convertToParamMap({}) },
            paramMap: of(convertToParamMap({ type: 'SelfService', id: '47' })),
          },
        },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(TransactionDetailPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  async function load(body: ReturnType<typeof detail>): Promise<void> {
    http.expectOne('/api/leave/workspace/transactions/SelfService/47').flush(body);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function button(label: string): HTMLButtonElement | undefined {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.includes(label));
  }

  it('shows an approver everything they need, with Approve and Decline disabled while processing is off', async () => {
    await load(detail());

    const text = page.textContent!;
    expect(page.querySelector('h1')?.textContent).toContain('Rita Requester (1)');
    expect(page.querySelector('.ws-employee')?.textContent).toContain('EmpID 1 · Code E001');
    expect(text).toContain('Finance · Budget');
    expect(text).toContain('Medical appointment');
    expect(text).toContain('13 days');
    expect(page.querySelector('a[href="/api/leave/workspace/transactions/SelfService/47/documents/5/content"]')).not.toBeNull();
    expect(text).toContain('You act through Supervisor (510).');
    expect(text).toContain('not switched on yet');
    expect(button('Approve')?.disabled).toBe(true);
    expect(button('Decline')?.disabled).toBe(true);
    expect(text).not.toContain('Master Approver override');
  });

  it('gives a manager the request and its history only, with no actions', async () => {
    await load(
      detail({
        access: { level: 'Limited', own: false, approver: false, approvalChain: false, hr: false, masterApprover: false, manager: true, setup: false },
        request: { ...detail().request!, reason: null, notes: null },
        balances: null,
        documents: null,
        actions: actions(),
      }),
    );

    const text = page.textContent!;
    expect(text).toContain('employee reports to your position');
    expect(text).not.toContain('Medical appointment');
    expect(text).not.toContain('Documents');
    expect(text).not.toContain('Balance');
    expect(text).not.toContain('Your decision');
    expect(text).toContain('Workflow history');
  });

  it('gives a previous approver the summary and history only, without documents', async () => {
    await load(
      detail({
        access: { level: 'Limited', own: false, approver: false, approvalChain: true, hr: false, masterApprover: false, manager: false, setup: false },
        request: { ...detail().request!, reason: null, notes: null },
        balances: null,
        documents: null,
        actions: actions(),
      }),
    );

    const text = page.textContent!;
    expect(text).toContain('part of this approval chain');
    expect(text).not.toContain('Medical appointment');
    expect(text).not.toContain('Documents');
    expect(page.querySelector('a[href*="/documents/"]')).toBeNull();
    expect(text).not.toContain('Your decision');
    expect(text).toContain('Workflow history');
  });

  it('keeps the Master Approver override separate from the normal decision', async () => {
    await load(detail({ actions: actions({ canOverride: true }) }));

    expect(page.querySelector('.ws-override')?.textContent).toContain('Master Approver override');
    expect(button('Override: approve')?.disabled).toBe(true);
    expect(button('Approve')).toBeUndefined();
  });

  it('requires a reason to decline once processing is on, then posts the decision', async () => {
    await load(detail({ actions: actions({ processingEnabled: true, notice: null, canApprove: true, canDecline: true }) }));

    button('Decline')!.click();
    fixture.detectChanges();
    const popup = document.querySelector('app-message-dialog')!;
    expect(popup.textContent).toContain('Not declined');
    expect(popup.textContent).toContain('A reason is required to decline.');
    http.expectNone('/api/leave/approvals/9/decline');

    const textarea = page.querySelector<HTMLTextAreaElement>('#decisionComment')!;
    textarea.value = 'Short staffed';
    textarea.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button('Decline')!.click();
    const request = http.expectOne('/api/leave/approvals/9/decline');
    expect(request.request.body).toEqual({ version: 3, comment: 'Short staffed' });
    request.flush({});
    http.expectOne('/api/leave/workspace/transactions/SelfService/47').flush(detail());
  });

  it('says not found when the API hides the transaction', async () => {
    http.expectOne('/api/leave/workspace/transactions/SelfService/47').flush({}, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('does not exist, or you may not see it');
  });

  it('shows a bulk upload batch with every transaction in it, decided as a whole', async () => {
    await load(
      detail({
        summary: listItem({
          transactionType: 'BulkUpload',
          id: 12,
          documentNumber: 'BU-12',
          employee: { employeeId: 0, empCode: null, name: '2 employees' },
          leaveType: 'Opening balances (bulk upload)',
          uploadBatchId: 12,
          lineCount: 2,
          fileName: 'balances.xlsx',
        }),
        request: null,
        adjustment: null,
        balances: null,
        documents: [],
        batch: {
          uploadType: 'OpeningBalances',
          fileName: 'balances.xlsx',
          lineCount: 2,
          employeeCount: 2,
          comment: 'Take-on at go-live',
          uploadedBy: 'Thandi Mokoena',
          decisionReason: null,
          cancellationReason: null,
          lines: [
            {
              transactionType: 'OpeningBalance',
              id: 500,
              documentNumber: 'LA-500',
              employee: { employeeId: 10, empCode: 'E10', name: 'Marcia Nqunde' },
              description: 'Annual Leave – 1. Accumulative Leave',
              startDate: null,
              endDate: null,
              effectiveDate: '2026-03-01',
              units: 13,
              unit: 'Days',
              status: 'Submitted',
            },
          ],
        },
      }),
    );

    const text = page.textContent!;
    expect(text).toContain('balances.xlsx');
    expect(text).toContain('2 (2 employees)');
    expect(text).toContain('Take-on at go-live');
    expect(text).toContain('Transactions in this batch (1)');
    expect(page.querySelector('a[href="/leave-management/transactions/OpeningBalance/500"]')?.textContent).toContain('LA-500');
    expect(button('Approve')).toBeTruthy();
  });

  it('tells a transaction of a batch that it is decided with the batch', async () => {
    await load(detail({ summary: listItem({ uploadBatchId: 12 }), actions: actions({ canApprove: false, canDecline: false }) }));

    const banner = Array.from(page.querySelectorAll('.ws-banner')).find((b) => b.textContent?.includes('bulk upload batch'))!;
    expect(banner.textContent).toContain('BU-12');
    expect(banner.querySelector('a')?.getAttribute('href')).toBe('/leave-management/transactions/BulkUpload/12');
  });
});
