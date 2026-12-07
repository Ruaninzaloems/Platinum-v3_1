import { HistoryFieldChange } from '../types/leave-types.models';

/** Contracts of /api/leave/reasons. Each reason belongs to one V2 Leave Type, fixed after creation. */

export interface LeaveReasonListItem {
  id: number;
  version: number;
  leaveTypeId: number;
  leaveType: string;
  /** The Leave Type has ended: its reasons stay editable, but no new ones can be added. */
  leaveTypeEnded: boolean;
  description: string;
  enabled: boolean;
  lastChanged: string;
  lastChangedBy: number;
  lastChangedByName: string | null;
}

export interface LeaveReasonTypeOption {
  id: number;
  description: string;
  startDate: string;
  endDate: string | null;
  ended: boolean;
}

export interface LeaveReason {
  id: number;
  version: number;
  leaveTypeId: number;
  leaveType: string;
  leaveTypeEnded: boolean;
  description: string;
  enabled: boolean;
  /** Effective date the server records for changes made now. */
  today: string;
  createdBy: number;
  createdByName: string | null;
  createdDate: string;
  modifiedBy: number | null;
  modifiedByName: string | null;
  modifiedDate: string | null;
}

export interface LeaveReasonValues {
  leaveTypeId: number | null;
  description: string;
  enabled: boolean;
}

export interface LeaveReasonHistoryEntry {
  id: number;
  changeType: 'Created' | 'Updated' | 'Enabled' | 'Disabled';
  effectiveDate: string;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
  changes: HistoryFieldChange[];
}

export type StatusFilter = 'all' | 'enabled' | 'disabled';
