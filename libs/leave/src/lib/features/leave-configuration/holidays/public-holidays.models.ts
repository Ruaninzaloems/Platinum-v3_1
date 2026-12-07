import { HistoryFieldChange } from '../types/leave-types.models';

export const MIN_YEAR = 1900;
export const MAX_YEAR = 9999;

export const MONTHS: readonly string[] = [
  'January',
  'February',
  'March',
  'April',
  'May',
  'June',
  'July',
  'August',
  'September',
  'October',
  'November',
  'December',
];

const WEEKDAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];

export const LEAP_DAY_MESSAGE =
  '29 February is stored in the Year From, so Year From must be a leap year (for example 2028). ' +
  'The holiday then applies only in the leap years within the range.';

/** How the form expresses the year range: every year from (To = 9999), only in (From = To) or a range. */
export type Applies = 'every' | 'only' | 'range';

/** A record in the list, exactly as stored (year values may be missing or invalid on legacy rows). */
export interface PublicHolidayListItem {
  id: number;
  version: number;
  description: string;
  month: number;
  day: number;
  yearFrom: string | null;
  yearTo: string | null;
  applicability: string;
  /** Why the year range needs correction; such records never apply. */
  rangeIssue: string | null;
  enabled: boolean;
  /** The date in the selected year when the range covers it (even if disabled). */
  dateInYear: string | null;
  appliesInYear: boolean;
  /** Source DateModified (else DateCaptured) as stored; legacy rows hold local time. */
  lastChanged: string;
  lastChangedBy: number;
  lastChangedByName: string | null;
}

/** A Monday that is a holiday because a holiday falls on the Sunday before it; derived, not editable. */
export interface ObservedHoliday {
  date: string;
  sourceHolidayId: number;
  sourceDescription: string;
  sourceDate: string;
  /** Configured holidays on the same Monday (the date still counts once). */
  alsoConfigured: string[];
}

export interface PublicHolidayList {
  year: number;
  today: string;
  records: PublicHolidayListItem[];
  observed: ObservedHoliday[];
}

export interface HolidayOccurrence {
  date: string;
  /** Set on an observed Monday: the Sunday it follows. */
  observedFor: string | null;
}

export interface PublicHoliday {
  id: number;
  version: number;
  description: string;
  month: number;
  day: number;
  yearFrom: string | null;
  yearTo: string | null;
  yearFromValue: number | null;
  yearToValue: number | null;
  applicability: string;
  rangeIssue: string | null;
  enabled: boolean;
  upcoming: HolidayOccurrence[];
  /** Effective date the server records for changes made now. */
  today: string;
  capturedBy: number;
  capturedByName: string | null;
  dateCaptured: string;
  modifiedBy: number | null;
  modifiedByName: string | null;
  dateModified: string | null;
}

export interface PublicHolidayValues {
  description: string;
  month: number | null;
  day: number | null;
  yearFrom: number | null;
  yearTo: number | null;
  enabled: boolean;
  confirmHistoricalChange?: boolean;
}

export type HolidayChangeType = 'Created' | 'Updated' | 'Enabled' | 'Disabled' | 'Baseline';

/**
 * One history entry. A Baseline has no changedBy: its dates are when V2 observed the state, recordedBy is whose save
 * triggered the observation, and note explains it.
 */
export interface PublicHolidayHistoryEntry {
  id: number;
  changeType: HolidayChangeType;
  effectiveDate: string;
  changedBy: number | null;
  changedByName: string | null;
  recordedBy: number;
  recordedByName: string | null;
  changedDate: string;
  isBaseline: boolean;
  note: string | null;
  changes: HistoryFieldChange[];
}

export type ExportView = 'year' | 'all';

/** The values that decide where a holiday applies (mirrors the server's PublicHoliday rule). */
export interface HolidayRule {
  month: number;
  day: number;
  yearFrom: number | null;
  yearTo: number | null;
  enabled: boolean;
}

export function isLeapYear(year: number): boolean {
  return (year % 4 === 0 && year % 100 !== 0) || year % 400 === 0;
}

/** Days offered for a month; February allows 29 (the year decides whether it occurs). */
export function daysInMonth(month: number | null): number {
  if (!month) {
    return 31;
  }
  return month === 2 ? 29 : new Date(2001, month, 0).getDate();
}

export function appliesOf(yearFrom: number | null, yearTo: number | null): Applies {
  if (yearFrom !== null && yearTo === MAX_YEAR) {
    return 'every';
  }
  return yearFrom !== null && yearFrom === yearTo ? 'only' : 'range';
}

const pad = (n: number) => String(n).padStart(2, '0');

export function isoDate(year: number, month: number, day: number): string {
  return `${String(year).padStart(4, '0')}-${pad(month)}-${pad(day)}`;
}

/** The rule's date in `year`, or null when the range excludes it or the date does not exist (29 Feb). */
export function occurrenceIn(rule: HolidayRule, year: number): string | null {
  const { yearFrom, yearTo } = rule;
  if (
    yearFrom === null ||
    yearTo === null ||
    yearFrom > yearTo ||
    year < yearFrom ||
    year > yearTo
  ) {
    return null;
  }
  if (rule.month === 2 && rule.day === 29 && !isLeapYear(year)) {
    return null;
  }
  return isoDate(year, rule.month, rule.day);
}

/** Dates before `today` on which the rule has applied (none when disabled or invalid). */
export function appliedDatesBefore(rule: HolidayRule | null, today: string): Set<string> {
  const dates = new Set<string>();
  if (!rule || !rule.enabled || rule.yearFrom === null || rule.yearTo === null) {
    return dates;
  }
  const lastYear = Math.min(rule.yearTo, Number(today.slice(0, 4)));
  for (let year = rule.yearFrom; year <= lastYear; year++) {
    const date = occurrenceIn(rule, year);
    if (date && date < today) {
      dates.add(date);
    }
  }
  return dates;
}

/**
 * The earliest past date on which `before` and `after` disagree, or null when the change only affects today and
 * later. Mirrors PublicHoliday.FirstPastDifference on the server, which has the final say.
 */
export function firstPastDifference(
  before: HolidayRule | null,
  after: HolidayRule,
  today: string,
): string | null {
  const old = appliedDatesBefore(before, today);
  const now = appliedDatesBefore(after, today);
  const differing = [...old, ...now].filter((date) => old.has(date) !== now.has(date)).sort();
  return differing[0] ?? null;
}

/** "Monday" for an ISO date (calendar date, no time zone). */
export function weekdayOf(iso: string): string {
  const [year, month, day] = iso.split('-').map(Number);
  const date = new Date(Date.UTC(2000, month - 1, day));
  date.setUTCFullYear(year);
  return WEEKDAYS[date.getUTCDay()];
}

export function dayMonth(month: number, day: number): string {
  return `${day} ${MONTHS[month - 1] ?? '?'}`;
}

export function formatIso(iso: string): string {
  const [year, month, day] = iso.split('-');
  return `${day}/${month}/${year}`;
}
