-- Transaction Reversals: IsReversed flag on ART + Asset_Reversal_Requests table
ALTER TABLE "Asset_Register_Transactions" ADD COLUMN IF NOT EXISTS "IsReversed" BOOLEAN NOT NULL DEFAULT FALSE;

-- IsReversed flag on specialized transaction tables
ALTER TABLE "Asset_Depreciation" ADD COLUMN IF NOT EXISTS "IsReversed" SMALLINT NOT NULL DEFAULT 0;
ALTER TABLE "Asset_Impairment"   ADD COLUMN IF NOT EXISTS "IsReversed" SMALLINT NOT NULL DEFAULT 0;
ALTER TABLE "Asset_Revaluations" ADD COLUMN IF NOT EXISTS "IsReversed" SMALLINT NOT NULL DEFAULT 0;

CREATE TABLE IF NOT EXISTS "Asset_Reversal_Requests" (
    "ReversalRequest_ID"        SERIAL          PRIMARY KEY,
    "AssetRegisterItem_ID"      INTEGER         NOT NULL,
    "PivotTransactionID"        INTEGER         NOT NULL,
    "ReversalReason"            TEXT            NOT NULL,
    "Status"                    VARCHAR(20)     NOT NULL DEFAULT 'Pending',
    "RequestedBy"               INTEGER         NOT NULL DEFAULT 1,
    "RequestedDate"             TIMESTAMP       NOT NULL DEFAULT NOW(),
    "ApprovedBy"                INTEGER         NULL,
    "ApprovedDate"              TIMESTAMP       NULL,
    "RejectedBy"                INTEGER         NULL,
    "RejectedDate"              TIMESTAMP       NULL,
    "RejectionReason"           TEXT            NULL,
    "FinancialYear"             VARCHAR(20)     NULL,
    "FinancialPeriod"           INTEGER         NULL,
    "ReversalGLGuid"            VARCHAR(50)     NULL,
    "Notes"                     TEXT            NULL
);
