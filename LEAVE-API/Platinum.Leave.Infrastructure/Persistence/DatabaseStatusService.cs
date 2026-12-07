using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Platinum.Leave.Infrastructure.Persistence;

/// <summary>
/// Read-only connectivity check. Uses ADO.NET connection metadata rather than SQL so it stays provider-neutral.
/// </summary>
public sealed partial class DatabaseStatusService(
    PlatinumLeaveDbContext dbContext,
    IOptions<DatabaseOptions> options,
    IHostEnvironment environment,
    ILogger<DatabaseStatusService> logger)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    public async Task<DatabaseStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var provider = options.Value.Provider;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);

        try
        {
            await dbContext.Database.OpenConnectionAsync(timeout.Token);
            try
            {
                DbConnection connection = dbContext.Database.GetDbConnection();
                return new DatabaseStatus(provider, true, connection.Database, connection.ServerVersion, null);
            }
            finally
            {
                await dbContext.Database.CloseConnectionAsync();
            }
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or OperationCanceledException)
        {
            LogConnectionFailed(logger, provider, ex);
            var error = environment.IsDevelopment() ? ex.Message : "Database connection failed.";
            return new DatabaseStatus(provider, false, null, null, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Database connectivity check failed for provider {Provider}.")]
    private static partial void LogConnectionFailed(ILogger logger, DatabaseProvider provider, Exception exception);
}
