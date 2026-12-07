import { Injectable } from '@angular/core';
import { NativeDateAdapter } from '@angular/material/core';

const DAY_MONTH_YEAR = /^\s*(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})\s*$/;

/**
 * Platinum displays dates as dd/MM/yyyy (en-GB locale). The native adapter formats that correctly but
 * parses typed input with Date.parse, which reads 01/03/2026 as 3 January; this parses day-first.
 */
@Injectable()
export class DayFirstDateAdapter extends NativeDateAdapter {
  override parse(value: unknown, parseFormat?: unknown): Date | null {
    if (typeof value === 'string') {
      if (!value.trim()) {
        return null;
      }
      const match = DAY_MONTH_YEAR.exec(value);
      if (!match) {
        return this.invalid();
      }
      const [day, month, year] = [Number(match[1]), Number(match[2]), Number(match[3])];
      const date = new Date(year, month - 1, day);
      return date.getMonth() === month - 1 ? date : this.invalid();
    }
    return super.parse(value, parseFormat);
  }
}

/** Calendar date (no time zone) as the API's ISO `yyyy-MM-dd`. */
export function toIsoDate(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

/** Parses the API's ISO `yyyy-MM-dd` as a local calendar date. */
export function fromIsoDate(value: string): Date {
  const [year, month, day] = value.split('-').map(Number);
  return new Date(year, month - 1, day);
}
