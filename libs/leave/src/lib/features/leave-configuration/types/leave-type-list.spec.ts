import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { LeaveTypeListPage } from './leave-type-list';
import { LeaveTypeListItem } from './leave-types.models';

const TYPES: LeaveTypeListItem[] = [
  {
    id: 5,
    description: 'Annual Leave (24)',
    leaveClassificationId: 1,
    leaveClassification: 'Annual Leave',
    leaveBaseType: 'WorkingDays',
    balanceUnit: 'Days',
    startDate: '2026-07-01',
    endDate: null,
    ruleCount: 2,
    isActive: true,
  },
  {
    id: 6,
    description: 'Temporary Workers Leave',
    leaveClassificationId: 8,
    leaveClassification: 'Other',
    leaveBaseType: 'WorkingDays',
    balanceUnit: 'Hours',
    startDate: '2025-01-01',
    endDate: '2025-12-31',
    ruleCount: 0,
    isActive: false,
  },
];

describe('LeaveTypeListPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveTypeListPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LeaveTypeListPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveTypeListPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  async function load(types = TYPES): Promise<void> {
    http.expectOne('/api/leave/types').flush(types);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function rows(): HTMLTableRowElement[] {
    return Array.from(page.querySelectorAll<HTMLTableRowElement>('tbody tr'));
  }

  it('lists leave types with their unit, priorities, period and status', async () => {
    await load();

    expect(rows()).toHaveLength(2);
    expect(rows()[0].textContent).toContain('Annual Leave (24)');
    expect(rows()[0].textContent).toContain('Open-ended');
    expect(rows()[0].textContent).toContain('Active');
    expect(rows()[1].textContent).toContain('Hours');
    expect(rows()[1].textContent).toContain('None');
    expect(rows()[1].textContent).toContain('31/12/2025');
    expect(rows()[1].textContent).toContain('Inactive');
  });

  it('filters by description or classification', async () => {
    await load();
    const search = page.querySelector<HTMLInputElement>('#leaveTypeSearch')!;

    search.value = 'other';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(rows()).toHaveLength(1);
    expect(rows()[0].textContent).toContain('Temporary Workers Leave');
    expect(page.textContent).toContain('Showing 1 of 2');
  });

  it('opens a leave type read-only or in edit mode', async () => {
    await load();
    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);

    page.querySelector<HTMLButtonElement>('button[aria-label="Edit Annual Leave (24)"]')!.click();
    expect(navigate).toHaveBeenCalledWith(['/configuration/leave/types', 5], {
      queryParams: { edit: 1 },
    });

    page.querySelector<HTMLButtonElement>('button[aria-label="View Annual Leave (24)"]')!.click();
    expect(navigate).toHaveBeenLastCalledWith(['/configuration/leave/types', 5], {
      queryParams: {},
    });
  });

  it('invites the user to add the first leave type', async () => {
    await load([]);

    expect(page.textContent).toContain('No leave types yet');
    expect(page.querySelector('a[href$="/new"]')).not.toBeNull();
  });
});
