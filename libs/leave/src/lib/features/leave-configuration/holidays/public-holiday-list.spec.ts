import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { buttonWithText } from '../types/leave-types.testing';
import { PublicHolidayListPage } from './public-holiday-list';
import { yearList } from './public-holidays.testing';

describe('PublicHolidayListPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<PublicHolidayListPage>;
  let page: HTMLElement;
  const thisYear = new Date().getFullYear();

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [PublicHolidayListPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PublicHolidayListPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http?.verify());

  async function load(year = thisYear): Promise<void> {
    http.expectOne(`/api/leave/public-holidays?year=${year}`).flush(yearList({ year }));
    await fixture.whenStable();
    fixture.detectChanges();
  }

  const rows = () => Array.from(page.querySelectorAll<HTMLTableRowElement>('tbody tr'));

  it('lists the holidays applying in the year with the derived observed Monday', async () => {
    await load();

    const text = rows().map((row) => row.textContent ?? '');
    expect(text).toHaveLength(3);
    expect(text[0]).toContain('09/08/2026');
    expect(text[0]).toContain('Sunday');
    expect(text[0]).toContain('National Womens Day');
    expect(text[1]).toContain('Womens Day Observed');
    expect(text[2]).toContain('Observed Monday');
    expect(text[2]).toContain('Also Womens Day Observed: counted once.');
    expect(rows()[2].querySelector('button')).toBeNull(); // derived rows are not editable
    expect(page.textContent).toContain('2 public holiday dates');
    expect(page.textContent).toContain('1 record has a year range that needs correction');
  });

  it('shows every record, including disabled and invalid ones, under All records', async () => {
    await load();

    buttonWithText(page, 'All records').click();
    fixture.detectChanges();

    expect(rows()).toHaveLength(4);
    const broken = rows().find((row) => row.textContent?.includes('Broken Range'))!;
    expect(broken.textContent).toContain('Year To is missing.');
    expect(broken.textContent).toContain('Needs correction');
    const disabled = rows().find((row) => row.textContent?.includes("Mother's Day"))!;
    expect(disabled.textContent).toContain('Disabled');
    expect(disabled.textContent).toContain(`Not in ${thisYear}`);
  });

  it('filters by description and reloads when the year changes', async () => {
    await load();
    const search = page.querySelector<HTMLInputElement>('#publicHolidaySearch')!;
    search.value = 'observed';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);

    page.querySelector<HTMLButtonElement>('button[aria-label="Next year"]')!.click();
    await load(thisYear + 1);
    expect(page.querySelector<HTMLInputElement>('#holidayYear')!.value).toBe(String(thisYear + 1));
  });

  it('opens a holiday read-only or in edit mode', async () => {
    await load();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    page.querySelector<HTMLButtonElement>('button[aria-label="Edit National Womens Day"]')!.click();

    expect(navigate).toHaveBeenCalledWith(['/configuration/leave/holidays', 6], {
      queryParams: { edit: 1 },
    });
  });
});
