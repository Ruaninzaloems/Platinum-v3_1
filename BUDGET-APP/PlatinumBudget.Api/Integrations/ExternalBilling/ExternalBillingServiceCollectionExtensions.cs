using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

namespace PlatinumBudget.Api.Integrations.ExternalBilling;

public static class ExternalBillingServiceCollectionExtensions
{
    /// <summary>Registers the in-process consumer-data service. Call from Program.cs: builder.Services.AddExternalBilling(builder.Configuration);</summary>
    public static IServiceCollection AddExternalBilling(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ExternalBillingOptions>(configuration.GetSection(ExternalBillingOptions.Section));
        // Category/service mappings (consumer types, service units, status IDs) live in ExternalBilling:ConsumerData.
        services.Configure<ConsumerDataOptions>(configuration.GetSection($"{ExternalBillingOptions.Section}:ConsumerData"));

        // The repository looks the municipality up by code to find which connection string to open.
        services.AddOptions<Dictionary<string, MunicipalityOptions>>()
            .Configure<IOptions<ExternalBillingOptions>>((map, eb) =>
            {
                var o = eb.Value;
                if (string.IsNullOrWhiteSpace(o.MunicipalityCode)) return;
                map[o.MunicipalityCode.Trim()] = new MunicipalityOptions
                {
                    Name = string.IsNullOrWhiteSpace(o.MunicipalityName) ? o.MunicipalityCode.Trim() : o.MunicipalityName,
                    ConnectionStringName = o.ConnectionStringName,
                };
            });

        services.TryAddSingleton(TimeProvider.System);
        // Singletons: the snapshot service keeps built snapshots in memory so paging and summaries read one consistent view.
        services.AddSingleton<EmsConsumerRepository>();
        services.AddSingleton<ConsumerSnapshotService>();
        services.AddSingleton<ExternalConsumerDataService>();
        return services;
    }
}
