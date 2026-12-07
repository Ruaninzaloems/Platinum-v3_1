import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTooltipModule } from '@angular/material/tooltip';
import { Router } from '@angular/router';
import { Subject, debounceTime } from 'rxjs';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';

import { LeaveAuthService } from '../../../core/leave-auth.service';
import { Permission } from '../../../core/auth/permissions';
import { toIsoDate } from '../../../core/dates';
import { formatIsoDate } from '../leave-requests/leave-requests.models';
import { CalendarLeave, NEUTRAL_LEAVE_COLOR } from '../my-calendar/my-calendar.models';
import {
  CalendarFilters,
  LeaveCalendarView,
  LeaveRoster,
  RosterEmployee,
} from './leave-calendar.models';
import { LeaveCalendarService } from './leave-calendar.service';

const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
const WEEKDAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];
const MAX_CHIPS = 4;

interface RosterColumn {
  iso: string;
  day: number;
  weekday: string;
  weekend: boolean;
  holiday: string | null;
  onLeave: number;
}

interface MonthEntry {
  employee: RosterEmployee;
  leave: CalendarLeave;
}

/**
 * Leave Management › Leave Calendar (permission 3308): APPROVED leave of all employees. Roster view (one row per
 * employee, one column per day, with a "people on leave" row) and a month grid like a wall calendar. Filters: department,
 * division (current position), leave type, search, and whether to list employees without leave.
 */
@Component({
  selector: 'app-leave-calendar',
  imports: [FormsModule, MatIconModule, MatProgressSpinnerModule, MatTooltipModule],
  templateUrl: './leave-calendar.html',
  styleUrl: './leave-calendar.scss',
})
export class LeaveCalendarPage {
  private readonly calendar = inject(LeaveCalendarService);
  private readonly auth = inject(LeaveAuthService);
  private readonly router = inject(Router);
  private readonly searches = new Subject<string>();

  protected readonly weekdays = WEEKDAYS;
  protected readonly date = formatIsoDate;
  protected readonly todayIso = toIsoDate(new Date());
  protected readonly maxChips = MAX_CHIPS;
  /** Requests open in Capture Leave (HR) when the user may use it. */
  protected readonly canOpenRequests = computed(() => this.auth.has(Permission.CaptureLeave));

