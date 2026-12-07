import { BalanceUnit, DayExclusion, LeaveRequestStatus } from '../leave-requests/leave-requests.models';

/** Contract of GET /api/leave/self-service/calendar. Dates are ISO yyyy-MM-dd; times HH:mm:ss. */

export interface CalendarShift {
  shiftId: number;
  name: string;
  shortName: string | null;
  startTime: string | null;
  endTime: string | null;
  hours: number;
  isWorkingDay: boolean;
}

export interface CalendarLeave {
  date: string;
  leaveRequestId: number;
  status: LeaveRequestStatus;
  leaveTypeId: number;
  leaveType: string;
  leaveTypeColor: string | null;
  balanceUnit: BalanceUnit;
  portion: number;
  chargedUnits: number;
  exclusion: DayExclusion;
}

export interface CalendarDay {
  date: string;
  shift: CalendarShift | null;
  publicHoliday: string | null;
  leave: CalendarLeave[];
}

export interface EmployeeCalendar {
  employeeId: number;
  from: string;
  to: string;
  /** Why no shifts can be shown; leave and public holidays still are. */
  scheduleError: string | null;
  days: CalendarDay[];
}

export type CalendarView = 'month' | 'year';

/** CSS class per status: approved solid, awaiting approval striped, draft outlined. */
export const LEAVE_STATUS_STYLE: Record<LeaveRequestStatus, string> = {
  Approved: 'approved',
  Submitted: 'pending',
  CancellationRequested: 'pending',
  Draft: 'draft',
  Declined: 'draft',
  Cancelled: 'draft',
};

export const NEUTRAL_LEAVE_COLOR = '#64748b';

/** "07:30" from "07:30:00". */
export function shortTime(time: string | null): string {
  return time ? time.slice(0, 5) : '';
}
