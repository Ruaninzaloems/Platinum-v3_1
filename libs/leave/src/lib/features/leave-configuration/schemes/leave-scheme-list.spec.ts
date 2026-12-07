import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { LeaveSchemeListPage } from './leave-scheme-list';
import { LeaveSchemeListItem } from './leave-schemes.models';

const ITEMS: LeaveSchemeListItem[] = [
  {
    id: 4,
    description: 'Municipal Staff',
    conditionOfServiceId: 1,
    conditionOfService: 'SALGBC – Bargaining Council Agreement',
    startDate: '2026-07-01',
    endDate: null,
    status: 'Active',
    currentLeaveTypeCount: 3,
    linkCount: 4,
  },
  {
    id: 5,
    description: 'Old Councillors',
    conditionOfServiceId: 3,
    conditionOfService: 'Councilors – Public Office Bearers',
    startDate: '2025-01-01',
    endDate: '2025-12-31',
    status: 'Ended',
    currentLeaveTypeCount: 0,
    linkCount: 2,
  },
];

describe('LeaveSchemeListPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveSchemeListPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LeaveSchemeListPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveSchemeListPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  async function load(items = ITEMS): Promise<void> {
    http.expectOne('/api/leave/schemes').flush(items);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  const rows = () => Array.from(page.querySelectorAll<HTMLTableRowElement>('tbody tr'));

  it('lists schemes with leave types in effect, period and status', async () => {
    await load();

    expect(rows()).toHaveLength(2);
    expect(rows()[0].textContent).toContain('Municipal Staff');
    expect(rows()[0].textContent).toContain('Open-ended');
    expect(rows()[0].textContent).toContain('Active');
    expect(rows()[1].textContent).toContain('31/12/2025');
    expect(rows()[1].textContent).toContain('Ended');
  });

  it('filters by description', async () => {
    await load();
    const search = page.querySelector<HTMLInputElement>('#leaveSchemeSearch')!;

    search.value = 'old councillors';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(rows()).toHaveLength(1);
    expect(page.textContent).toContain('Showing 1 of 2');
  });

  it('shows and filters by condition of service', async () => {
    await load();
    expect(rows()[0].textContent).toContain('SALGBC – Bargaining Council Agreement');
    const search = page.querySelector<HTMLInputElement>('#leaveSchemeSearch')!;

    search.value = 'salgbc';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(rows()).toHaveLength(1);
    expect(rows()[0].textContent).toContain('Municipal Staff');
  });

  it('opens a scheme read-only or in edit mode', async () => {
    await load();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    page.querySelector<HTMLButtonElement>('button[aria-label="Edit Municipal Staff"]')!.click();
    expect(navigate).toHaveBeenCalledWith(['/configuration/leave/schemes', 4], {
      queryParams: { edit: 1 },
    });

    page.querySelector<HTMLButtonElement>('button[aria-label="View Municipal Staff"]')!.click();
    expect(navigate).toHaveBeenLastCalledWith(['/configuration/leave/schemes', 4], {
      queryParams: {},
    });
  });
});
