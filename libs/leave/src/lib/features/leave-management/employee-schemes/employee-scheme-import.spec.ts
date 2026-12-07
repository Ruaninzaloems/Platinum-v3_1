import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { provideRouter } from '@angular/router';

import { buttonWithText } from '../../leave-configuration/types/leave-types.testing';
import { EmployeeSchemeImportPage } from './employee-scheme-import';
import { ImportPreview } from './employee-schemes.models';

const BASE = '/api/leave/employee-schemes/import';

function preview(overrides: Partial<ImportPreview> = {}): ImportPreview {
  return {
    token: 'T1',
    ready: 1,
    skipped: 0,
    errors: 1,
    ignoredRows: 40,
    rows: [
      {
        rowNumber: 7,
        employeeId: 90001,
        employeeName: 'Test Employee One',
        leaveSchemeId: 8,
        leaveScheme: 'Municipal Staff',
        startDate: '2026-10-01',
        status: 'Ready',
        messages: [],
      },
      {
        rowNumber: 8,
        employeeId: 90002,
        employeeName: 'Test Employee Two',
        leaveSchemeId: 8,
        leaveScheme: 'Municipal Staff',
        startDate: '2026-10-01',
        status: 'Error',
        messages: ['Municipal Staff is for SALGBC; the employee is SnrManager.'],
      },
    ],
    ...overrides,
  };
}

describe('EmployeeSchemeImportPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<EmployeeSchemeImportPage>;
  let page: HTMLElement;

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [EmployeeSchemeImportPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(EmployeeSchemeImportPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => {
    http.verify();
    document
      .querySelectorAll('.cdk-overlay-container')
      .forEach((element) => (element.innerHTML = ''));
  });

  async function chooseAndCheck(): Promise<File> {
    const file = new File(['xlsx'], 'schemes.xlsx');
    const input = page.querySelector<HTMLInputElement>('#importFile')!;
    Object.defineProperty(input, 'files', { value: [file] });
    input.dispatchEvent(new Event('change'));
    await render();
    buttonWithText(page, 'Check file').click();
    await render();
    return file;
  }

  it('checks the uploaded file and shows each row with its errors, saving nothing', async () => {
    const file = await chooseAndCheck();

    const request = http.expectOne(`${BASE}/preview`);
    expect(((request.request.body as FormData).get('file') as File).name).toBe(file.name);
    request.flush(preview());
    await render();

    expect(page.textContent).toContain('1 ready');
    expect(page.textContent).toContain('1 with errors');
    expect(page.textContent).toContain('40 rows left blank');
    expect(page.textContent).toContain('the employee is SnrManager');
    expect(buttonWithText(page, 'Import 1 assignment').disabled).toBe(false);

    page.querySelector<HTMLInputElement>('.only-problems input')!.click();
    await render();
    expect(page.querySelectorAll('tbody tr')).toHaveLength(1);
  });

  it('imports after confirmation, sending the checked token', async () => {
    await chooseAndCheck();
    http.expectOne(`${BASE}/preview`).flush(preview());
    await render();

    buttonWithText(page, 'Import 1 assignment').click();
    await render();
    expect(document.querySelector('app-confirm-dialog')?.textContent).toContain(
      '1 row with errors will not be imported',
    );
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();

    const request = http.expectOne(BASE);
    expect((request.request.body as FormData).get('token')).toBe('T1');
    request.flush({ imported: 1, preview: preview() });
    await render();

    expect(page.textContent).toContain('1 scheme assignment imported.');
    expect(page.querySelector('table')).toBeNull();
  });

  it('shows the re-checked results when the data changed before the import', async () => {
    await chooseAndCheck();
    http.expectOne(`${BASE}/preview`).flush(preview());
    await render();
    buttonWithText(page, 'Import 1 assignment').click();
    await render();
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();

    http.expectOne(BASE).flush(
      {
        title: 'The data changed after the file was checked.',
        preview: preview({
          token: 'T2',
          ready: 0,
          skipped: 1,
          rows: [
            {
              ...preview().rows[0],
              status: 'Skipped',
              messages: ['Already assigned to Municipal Staff.'],
            },
          ],
        }),
      },
      { status: 409, statusText: 'Conflict' },
    );
    await render();

    expect(document.querySelector('app-message-dialog')?.textContent).toContain('The data changed');
    expect(page.querySelector('.form-banner-error')).toBeNull();
    expect(page.textContent).toContain('Already assigned to Municipal Staff.');
    expect(buttonWithText(page, 'Import 0 assignments').disabled).toBe(true);
  });

  it('reports a file that cannot be read', async () => {
    await chooseAndCheck();
    http.expectOne(`${BASE}/preview`).flush(
      {
        title:
          "No header row with 'Employee ID' and 'Leave Scheme ID' was found on the first sheet.",
      },
      { status: 400, statusText: 'Bad Request' },
    );
    await render();

    const popup = document.querySelector('app-message-dialog')!;
    expect(popup.textContent).toContain('Check failed');
    expect(popup.textContent).toContain('No header row');
  });

  it('downloads the template', async () => {
    buttonWithText(page, 'Download template').click();
    const request = http.expectOne(`${BASE}/template`);
    expect(request.request.responseType).toBe('blob');
  });
});
