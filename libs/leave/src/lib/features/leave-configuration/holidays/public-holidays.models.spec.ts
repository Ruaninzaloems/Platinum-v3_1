import {
  appliesOf,
  daysInMonth,
  firstPastDifference,
  occurrenceIn,
  weekdayOf,
} from './public-holidays.models';

describe('public holiday rules (client mirror of the server)', () => {
  const every = { month: 9, day: 24, yearFrom: 2020, yearTo: 9999, enabled: true };

  it('finds the date in a year only within the range, and 29 February only in leap years', () => {
    expect(occurrenceIn(every, 2026)).toBe('2026-09-24');
    expect(occurrenceIn(every, 2019)).toBeNull();
    const leap = { month: 2, day: 29, yearFrom: 2024, yearTo: 9999, enabled: true };
    expect(occurrenceIn(leap, 2028)).toBe('2028-02-29');
    expect(occurrenceIn(leap, 2027)).toBeNull();
    expect(occurrenceIn({ ...every, yearTo: null }, 2026)).toBeNull();
  });

  it('detects changes that alter past holiday dates', () => {
    const today = '2026-10-15';
    expect(firstPastDifference(null, every, today)).toBe('2020-09-24');
    expect(firstPastDifference(every, { ...every, enabled: false }, today)).toBe('2020-09-24');
    expect(firstPastDifference(every, { ...every, yearTo: 2025 }, today)).toBe('2026-09-24');
    expect(firstPastDifference(every, { ...every }, today)).toBeNull();
    expect(
      firstPastDifference(
        null,
        { month: 11, day: 4, yearFrom: 2026, yearTo: 2026, enabled: true },
        today,
      ),
    ).toBeNull();
  });

  it('describes the applicability choice and the days in a month', () => {
    expect(appliesOf(2026, 9999)).toBe('every');
    expect(appliesOf(2026, 2026)).toBe('only');
    expect(appliesOf(2024, 2030)).toBe('range');
    expect(daysInMonth(2)).toBe(29);
    expect(daysInMonth(4)).toBe(30);
  });

  it('names weekdays of calendar dates without time zone shifts', () => {
    expect(weekdayOf('2026-08-09')).toBe('Sunday');
    expect(weekdayOf('2026-08-10')).toBe('Monday');
    expect(weekdayOf('9999-12-31')).toBe('Friday');
  });
});
