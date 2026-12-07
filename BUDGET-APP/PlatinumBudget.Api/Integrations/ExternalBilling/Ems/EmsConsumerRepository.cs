using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

// Plain settable classes: Dapper maps these by column name without depending on constructor signatures.
public sealed class PeriodRow
{
    public int PeriodId { get; set; }
    public int? PeriodInFinancialYear { get; set; }
    public string FinancialYear { get; set; } = string.Empty;
    public string? ProcessingMonth { get; set; }
    public bool MonthEndProcessed { get; set; }
}

public sealed class CategoryRow
{
    public int? NtpcId { get; set; }
    public string? Description { get; set; }
    public bool Enabled { get; set; }
    public DateTime? SourceModified { get; set; }
    public int ConsumerCount { get; set; }
}

public sealed class ServiceTypeRow
{
    public int ServiceTypeId { get; set; }
    public string? Description { get; set; }
    public DateTime? SourceModified { get; set; }
}

public sealed class MembershipRow
{
    public int? NtpcId { get; set; }
    public int ServiceTypeId { get; set; }
    public int ConsumerCount { get; set; }
}

public sealed class ConsumptionRow
{
    public int? NtpcId { get; set; }
    public int ServiceTypeId { get; set; }
    public int Observations { get; set; }
    public decimal Total { get; set; }
    public int EstimatedObservations { get; set; }
}

public sealed record ConsumerSourceData(
    IReadOnlyList<CategoryRow> Categories,
    IReadOnlyList<ServiceTypeRow> ServiceTypes,
    IReadOnlyList<MembershipRow> Memberships,
    IReadOnlyList<ConsumptionRow> Consumption,
    int DistinctConsumerCount);

