// External Billing API — Consumer Data & Categories.
// IDs are opaque strings. Money and consumption are decimal strings; null means unavailable / not applicable,
// which the UI must render differently from zero.

export type ConsumerType = 'Household' | 'Business' | 'Industrial' | 'NGO';

export type DataQuality =
  | 'measured' | 'estimated' | 'mixed' | 'unclassified'
  | 'noObservations' | 'notApplicable' | 'unitNotMapped';

export interface ExternalListMeta {
  snapshotId: string;
  asOf: string;
  pageSize: number;
  nextCursor: string | null;
  totalCount: number;
}

export interface ExternalList<T> {
  data: T[];
  meta: ExternalListMeta;
}

export interface ExternalFinancialYear {
  financialYear: string;
  startDate: string;
  endDate: string;
  hasBillingPeriods: boolean;
}

export interface ExternalConsumerSnapshot {
  snapshotId: string;
  municipalityCode: string;
  financialYear: string;
  asOf: string;
  expiresAt: string;
  referencePeriodStart: string | null;
  referencePeriodEnd: string | null;
  billingPeriodCount: number;
  sourceVersions: { sourceSystem: string; sourceDatabase: string; categoryBasis: string; calculationVersion: string };
}

export interface ExternalConsumerCategory {
  consumerCategoryId: string;
  code: string;
  name: string;
  type: ConsumerType | null;
  consumerCount: number;
  countingUnit: string;
  membershipPolicy: 'exclusive' | 'overlapping';
  propertyValueMin: string | null;
  propertyValueMax: string | null;
  propertyValueBasis: string | null;
  geographicAreaCode: string | null;
  geographicArea: string | null;
  isActive: boolean;
  isFlagged: boolean;
  flagReason: string | null;
  serviceCount: number;
  avgMonthlyConsumption: string | null;
  consumptionServiceCategoryId: string | null;
  consumptionUnit: string | null;
  updatedAt: string;
  recordVersion: string;
}

export interface ExternalConsumerCategoryDetail {
  category: ExternalConsumerCategory;
  classification: {
    basis: string;
    sourceTable: string;
    sourceId: string | null;
    sourceDescription: string | null;
    sourceEnabled: boolean;
    consumerTypeMapping: 'configured' | 'inferred' | 'unmapped';
  };
  snapshotId: string;
  sourceUpdatedAt: string;
}

export interface ExternalConsumerService {
  consumerServiceId: string;
  consumerCategoryId: string;
  serviceCategoryId: string;
  serviceCode: string;
  serviceCategoryName: string;
  consumerCount: number;
  countingUnit: string;
  isActive: boolean;
  avgConsumption: string | null;
  measurementUnit: string | null;
  consumptionPeriod: string;
  referencePeriodStart: string | null;
  referencePeriodEnd: string | null;
  totalConsumption: string | null;
  observationCount: number;
  averageDenominator: string;
  dataQuality: DataQuality;
  effectiveFrom: string;
  effectiveTo: string | null;
  updatedAt: string;
  recordVersion: string;
}

export interface ExternalConsumptionSummary {
  serviceCategoryId: string;
  serviceCode: string;
  serviceCategoryName: string;
  measurementUnit: string;
  consumptionPeriod: string;
  observationCount: number;
  totalConsumption: string;
  weightedAvgConsumption: string;
  averageDenominator: string;
}

export interface ExternalConsumerSummary {
  categoryCount: number;
  activeCategoryCount: number;
  flaggedCategoryCount: number;
  distinctConsumerCount: number | null;
  distinctConsumerCountReason: string | null;
  countingUnit: string;
  membershipPolicy: string;
  consumptionSummaries: ExternalConsumptionSummary[];
  snapshotId: string;
  asOf: string;
  referencePeriodStart: string | null;
  referencePeriodEnd: string | null;
  appliedFilters: Record<string, string>;
}

export interface ExternalConsumerCapabilities {
  canCreateCategory: boolean;
  canEditCategory: boolean;
  canSetFlags: boolean;
  canEditAssumptions: boolean;
  canEditServiceMemberships: boolean;
  canCalculateBills: boolean;
  reason: string;
}

export interface ExternalConsumerReferenceData {
  consumerTypes: ConsumerType[];
  countingUnits: string[];
  geographicAreas: { code: string; name: string }[];
  propertyValueBases: string[];
  services: { serviceCategoryId: string; serviceCode: string; serviceCategoryName: string; measurementUnit: string | null; metered: boolean }[];
  dataQualityValues: DataQuality[];
  capabilities: ExternalConsumerCapabilities;
}

export interface ConsumerCategoryFilter {
  consumerType?: ConsumerType;
  isActive?: boolean;
  isFlagged?: boolean;
  geographicAreaCode?: string;
  serviceCategoryId?: string;
  search?: string;
}

/** problem+json from the backend; `code` drives UI handling (e.g. SNAPSHOT_EXPIRED -> reload snapshot). */
export interface ExternalProblem {
  type?: string;
  title?: string;
  status: number;
  detail?: string;
  code?: string;
  correlationId?: string;
  source?: string;
  errors?: { field: string; message: string }[];
}
