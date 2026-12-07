using Platinum.Leave.Infrastructure.Persistence;

namespace Platinum.Leave.Api.Endpoints;

internal static class SystemEndpoints
{
    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/system").WithTags("System");

        group.MapGet("/status", async (DatabaseStatusService databaseStatus, IHostEnvironment environment, CancellationToken cancellationToken) =>
            {
                var database = await databaseStatus.GetStatusAsync(cancellationToken);
                return TypedResults.Ok(new SystemStatusResponse(
                    "Platinum Leave",
                    ApplicationVersion.Full,
                    environment.EnvironmentName,
                    database));
            })
            .WithName("GetSystemStatus");

        return endpoints;
    }
}

internal sealed record SystemStatusResponse(
    string Application,
    string Version,
    string Environment,
    DatabaseStatus Database);