  protected readonly view = signal<LeaveCalendarView>('roster');
  protected readonly month = signal(new Date(new Date().getFullYear(), new Date().getMonth(), 1));
  protected readonly filters = signal<CalendarFilters | null>(null);
  protected readonly roster = signal<LeaveRoster | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);

  protected readonly departmentId = signal<number | null>(null);
  protected readonly divisionId = signal<number | null>(null);
  protected readonly leaveTypeId = signal<number | null>(null);
  protected readonly search = signal('');
  protected readonly onlyWithLeave = signal(true);

  protected readonly title = computed(() => `${MONTHS[this.month().getMonth()]} ${this.month().getFullYear()}`);

  /** Divisions of the chosen department (all when none is chosen). */
  protected readonly divisions = computed(() => {
    const departmentId = this.departmentId();
    return (this.filters()?.divisions ?? []).filter((d) => departmentId === null || d.departmentId === departmentId);
  });

  private readonly holidayByIso = computed(() => new Map((this.roster()?.holidays ?? []).map((h) => [h.date, h.name])));

  /** Roster columns: each day of the month, with the number of employees on leave. */
  protected readonly columns = computed<RosterColumn[]>(() => {
    const month = this.month();
    const last = new Date(month.getFullYear(), month.getMonth() + 1, 0).getDate();
    const counts = new Map<string, Set<number>>();
    for (const row of this.roster()?.employees ?? []) {
      for (const leave of row.leave) {
        counts.set(leave.date, (counts.get(leave.date) ?? new Set()).add(row.employee.id));
      }
    }
    return Array.from({ length: last }, (_, i) => {
      const date = new Date(month.getFullYear(), month.getMonth(), i + 1);
      const iso = toIsoDate(date);
      const weekday = WEEKDAYS[(date.getDay() + 6) % 7];
      return { iso, day: i + 1, weekday, weekend: weekday === 'Sat' || weekday === 'Sun', holiday: this.holidayByIso().get(iso) ?? null, onLeave: counts.get(iso)?.size ?? 0 };
    });
  });

  /** Per employee: off dates and leave by date, for quick cell lookups. */
  protected readonly rows = computed(() =>
    (this.roster()?.employees ?? []).map((row) => ({
      row,
      off: new Set(row.offDates),
      leave: new Map(row.leave.map((leave) => [leave.date, leave])),
    })),
  );

  /** Month grid: whole weeks, each day with the employees on leave. */
  protected readonly weeks = computed(() => {
    const month = this.month();
    const byDate = new Map<string, MonthEntry[]>();
    for (const employee of this.roster()?.employees ?? []) {
      for (const leave of employee.leave) {
        byDate.set(leave.date, [...(byDate.get(leave.date) ?? []), { employee, leave }]);
      }
    }
    const [from, to] = this.range('month');
    const weeks: { iso: string; date: Date; inMonth: boolean; entries: MonthEntry[]; holiday: string | null }[][] = [];
    for (let date = parseIso(from); toIsoDate(date) <= to; date = new Date(date.getFullYear(), date.getMonth(), date.getDate() + 1)) {
      if ((date.getDay() + 6) % 7 === 0) {
        weeks.push([]);
      }
      const iso = toIsoDate(date);
      weeks[weeks.length - 1].push({ iso, date, inMonth: date.getMonth() === month.getMonth(), entries: byDate.get(iso) ?? [], holiday: this.holidayByIso().get(iso) ?? null });
    }
    return weeks;
  });

  protected readonly legend = computed(() => {
    const types = new Map<number, { name: string; color: string }>();
    for (const row of this.roster()?.employees ?? []) {
      for (const leave of row.leave) {
        types.set(leave.leaveTypeId, { name: leave.leaveType, color: leave.leaveTypeColor ?? NEUTRAL_LEAVE_COLOR });
      }
    }
    return [...types.values()];
  });

  constructor() {
    this.searches.pipe(debounceTime(350), takeUntilDestroyed()).subscribe(() => this.load());
    this.calendar.filters().subscribe({ next: (filters) => this.filters.set(filters), error: () => this.filters.set(null) });
    this.load();
  }

  protected load(): void {
    const [from, to] = this.range(this.view());
    this.loading.set(true);
    this.loadFailed.set(false);
    this.calendar
      .roster({
        from,
        to,
        departmentId: this.departmentId(),
        divisionId: this.divisionId(),
        leaveTypeId: this.leaveTypeId(),
        search: this.search(),
        onlyWithLeave: this.onlyWithLeave(),
      })
      .subscribe({
        next: (roster) => {
          this.roster.set(roster);
          this.loading.set(false);
        },
        error: () => {
          this.loadFailed.set(true);
          this.loading.set(false);
        },
      });
  }

  protected setView(view: LeaveCalendarView): void {
    if (view !== this.view()) {
      this.view.set(view);
      this.load();
    }
  }

  protected move(step: number): void {
    this.month.update((month) => new Date(month.getFullYear(), month.getMonth() + step, 1));
    this.load();
  }

  protected goToday(): void {
    const today = new Date();
    this.month.set(new Date(today.getFullYear(), today.getMonth(), 1));
    this.load();
  }

  protected setDepartment(value: number | null): void {
    this.departmentId.set(value);
    if (value !== null && !this.divisions().some((d) => d.id === this.divisionId())) {
      this.divisionId.set(null);
    }
    this.load();
  }

  protected setFilter(signalToSet: 'division' | 'type', value: number | null): void {
    (signalToSet === 'division' ? this.divisionId : this.leaveTypeId).set(value);
    this.load();
  }

  protected setOnlyWithLeave(value: boolean): void {
    this.onlyWithLeave.set(value);
    this.load();
  }

  protected onSearch(value: string): void {
    this.search.set(value);
    this.searches.next(value);
  }

  protected color(leave: CalendarLeave): string {
    return leave.leaveTypeColor ?? NEUTRAL_LEAVE_COLOR;
  }

  protected leaveTip(employee: RosterEmployee, leave: CalendarLeave): string {
    return `${employee.employee.name} · ${leave.leaveType}${leave.portion < 1 ? ' (half day)' : ''} · ${this.date(leave.date)}`;
  }

  protected moreTip(entries: MonthEntry[]): string {
    return entries.slice(MAX_CHIPS).map((e) => `${e.employee.employee.name} – ${e.leave.leaveType}`).join('\n');
  }

  protected openRequest(leave: CalendarLeave): void {
    if (this.canOpenRequests()) {
      void this.router.navigate(['/leave/leave-management/capture', leave.leaveRequestId]);
    }
  }

  /** Roster: the month itself. Month grid: whole weeks around it (Monday first). */
  private range(view: LeaveCalendarView): [string, string] {
    const month = this.month();
    const first = month;
    const last = new Date(month.getFullYear(), month.getMonth() + 1, 0);
    if (view === 'roster') {
      return [toIsoDate(first), toIsoDate(last)];
    }
    const start = new Date(first.getFullYear(), first.getMonth(), first.getDate() - ((first.getDay() + 6) % 7));
    const end = new Date(last.getFullYear(), last.getMonth(), last.getDate() + ((7 - last.getDay()) % 7));
    return [toIsoDate(start), toIsoDate(end)];
  }
}

function parseIso(iso: string): Date {
  const [year, month, day] = iso.split('-').map(Number);
  return new Date(year, month - 1, day);
}
