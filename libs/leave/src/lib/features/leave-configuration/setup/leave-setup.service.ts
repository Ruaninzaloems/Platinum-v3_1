import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { environment } from '../../../environment';
/** Editable Leave Setup values; dates are ISO `yyyy-MM-dd`. */
export interface LeaveSetupSettings {
  enableLeave: boolean;
  leaveStartDate: string | null;
  sendEmailNotifications: boolean;
  sendSmsNotifications: boolean;
  approvalReminderAfterDays: number | null;
  approvalReminderRepeatDays: number | null;
  escalationDurationDays: number;
  notificationForfeitLeaveDays: number | null;
  priorFinancialYearProcessingMonths: number;
  /** Platinum Leave may grant its own permissions to roles (the Permissions tab, 3312). */
  allowPermissionMaintenance: boolean;
  /** The single Leave Master Approver position (Payroll_Position.Position_ID); null = none. */
  masterApproverPositionId: number | null;
}

/** A position for the Master Approver, with who holds its authority today (acting replaces the incumbent). */
export interface MasterApproverPosition {
  positionId: number;
  code: string | null;
  description: string;
  isActive: boolean;
  holderEmployeeId: number | null;
  holderName: string | null;
  holderIsActing: boolean;
  isVacant: boolean;
}

export interface MasterApproverHistoryEntry {
  id: number;
  previousPositionId: number | null;
  previousPosition: string | null;
  positionId: number | null;
  position: string | null;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
}

export interface LeaveSetup extends LeaveSetupSettings {
  /** False until the setup has been saved once; the values are then defaults. */
  isConfigured: boolean;
  masterApprover: MasterApproverPosition | null;
  /** User_UserDetail.User_ID; the name is null if the user was not found. */
  createdBy: number | null;
  createdByName: string | null;
  createdDate: string | null;
  modifiedBy: number | null;
  modifiedByName: string | null;
  modifiedDate: string | null;
}

@Injectable({ providedIn: 'root' })
export class LeaveSetupService {
  private readonly http = inject(HttpClient);

  get(): Observable<LeaveSetup> {
    return this.http.get<LeaveSetup>(`${environment.apiPrefix}/leave/setup`);
  }

  save(settings: LeaveSetupSettings): Observable<LeaveSetup> {
    return this.http.put<LeaveSetup>(`${environment.apiPrefix}/leave/setup`, settings);
  }

  /** Enabled positions that are not obsolete, for the Master Approver picker. */
  positions(): Observable<MasterApproverPosition[]> {
    return this.http.get<MasterApproverPosition[]>(`${environment.apiPrefix}/leave/setup/positions`);
  }

  masterApproverHistory(): Observable<MasterApproverHistoryEntry[]> {
    return this.http.get<MasterApproverHistoryEntry[]>(`${environment.apiPrefix}/leave/setup/master-approver/history`);
  }
}
