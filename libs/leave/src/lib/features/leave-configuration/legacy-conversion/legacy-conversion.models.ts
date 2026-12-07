/** GET /api/leave/legacy-conversion/status. */
export interface ConversionStatus {
  available: boolean;
  reason: string | null;
  leaveStartDate: string | null;
}

export interface ConversionSetting {
  label: string;
  value: string;
}

export interface PlannedRule {
  priority: number;
  description: string;
  servicePeriod: string;
  accrual: string;
  maxAccumulation: string | null;
  forfeit: string;
  paymentType: string;
  /** Half Pay or No Pay: often wrong in the legacy data. */
  paymentNeedsCheck: boolean;
  commitment: string;
  startDate: string;
  endDate: string | null;
  warnings: string[];
}

/** A legacy Absence Type and the V2 Leave Type it would become. */
export interface PlannedLeaveType {
  absenceTypeId: number;
  legacyName: string;
  canConvert: boolean;
  reasons: string[];
  warnings: string[];
  description: string | null;
  classification: string | null;
  startDate: string | null;
  endDate: string | null;
  settings: ConversionSetting[];
  rules: PlannedRule[];
  skippedRules: { name: string; reason: string }[];
}

export interface PlannedSchemeLink {
  absenceTypeId: number;
  name: string;
  leaveTypeCanConvert: boolean;
}

export interface PlannedScheme {
  legacySchemeId: number;
  legacyName: string;
  canConvert: boolean;
  reasons: string[];
  warnings: string[];
  description: string | null;
  conditionOfService: string | null;
  startDate: string | null;
  endDate: string | null;
  links: PlannedSchemeLink[];
}

/** GET /api/leave/legacy-conversion/preview. */
export interface ConversionPreview {
  leaveStartDate: string;
  notes: string[];
  leaveTypes: PlannedLeaveType[];
  schemes: PlannedScheme[];
}

/** POST /api/leave/legacy-conversion/convert response. */
export interface ConversionResult {
  leaveStartDate: string;
  leaveTypes: { id: number; absenceTypeId: number; description: string; ruleCount: number }[];
  schemes: {
    id: number;
    legacySchemeId: number;
    description: string;
    linkCount: number;
    droppedLinks: string[];
  }[];
  skippedLeaveTypes: number;
  skippedSchemes: number;
}
