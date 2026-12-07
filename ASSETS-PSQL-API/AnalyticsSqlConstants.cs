namespace AssetManagement;

/// <summary>
/// Shared SQL query constants for AnalyticsController (PostgreSQL variant).
/// Keeping these here lets the test project reference the exact production SQL
/// so any change to the filter logic immediately breaks the related integration tests.
/// </summary>
public static class AnalyticsSqlConstants
{
    /// <summary>
    /// Department breakdown query used in the dashboard GET.
    /// Filters out assets with an active (non-reversed) approved disposal.
    /// Reversed disposals (IsReversed = 1) cause the asset to re-appear.
    /// </summary>
    public const string DepartmentBreakdownSql = @"
            SELECT COALESCE(dept.""DepartmentDesc"", 'Unassigned') as department_name, COUNT(*) as count
            FROM ""Asset_Register_Items"" a
            LEFT JOIN ""Const_Department"" dept
                ON dept.""Department_ID""::text = NULLIF(TRIM(a.""MunicipalDepartment_ID""), '')
            WHERE NOT EXISTS (
                SELECT 1 FROM ""Asset_Disposal"" d
                WHERE d.""AssetItemID"" = a.""AssetRegisterItem_ID""
                  AND d.""Status"" = 'Approved'
                  AND COALESCE(d.""IsReversed"", 0) = 0
            )
            GROUP BY dept.""DepartmentDesc""
            ORDER BY count DESC";
}
