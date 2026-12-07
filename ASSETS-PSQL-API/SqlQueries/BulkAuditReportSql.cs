namespace AssetManagement.SqlQueries;

public static class BulkAuditReportSql
{
    // PostgreSQL owns a separate set of job tables from SQL Server.
    // Only job-owned WIP source rows are used as additional evidence;
    // Run_ID is reused and cannot identify the upload that owns target rows.
    public const string Query = @"
WITH wip_sources AS (
    SELECT ""Upload_JobID""
    FROM ""Asset_WipTransfer_Source_Staging""
    WHERE ""Upload_JobID"" IS NOT NULL
    GROUP BY ""Upload_JobID""
),
uploads AS (
    SELECT j.*,
        CASE
            WHEN j.""UploadType"" = 6 OR s.""Upload_JobID"" IS NOT NULL THEN 'WIP Transfer'
            WHEN j.""UploadType"" = 2 THEN 'WIP Take-On'
            WHEN j.""UploadType"" IS NULL THEN 'Unresolved'
            ELSE 'Bulk Upload'
        END AS category
    FROM ""Asset_BulkUploadJobs"" j
    LEFT JOIN wip_sources s ON s.""Upload_JobID"" = j.""ID""
    WHERE (CAST(@fromDate AS timestamp) IS NULL OR j.""Date_Created"" >= CAST(@fromDate AS timestamp))
      AND (CAST(@toExclusive AS timestamp) IS NULL OR j.""Date_Created"" < CAST(@toExclusive AS timestamp))
),
audit_rows AS (
    SELECT
        j.""ID"" AS ""jobID"",
        j.""Filename"" AS ""uploadFilename"",
        CASE WHEN j.""UserId"" = 1 THEN 'Admin User'
             ELSE 'User ID ' || j.""UserId""::text END AS ""user"",
        j.category AS ""processCategory"",
        CASE
            WHEN j.category IN ('WIP Transfer', 'WIP Take-On') THEN j.category
            WHEN j.""UploadType"" = 3 OR j.""IsDonated"" = 1 THEN 'Donated'
            WHEN j.""UploadType"" = 4 THEN 'Take-On'
            WHEN j.""UploadType"" = 5 THEN 'Unbundling'
            WHEN j.category = 'Unresolved' THEN 'Not recorded'
            ELSE 'Bulk Upload'
        END AS ""type"",
        j.""RunID"" AS ""runID"",
        j.""Job_Status"" AS ""currentJobStatus"",
        j.""Processed""::integer AS ""processed"",
        j.""No_RecordsInserted"" AS ""recordedCount"",
        j.""Date_Created"" AS ""date_Created""
    FROM uploads j

    UNION ALL

    SELECT
        t.""ID"",
        t.""Filename"",
        CASE WHEN t.""UploadedBy"" = 1 THEN 'Admin User'
             WHEN t.""UploadedBy"" IS NULL THEN 'Not recorded'
             ELSE 'User ID ' || t.""UploadedBy""::text END,
        'Transaction',
        COALESCE(NULLIF(BTRIM(t.""TransactionType""), ''), 'Not recorded'),
        NULL::integer,
        t.""Status"",
        CASE WHEN COALESCE(t.""PostedRecords"", 0) > 0 THEN 1 ELSE 0 END,
        t.""PostedRecords"",
        t.""UploadedDate""
    FROM ""Asset_BulkTransactionJobs"" t
    WHERE (CAST(@fromDate AS timestamp) IS NULL OR t.""UploadedDate"" >= CAST(@fromDate AS timestamp))
      AND (CAST(@toExclusive AS timestamp) IS NULL OR t.""UploadedDate"" < CAST(@toExclusive AS timestamp))
)
SELECT ""jobID"", ""uploadFilename"", ""user"", ""processCategory"", ""type"",
       ""runID"", ""currentJobStatus"", ""processed"", ""recordedCount"", ""date_Created""
FROM audit_rows
ORDER BY ""date_Created"", ""processCategory"", ""jobID""";
}