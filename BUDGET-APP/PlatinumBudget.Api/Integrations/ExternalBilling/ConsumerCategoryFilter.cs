using System.Text.Json.Serialization;

namespace PlatinumBudget.Api.Integrations.ExternalBilling;

/// <summary>Filters for the category list and summary (bound from the query string).</summary>
public sealed class ConsumerCategoryFilter
{
    [JsonPropertyName("consumerType")] public string? ConsumerType { get; set; }
    [JsonPropertyName("isActive")] public bool? IsActive { get; set; }
    [JsonPropertyName("isFlagged")] public bool? IsFlagged { get; set; }
    [JsonPropertyName("geographicAreaCode")] public string? GeographicAreaCode { get; set; }
    [JsonPropertyName("serviceCategoryId")] public string? ServiceCategoryId { get; set; }
    [JsonPropertyName("search")] public string? Search { get; set; }
}
