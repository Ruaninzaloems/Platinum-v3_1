import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTooltipModule } from '@angular/material/tooltip';
import { Router, RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import {
  CaptureContext,
  LeaveRequestSummary,
  STATUS_LABELS,
  formatIsoDate,
  formatUnits,
} from '../leave-requests/leave-requests.models';
import { LeaveRequestsService } from '../leave-requests/leave-requests.service';
import {
  CalendarDay,
  CalendarLeave,
  CalendarView,
  EmployeeCalendar,
  LEAVE_STATUS_STYLE,
  NEUTRAL_LEAVE_COLOR,
  shortTime,
} from './my-calendar.models';

const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
const WEEKDAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];

interface MonthCell {
  day: CalendarDay | null;
  date: Date;
  iso: string;
  inMonth: boolean;
}

/**
 * Leave Management › My Calendar (Self-Service): the signed-in employee's shifts (from their rotation), public holidays
 * and leave of every status. Month view with a side panel (balances, upcoming leave, selection), and a year view.
 * Selecting two days opens Request Leave with those dates.
 */
@Component({
  selector: 'app-my-calendar',
  imports: [RouterLink, MatIconModule, MatProgressSpinnerModule, MatTooltipModule],
  templateUrl: './my-calendar.html',
  styleUrl: './my-calendar.scss',
})
export class MyCalendarPage {
  private readonly requests = inject(LeaveRequestsService);
  private readonly router = inject(Router);

  protected readonly weekdays = WEEKDAYS;
  protected readonly months = MONTHS;
  protected readonly dayNumbers = Array.from({ length: 31 }, (_, i) => i + 1);
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly date = formatIsoDate;
  protected readonly units = formatUnits;
  protected readonly time = shortTime;
  protected readonly todayIso = toIsoDate(new Date());

  protected readonly view = signal<CalendarView>('month');
  /** First day of the month shown (month view) or 1 January of the year shown (year view). */
  protected readonly anchor = signal(firstOfMonth(new Date()));

  protected readonly calendar = signal<EmployeeCalendar | null>(null);
  protected readonly context = signal<CaptureContext | null>(null);
  protected readonly upcoming = signal<LeaveRequestSummary[]>([]);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal<string | null>(null);

  /** Selected range (inclusive, ISO); the end is null while choosing it. */
  protected readonly selection = signal<{ start: string; end: string | null } | null>(null);

  protected readonly title = computed(() => {
    const anchor = this.anchor();
    return this.view() === 'month' ? `${MONTHS[anchor.getMonth()]} ${anchor.getFullYear()}` : String(anchor.getFullYear());
  });

  private readonly dayByIso = computed(() => new Map((this.calendar()?.days ?? []).map((day) => [day.date, day])));

  /** Whole weeks, Monday first, covering the month. */
  protected readonly weeks = computed<MonthCell[][]>(() => {
    const anchor = this.anchor();
    const start = mondayOnOrBefore(anchor);
    const lastOfMonth = new Date(anchor.getFullYear(), anchor.getMonth() + 1, 0);
    const end = sundayOnOrAfter(lastOfMonth);
    const weeks: MonthCell[][] = [];
    for (let date = new Date(start); date <= end; date = addDays(date, 1)) {
      if (date.getDay() === 1) {
        weeks.push([]);
      }
      const iso = toIsoDate(date);
      weeks[weeks.length - 1].push({ day: this.dayByIso().get(iso) ?? null, date: new Date(date), iso, inMonth: date.getMonth() === anchor.getMonth() });
    }
    return weeks;
  });

  /** Year view: one row per month, one cell per day number (null where the month is shorter). */
  protected readonly yearRows = computed(() => {
    const year = this.anchor().getFullYear();
    return MONTHS.map((name, month) => ({
      name,
      month,
      cells: this.dayNumbers.map((dayNumber) => {
        const date = new Date(year, month, dayNumber);
        if (date.getMonth() !== month) {
          return null;
        }
        const iso = toIsoDate(date);
        return { iso, day: this.dayByIso().get(iso) ?? null, weekday: WEEKDAYS[(date.getDay() + 6) % 7] };
      }),
    }));
  });

  /** Leave types on screen, for the legend. */
  protected readonly legendTypes = computed(() => {
    const types = new Map<number, { name: string; color: string }>();
    for (const day of this.calendar()?.days ?? []) {
      for (const leave of day.leave) {
        types.set(leave.leaveTypeId, { name: leave.leaveType, color: leave.leaveTypeColor ?? NEUTRAL_LEAVE_COLOR });
      }
    }
    return [...types.values()];
  });

  /** Balances per Leave Type, summed over its deduction priorities. */
  protected readonly balances = computed(() =>
    (this.context()?.leaveTypes ?? []).map((type) => ({
      name: type.description,
      unit: type.balanceUnit,
      available: type.balances.reduce((total, b) => total + b.available, 0),
      pending: type.balances.reduce((total, b) => total + b.pending, 0),
    })),
  );

