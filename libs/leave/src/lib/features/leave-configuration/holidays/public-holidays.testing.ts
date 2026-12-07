import { PublicHoliday, PublicHolidayList, PublicHolidayListItem } from './public-holidays.models';

export function listItem(overrides: Partial<PublicHolidayListItem> = {}): PublicHolidayListItem {
  return {
    id: 6,
    version: 638950000000000000,
    description: 'National Womens Day',
    month: 8,
    day: 9,
    yearFrom: '1900',
    yearTo: '9999',
    applicability: 'Every year from 1900',
    rangeIssue: null,
    enabled: true,
    dateInYear: '2026-08-09',
    appliesInYear: true,
    lastChanged: '2022-01-18T10:00:00',
    lastChangedBy: 2,
    lastChangedByName: 'Payroll Admin',
    ...overrides,
  };
}

export function yearList(overrides: Partial<PublicHolidayList> = {}): PublicHolidayList {
  return {
    year: 2026,
    today: '2026-10-15',
    records: [
      listItem(),
      listItem({
        id: 26,
        description: 'Womens Day Observed',
        day: 10,
        yearFrom: '2026',
        yearTo: '2026',
        applicability: 'Only in 2026',
        dateInYear: '2026-08-10',
      }),
      listItem({
        id: 16,
        description: "Mother's Day",
        month: 5,
        day: 14,
        yearFrom: '2023',
        yearTo: '2023',
        applicability: 'Only in 2023',
        enabled: false,
        dateInYear: null,
        appliesInYear: false,
      }),
      listItem({
        id: 30,
        description: 'Broken Range',
        month: 3,
        day: 1,
        yearTo: null,
        applicability: 'Needs correction',
        rangeIssue: 'Year To is missing.',
        dateInYear: null,
        appliesInYear: false,
      }),
    ],
    observed: [
      {
        date: '2026-08-10',
        sourceHolidayId: 6,
        sourceDescription: 'National Womens Day',
        sourceDate: '2026-08-09',
        alsoConfigured: ['Womens Day Observed'],
      },
    ],
    ...overrides,
  };
}

export function holiday(overrides: Partial<PublicHoliday> = {}): PublicHoliday {
  return {
    id: 6,
    version: 638950000000000000,
    description: 'National Womens Day',
    month: 8,
    day: 9,
    yearFrom: '1900',
    yearTo: '9999',
    yearFromValue: 1900,
    yearToValue: 9999,
    applicability: 'Every year from 1900',
    rangeIssue: null,
    enabled: true,
    upcoming: [
      { date: '2026-08-09', observedFor: null },
      { date: '2026-08-10', observedFor: '2026-08-09' },
      { date: '2027-08-09', observedFor: null },
    ],
    today: '2026-10-15',
    capturedBy: 0,
    capturedByName: null,
    dateCaptured: '2021-07-16T10:15:30.123',
    modifiedBy: 2,
    modifiedByName: 'Payroll Admin',
    dateModified: '2022-01-18T10:00:00',
    ...overrides,
  };
}
