namespace PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

/// <summary>One EMS database per municipality. Connection strings live in ConnectionStrings, never in this section.</summary>
public sealed class MunicipalityOptions
{
    public string Name { get; set; } = string.Empty;
    public string ConnectionStringName { get; set; } = string.Empty;
}

public sealed class ConsumerDataOptions
{
    /// <summary>Counting basis for consumerCount. EMS accounts (Cons_Account) are counted.</summary>
    public string CountingUnit { get; set; } = "account";

    /// <summary>Cons_Account.AccountStatusID values treated as active. Empty = do not filter (confirm with the EMS team).</summary>
    public int[] ActiveAccountStatusIds { get; set; } = [];

    /// <summary>Cons_Services.ServiceStatusID values treated as active. Empty = do not filter.</summary>
    public int[] ActiveServiceStatusIds { get; set; } = [];

    /// <summary>Billing_Meter_Reading_History.ReadingStatusID values that mean an estimated reading. Empty = quality "unclassified".</summary>
    public int[] EstimatedReadingStatusIds { get; set; } = [];

    /// <summary>Only count readings with Accept = 1.</summary>
    public bool RequireAcceptedReadings { get; set; } = true;

    /// <summary>Explicit NT property category ID -> consumer type (Household, Business, Industrial, NGO).</summary>
    public Dictionary<string, string> ConsumerTypeMap { get; set; } = new();

    /// <summary>Optional per-category overrides keyed by NT property category ID.</summary>
    public Dictionary<string, CategoryOverride> CategoryOverrides { get; set; } = new();

    /// <summary>Const_ServiceType.ServiceType_ID -> stable code and measurement unit.</summary>
    public Dictionary<string, ServiceMapping> ServiceMappings { get; set; } = new();

    /// <summary>A new snapshot is built when the current one is older than this.</summary>
    public int SnapshotRefreshMinutes { get; set; } = 15;

    /// <summary>Snapshots stay readable (for pagination) for this long, then return 410.</summary>
    public int SnapshotRetentionMinutes { get; set; } = 60;

    public int SqlCommandTimeoutSeconds { get; set; } = 120;

    /// <summary>Run the snapshot queries in one SNAPSHOT-isolation transaction (requires ALLOW_SNAPSHOT_ISOLATION ON).</summary>
    public bool UseSnapshotIsolation { get; set; }
}

public sealed class CategoryOverride
{
    public string? Code { get; set; }
    public string? Name { get; set; }
    public string? PropertyValueMin { get; set; }
    public string? PropertyValueMax { get; set; }
    public string? PropertyValueBasis { get; set; }
    public string? GeographicAreaCode { get; set; }
    public string? GeographicArea { get; set; }
}

public sealed class ServiceMapping
{
    public string Code { get; set; } = string.Empty;
    public string? Name { get; set; }
    /// <summary>kL, kWh, ... Null for unmetered services (refuse, rates, sundry): consumption is reported as not applicable.</summary>
    public string? MeasurementUnit { get; set; }
}