  protected readonly selectionRange = computed(() => {
    const selection = this.selection();
    if (!selection) {
      return null;
    }
    const end = selection.end ?? selection.start;
    const [from, to] = selection.start <= end ? [selection.start, end] : [end, selection.start];
    const days = Math.round((fromIsoDate(to).getTime() - fromIsoDate(from).getTime()) / 86_400_000) + 1;
    return { from, to, days, complete: selection.end !== null };
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    const [from, to] = this.range();
    this.loading.set(true);
    this.loadFailed.set(null);
    forkJoin({
      calendar: this.requests.myCalendar(from, to),
      context: this.requests.context('self', null),
      requests: this.requests.list('self'),
    }).subscribe({
      next: ({ calendar, context, requests }) => {
        this.calendar.set(calendar);
        this.context.set(context);
        this.upcoming.set(
          requests
            .filter((r) => r.endDate >= this.todayIso && r.status !== 'Cancelled' && r.status !== 'Declined')
            .sort((a, b) => a.startDate.localeCompare(b.startDate))
            .slice(0, 6),
        );
        this.loading.set(false);
      },
      error: (error) => {
        this.loadFailed.set(
          error?.status === 403
            ? (error.error?.title ?? 'Your user is not linked to an employee record.')
            : 'Check that the Platinum Leave API is running, then try again.',
        );
        this.loading.set(false);
      },
    });
  }

  protected setView(view: CalendarView): void {
    if (view === this.view()) {
      return;
    }
    this.view.set(view);
    this.anchor.update((anchor) => (view === 'year' ? new Date(anchor.getFullYear(), 0, 1) : firstOfMonth(anchor)));
    this.load();
  }

  protected move(step: number): void {
    this.anchor.update((anchor) =>
      this.view() === 'month'
        ? new Date(anchor.getFullYear(), anchor.getMonth() + step, 1)
        : new Date(anchor.getFullYear() + step, 0, 1),
    );
    this.load();
  }

  protected goToday(): void {
    const today = new Date();
    this.anchor.set(this.view() === 'month' ? firstOfMonth(today) : new Date(today.getFullYear(), 0, 1));
    this.load();
  }

  protected openMonth(month: number): void {
    this.view.set('month');
    this.anchor.set(new Date(this.anchor().getFullYear(), month, 1));
    this.load();
  }

  /** First click starts a range, the second click ends it; a third starts again. */
  protected pick(iso: string): void {
    const selection = this.selection();
    this.selection.set(selection && selection.end === null ? { start: selection.start, end: iso } : { start: iso, end: null });
  }

  protected clearSelection(): void {
    this.selection.set(null);
  }

  protected isSelected(iso: string): boolean {
    const range = this.selectionRange();
    return !!range && iso >= range.from && iso <= range.to;
  }

  protected requestLeave(): void {
    const range = this.selectionRange();
    void this.router.navigate(['/leave/leave-management/my-leave/new'], {
      queryParams: range ? { from: range.from, to: range.to } : {},
    });
  }

  protected openRequest(event: Event, leave: CalendarLeave): void {
    event.stopPropagation();
    void this.router.navigate(['/leave/leave-management/my-leave', leave.leaveRequestId]);
  }

  protected leaveClass(leave: CalendarLeave): string {
    return LEAVE_STATUS_STYLE[leave.status];
  }

  protected color(leave: CalendarLeave): string {
    return leave.leaveTypeColor ?? NEUTRAL_LEAVE_COLOR;
  }

  protected shiftLabel(day: CalendarDay | null): string {
    const shift = day?.shift;
    if (!shift) {
      return '';
    }
    if (!shift.isWorkingDay) {
      return 'Off';
    }
    const times = shift.startTime && shift.endTime ? ` ${this.time(shift.startTime)}–${this.time(shift.endTime)}` : '';
    return `${shift.shortName ?? shift.name}${times}`;
  }

  protected dayTooltip(day: CalendarDay | null, iso: string): string {
    const parts = [this.date(iso)];
    if (day?.shift) {
      parts.push(day.shift.isWorkingDay ? `${day.shift.name} (${day.shift.hours}h)` : day.shift.name);
    }
    if (day?.publicHoliday) {
      parts.push(day.publicHoliday);
    }
    for (const leave of day?.leave ?? []) {
      parts.push(`${leave.leaveType}${leave.portion < 1 ? ' (half day)' : ''} – ${STATUS_LABELS[leave.status]}`);
    }
    return parts.join(' · ');
  }

  /** The date range to load: whole weeks around the month, or the whole year. */
  private range(): [string, string] {
    const anchor = this.anchor();
    if (this.view() === 'year') {
      return [toIsoDate(new Date(anchor.getFullYear(), 0, 1)), toIsoDate(new Date(anchor.getFullYear(), 11, 31))];
    }
    const lastOfMonth = new Date(anchor.getFullYear(), anchor.getMonth() + 1, 0);
    return [toIsoDate(mondayOnOrBefore(anchor)), toIsoDate(sundayOnOrAfter(lastOfMonth))];
  }
}

function firstOfMonth(date: Date): Date {
  return new Date(date.getFullYear(), date.getMonth(), 1);
}

function addDays(date: Date, days: number): Date {
  return new Date(date.getFullYear(), date.getMonth(), date.getDate() + days);
}

function mondayOnOrBefore(date: Date): Date {
  return addDays(date, -((date.getDay() + 6) % 7));
}

function sundayOnOrAfter(date: Date): Date {
  return addDays(date, (7 - date.getDay()) % 7);
}
