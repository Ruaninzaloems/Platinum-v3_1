import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { listItem } from '../../workspace/workspace.testing';
import { BulkUploadPage } from './bulk-upload';
import { UploadPreview } from './bulk-upload.service';

function preview(overrides: Partial<UploadPreview> = {}): UploadPreview {
  return {
    type: 'OpeningBalance',
    token: 'T1',
    ready: 1,
    errors: 1,
    rows: [
      {
        rowNumber: 5,
        employeeId: 17,
        employeeName: 'Thandi Mokoena',
        description: 'Annual Leave – Priority 1 · Opening balance 10 day(s) · 01/03/2026',
        status: 'Ready',
        errors: [],
        warnings: [],
        documentNumber: null,
      },
      {
        rowNumber: 6,
        employeeId: 17,
        employeeName: 'Thandi Mokoena',
        description: null,
        status: 'Error',
        errors: ['Row 5 already has an opening balance for this employee and rule.'],
        warnings: [],
        documentNumber: null,
      },
    ],
    ...overrides,
  };
}

describe('BulkUploadPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<BulkUploadPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [BulkUploadPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MatDialog, useValue: { open: vi.fn(() => ({ afterClosed: () => of(true) })) } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(BulkUploadPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  function typeOptions(): string[] {
    return Array.from(page.querySelectorAll<HTMLOptionElement>('#uploadType option')).map((o) => o.textContent!.trim());
  }

  /** The message of the last pop-up opened (the error pop-up after a refused action). */
  function popupMessage(): string | undefined {
    const calls = vi.mocked(TestBed.inject(MatDialog).open).mock.calls;
    return (calls.at(-1)?.[1]?.data as { message?: string } | undefined)?.message;
  }

  function button(label: string): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.includes(label))!;
  }

  async function chooseFile(): Promise<void> {
    const input = page.querySelector<HTMLInputElement>('#uploadFile')!;
    const file = new File(['x'], 'balances.xlsx');
    Object.defineProperty(input, 'files', { value: [file] });
    input.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  }

  it('offers only the transaction types the user may upload, in one dropdown', async () => {
    http.expectOne('/api/leave/bulk-upload/types').flush(['OpeningBalance', 'Adjustment', 'Encashment']);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(typeOptions()).toEqual(['Opening Balances', 'Leave Adjustments', 'Leave Encashments']);
    expect(page.textContent).toContain('defaults to the Leave Start Date');

    const select = page.querySelector<HTMLSelectElement>('#uploadType')!;
    select.value = 'Encashment';
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(page.textContent).toContain('Download the Leave Encashments template');
    expect(page.textContent).toContain('the days to encash');
  });

  it('lists the uploaded batches with their status and a link to each', async () => {
    http.expectOne('/api/leave/bulk-upload/types').flush(['OpeningBalance']);
    await fixture.whenStable();
    fixture.detectChanges();

    button('Uploaded batches').click();
    fixture.detectChanges();
    http.expectOne('/api/leave/workspace/batches').flush([
      {
        batch: listItem({
          transactionType: 'BulkUpload',
          id: 61,
          documentNumber: 'BU-61',
          employee: { employeeId: 0, empCode: null, name: '679 employees' },
          leaveType: 'Opening balances (bulk upload)',
          uploadBatchId: 61,
          lineCount: 679,
          fileName: 'Opening Balance.xlsx',
          submittedDate: '2026-11-02T13:10:02Z',
        }),
        uploadType: 'OpeningBalances',
        uploadedBy: 'System Administration',
        uploadedByMe: true,
        canCancel: true,
      },
    ]);
    fixture.detectChanges();

    const row = page.querySelector('tbody tr')!;
    expect(row.textContent).toContain('Opening Balances');
    expect(row.textContent).toContain('Opening Balance.xlsx');
    expect(row.textContent).toContain('679');
    expect(row.textContent).toContain('You');
    expect(row.textContent).toContain('Open to cancel');
    expect(row.querySelector('a')?.getAttribute('href')).toBe('/leave-management/transactions/BulkUpload/61');
  });

  it('refuses a file with errors: a batch is approved as a whole', async () => {
    http.expectOne('/api/leave/bulk-upload/types').flush(['OpeningBalance']);
    await fixture.whenStable();
    fixture.detectChanges();
    await chooseFile();

    button('Check file').click();
    http.expectOne('/api/leave/bulk-upload/OpeningBalance/preview').flush(preview());
    fixture.detectChanges();

    expect(page.querySelectorAll('tbody tr')).toHaveLength(2);
    expect(page.textContent).toContain('Row 5 already has an opening balance');
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('a file with errors cannot be imported');
    expect(button('for approval').disabled).toBe(true);
  });

  it('submits a clean file as one batch with the token and the note, and links to the batch', async () => {
    http.expectOne('/api/leave/bulk-upload/types').flush(['OpeningBalance']);
    await fixture.whenStable();
    fixture.detectChanges();
    await chooseFile();
    button('Check file').click();
    http.expectOne('/api/leave/bulk-upload/OpeningBalance/preview').flush(preview({ errors: 0, rows: [preview().rows[0]] }));
    fixture.detectChanges();

    const note = page.querySelector<HTMLTextAreaElement>('#batchComment')!;
    note.value = 'Take-on balances, signed schedule attached by email';
    note.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button('Submit 1 row for approval').click();
    const request = http.expectOne('/api/leave/bulk-upload/OpeningBalance');
    const body = request.request.body as FormData;
    expect(body.get('token')).toBe('T1');
    expect(body.get('comment')).toBe('Take-on balances, signed schedule attached by email');
    request.flush({ imported: 1, preview: preview({ errors: 0 }), uploadBatchId: 12, approvedAutomatically: false });
    fixture.detectChanges();

    const notice = page.querySelector('.notice-success')!;
    expect(notice.textContent).toContain('BU-12');
    expect(notice.textContent).toContain('submitted for approval as a whole');
    expect(notice.querySelector('a')?.getAttribute('href')).toBe('/leave-management/transactions/BulkUpload/12');
  });

  it('shows the re-checked rows when the data changed after the check', async () => {
    http.expectOne('/api/leave/bulk-upload/types').flush(['Adjustment']);
    await fixture.whenStable();
    fixture.detectChanges();
    await chooseFile();
    button('Check file').click();
    http.expectOne('/api/leave/bulk-upload/Adjustment/preview').flush(preview({ type: 'Adjustment', errors: 0, rows: [preview().rows[0]] }));
    fixture.detectChanges();

    button('Submit 1 row for approval').click();
    http
      .expectOne('/api/leave/bulk-upload/Adjustment')
      .flush(
        { title: 'The data changed after the file was checked, so nothing was imported.', preview: preview({ type: 'Adjustment', ready: 0, errors: 2 }) },
        { status: 409, statusText: 'Conflict' },
      );
    fixture.detectChanges();

    expect(popupMessage()).toContain('nothing was imported');
    expect(page.textContent).toContain('0 ready');
    // The re-checked file's own notice stays next to its rows.
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('a file with errors cannot be imported');
  });
});
