namespace PlatinumBudget.Api.Integrations.ExternalBilling;

/// <summary>
/// Settings for the consumer-data integration, bound from the "ExternalBilling" section
/// (environment variables use a double underscore: ExternalBilling__MunicipalityCode).
/// The data comes straight from the EMS SQL Server using the App Service connection string named by
/// <see cref="ConnectionStringName"/>; there is no separate provider service to call.
/// </summary>
public sealed class ExternalBillingOptions
{
    public const string Section = "ExternalBilling";

    /// <summary>Municipality this Platinum Budget instance serves (for example GRG). Set server-side; never taken from the browser.</summary>
    public string MunicipalityCode { get; set; } = string.Empty;

    /// <summary>Label reported as the source database in snapshot metadata (for example EMS_GeorgeUAT).</summary>
    public string? MunicipalityName { get; set; }

    /// <summary>
    /// Name of the connection string holding the EMS SQL Server connection. On Azure this is the "EMSDatabase"
    /// entry under Environment variables > Connection strings (type SQLServer), which .NET exposes as
    /// ConnectionStrings:EMSDatabase.
    /// </summary>
    public string ConnectionStringName { get; set; } = "EMSDatabase";
}
