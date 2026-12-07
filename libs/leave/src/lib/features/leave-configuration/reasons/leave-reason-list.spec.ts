import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { selectOption } from '../types/leave-types.testing';
import { LeaveReasonListPage } from './leave-reason-list';
import { ITEMS } from './leave-reasons.testing';

describe('LeaveReasonListPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveReasonListPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LeaveReasonListPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveReasonListPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/reasons').flush(ITEMS);
    await fixture.whenStable();
    fixture.detectChanges();
  });

  afterEach(() => http?.verify());

  const rows = () => Array.from(page.querySelectorAll<HTMLTableRowElement>('tbody tr'));

  it('lists every reason with its leave type and status', () => {
    expect(rows()).toHaveLength(4);
    expect(rows()[2].textContent).toContain('Hospital');
    expect(rows()[2].textContent).toContain('Disabled');
    expect(rows()[3].textContent).toContain('Leave type ended');
    expect(page.textContent).toContain('Showing 4 of 4 reasons');
  });

  it('filters by search, leave type and status together', () => {
    selectOption(page, 'leaveReasonTypeFilter', 'Sick Leave');
    fixture.detectChanges();
    expect(rows()).toHaveLength(2);

    selectOption(page, 'leaveReasonStatusFilter', 'Disabled');
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);
    expect(rows()[0].textContent).toContain('Hospital');

    const search = page.querySelector<HTMLInputElement>('#leaveReasonSearch')!;
    search.value = 'doctor';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(rows()).toHaveLength(0);
    expect(page.textContent).toContain('No reasons match the search and filters');
  });

  it('opens a reason in edit mode', () => {
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    page.querySelector<HTMLButtonElement>('button[aria-label="Edit Doctor visit"]')!.click();

    expect(navigate).toHaveBeenCalledWith(['/configuration/leave/reasons', 2], {
      queryParams: { edit: 1 },
    });
  });
});