/// <summary>
/// Read-only access to the EMS billing tables. Every statement is a SELECT (plus a session temp table);
/// nothing in the EMS database is modified.
/// Category basis: the NT property category of the account's unit partition, falling back to the unit.
/// </summary>
public sealed class EmsConsumerRepository(IConfiguration configuration, IOptions<Dictionary<string, MunicipalityOptions>> municipalities,
    IOptions<ConsumerDataOptions> options)
{
    private readonly ConsumerDataOptions _opt = options.Value;

    private SqlConnection Open(string municipalityCode)
    {
        if (!municipalities.Value.TryGetValue(municipalityCode, out var m))
            throw ApiProblemException.NotFound("UNKNOWN_MUNICIPALITY", $"Municipality '{municipalityCode}' is not configured.");
        var cs = configuration.GetConnectionString(m.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException($"Connection string '{m.ConnectionStringName}' is missing.");
        return new SqlConnection(cs);
    }

    public async Task<IReadOnlyList<string>> GetFinancialYearsAsync(string municipalityCode, CancellationToken ct)
    {
        await using var cn = Open(municipalityCode);
        var raw = await cn.QueryAsync<string>(new CommandDefinition(
            "SELECT DISTINCT FinancialYear FROM dbo.Billing_Period WHERE FinancialYear IS NOT NULL",
            commandTimeout: _opt.SqlCommandTimeoutSeconds, cancellationToken: ct));
        return raw.Select(NormaliseFinancialYear).OfType<string>().Distinct().OrderByDescending(y => y).ToList();
    }

    public async Task<IReadOnlyList<PeriodRow>> GetPeriodsAsync(string municipalityCode, int startYear, CancellationToken ct)
    {
        await using var cn = Open(municipalityCode);
        var rows = await cn.QueryAsync<PeriodRow>(new CommandDefinition(
            """
            SELECT Period_ID AS PeriodId, PeriodInFinancialYear, FinancialYear, ProcessingMonth,
                   CAST(ISNULL(MonthEndProcessed, 0) AS bit) AS MonthEndProcessed
            FROM dbo.Billing_Period
            WHERE FinancialYear IN @forms
            """,
            new { forms = Fmt.SourceFinancialYearForms(startYear) },
            commandTimeout: _opt.SqlCommandTimeoutSeconds, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<IReadOnlyList<ServiceTypeRow>> GetServiceTypesAsync(string municipalityCode, CancellationToken ct)
    {
        await using var cn = Open(municipalityCode);
        return (await cn.QueryAsync<ServiceTypeRow>(new CommandDefinition(ServiceTypesSql,
            commandTimeout: _opt.SqlCommandTimeoutSeconds, cancellationToken: ct))).ToList();
    }

    /// <summary>All aggregates for one snapshot, read on a single connection (and one transaction when snapshot isolation is enabled).</summary>
    public async Task<ConsumerSourceData> LoadSnapshotAsync(string municipalityCode, IReadOnlyList<int> periodIds,
        DateOnly membershipStart, DateOnly membershipEnd, CancellationToken ct)
    {
        await using var cn = Open(municipalityCode);
        await cn.OpenAsync(ct);
        await using var tx = _opt.UseSnapshotIsolation
            ? (SqlTransaction)await cn.BeginTransactionAsync(IsolationLevel.Snapshot, ct)
            : null;

        CommandDefinition Cmd(string sql, object? args = null) =>
            new(sql, args, tx, _opt.SqlCommandTimeoutSeconds, cancellationToken: ct);

        // Created without parameters so it runs as a plain batch: a temp table created inside a
        // parameterised (sp_executesql) call would be dropped as soon as that call returned.
        await cn.ExecuteAsync(Cmd("CREATE TABLE #acct (Account_ID int NOT NULL PRIMARY KEY, NtpcId int NULL);"));
        await cn.ExecuteAsync(Cmd(AccountsSql, new
        {
            filterAccountStatus = _opt.ActiveAccountStatusIds.Length > 0 ? 1 : 0,
            activeAccountStatusIds = _opt.ActiveAccountStatusIds,
        }));

        var categories = (await cn.QueryAsync<CategoryRow>(Cmd(CategoriesSql))).ToList();
        var distinct = await cn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(*) FROM #acct"));
        var serviceTypes = (await cn.QueryAsync<ServiceTypeRow>(Cmd(ServiceTypesSql))).ToList();

        var memberships = (await cn.QueryAsync<MembershipRow>(Cmd(MembershipsSql, new
        {
            filterServiceStatus = _opt.ActiveServiceStatusIds.Length > 0 ? 1 : 0,
            activeServiceStatusIds = _opt.ActiveServiceStatusIds,
            refStart = membershipStart.ToDateTime(TimeOnly.MinValue),
            refEnd = membershipEnd.ToDateTime(TimeOnly.MinValue),
        }))).ToList();

        var consumption = periodIds.Count == 0
            ? new List<ConsumptionRow>()
            : (await cn.QueryAsync<ConsumptionRow>(Cmd(ConsumptionSql, new
            {
                periodIds,
                // Dapper expands an empty list into "(SELECT ... WHERE 1 = 0)", and SQL Server rejects a subquery inside
                // MAX(CASE WHEN ... IN @estimatedIds ...) (error 130). With no estimated statuses configured nothing is
                // estimated, so pass a value that matches no reading status rather than an empty list.
                estimatedIds = _opt.EstimatedReadingStatusIds.Length > 0 ? _opt.EstimatedReadingStatusIds : new[] { int.MinValue },
                requireAccepted = _opt.RequireAcceptedReadings ? 1 : 0,
            }))).ToList();

        if (tx is not null) await tx.CommitAsync(ct);
        return new ConsumerSourceData(categories, serviceTypes, memberships, consumption, distinct);
    }

    private static string? NormaliseFinancialYear(string? raw)
    {
        var parts = (raw ?? string.Empty).Trim().Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var start) || parts[0].Length != 4) return null;
        return $"{start}/{start + 1}";
    }

    // Account -> NT property category. Partition category wins over unit category (an account can bill one partition).
    // Accounts whose category is missing or not in Const_NTPropertyCategory get NtpcId NULL ("unclassified" bucket).
    private const string AccountsSql =
        """
        INSERT INTO #acct (Account_ID, NtpcId)
        SELECT a.Account_ID, c.NTPropertyCategory_ID
        FROM dbo.Cons_Account a
        LEFT JOIN dbo.Cons_Unit u ON u.Unit_ID = a.UnitID
        LEFT JOIN dbo.Cons_UnitPartition up ON up.UnitPartition_ID = a.UnitPartitionID
        LEFT JOIN dbo.Const_NTPropertyCategory c
               ON c.NTPropertyCategory_ID = COALESCE(up.NTPropertyCategoryID, u.NTPropertyCategoryID)
        WHERE (@filterAccountStatus = 0 OR a.AccountStatusID IN @activeAccountStatusIds);
        """;

    private const string CategoriesSql =
        """
        SELECT c.NTPropertyCategory_ID AS NtpcId, c.Description, CAST(ISNULL(c.Enabled, 0) AS bit) AS Enabled,
               COALESCE(c.DateModified, c.DateCaptured) AS SourceModified, COUNT(x.Account_ID) AS ConsumerCount
        FROM dbo.Const_NTPropertyCategory c
        LEFT JOIN #acct x ON x.NtpcId = c.NTPropertyCategory_ID
        GROUP BY c.NTPropertyCategory_ID, c.Description, c.Enabled, c.DateModified, c.DateCaptured
        UNION ALL
        SELECT NULL, NULL, CAST(1 AS bit), NULL, COUNT(*)
        FROM #acct WHERE NtpcId IS NULL
        HAVING COUNT(*) > 0;
        """;

    private const string ServiceTypesSql =
        """
        SELECT ServiceType_ID AS ServiceTypeId, ServiceDesc AS Description,
               COALESCE(DateModified, DateCaptured) AS SourceModified
        FROM dbo.Const_ServiceType
        """;

    // Cons_Services.TariffTypeID references Const_ServiceType (despite its name).
    private const string MembershipsSql =
        """
        SELECT x.NtpcId, s.TariffTypeID AS ServiceTypeId, COUNT(DISTINCT s.AccountID) AS ConsumerCount
        FROM dbo.Cons_Services s
        JOIN #acct x ON x.Account_ID = s.AccountID
        WHERE s.TariffTypeID IS NOT NULL
          AND (@filterServiceStatus = 0 OR s.ServiceStatusID IN @activeServiceStatusIds)
          AND (s.ServiceCommencementDate IS NULL OR s.ServiceCommencementDate < @refEnd)
          AND (s.ServiceTerminationDate IS NULL OR s.ServiceTerminationDate >= @refStart)
        GROUP BY x.NtpcId, s.TariffTypeID;
        """;

    // One observation = one account, one service, one billing period (all meters summed). Test readings excluded.
    private const string ConsumptionSql =
        """
        WITH per AS (
            SELECT h.AccountID, h.ServiceTypeID, h.BillPeriodID, SUM(h.Consumption) AS Consumption,
                   MAX(CASE WHEN h.ReadingStatusID IN @estimatedIds THEN 1 ELSE 0 END) AS IsEstimated
            FROM dbo.Billing_Meter_Reading_History h
            WHERE h.BillPeriodID IN @periodIds
              AND h.Consumption IS NOT NULL
              AND h.ServiceTypeID IS NOT NULL
              AND ISNULL(h.Test, 0) = 0
              AND (@requireAccepted = 0 OR h.Accept = 1)
            GROUP BY h.AccountID, h.ServiceTypeID, h.BillPeriodID)
        SELECT x.NtpcId, per.ServiceTypeID AS ServiceTypeId, COUNT(*) AS Observations,
               CAST(SUM(per.Consumption) AS decimal(28, 6)) AS Total, SUM(per.IsEstimated) AS EstimatedObservations
        FROM per
        JOIN #acct x ON x.Account_ID = per.AccountID
        GROUP BY x.NtpcId, per.ServiceTypeID;
        """;
}
