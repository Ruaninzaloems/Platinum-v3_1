import { CalendarLeave } from '../my-calendar/my-calendar.models';

/** Contracts of /api/leave/calendar (Leave Calendar, permission 3308): approved leave only. */

export interface OrganisationUnit {
  id: number;
  name: string;
  code: string | null;
  /** Divisions only: the department they belong to. */
  departmentId: number | null;
  enabled: boolean;
}

export interface CalendarLeaveTypeOption {
  id: number;
  description: string;
  color: string | null;
}

export interface CalendarFilters {
  departments: OrganisationUnit[];
  divisions: OrganisationUnit[];
  leaveTypes: CalendarLeaveTypeOption[];
}

export interface RosterEmployeeFacts {
  id: number;
  empCode: string | null;
  /** "Surname, First name". */
  name: string;
  departmentId: number | null;
  department: string | null;
  divisionId: number | null;
  division: string | null;
}

export interface RosterEmployee {
  employee: RosterEmployeeFacts;
  offDates: string[];
  leave: CalendarLeave[];
  scheduleError: string | null;
}

export interface RosterSummary {
  onLeaveToday: number;
  requestsInView: number;
  employeesInView: number;
  employeesOnLeaveInView: number;
  busiestDay: string | null;
  busiestDayCount: number;
}

export interface LeaveRoster {
  from: string;
  to: string;
  holidays: { date: string; name: string }[];
  employees: RosterEmployee[];
  summary: RosterSummary;
}

export interface RosterQuery {
  from: string;
  to: string;
  departmentId: number | null;
  divisionId: number | null;
  leaveTypeId: number | null;
  search: string;
  onlyWithLeave: boolean;
}

export type LeaveCalendarView = 'roster' | 'month';
