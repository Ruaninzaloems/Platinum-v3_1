using AssetManagement.Controllers;
using AssetManagement.Data;
using Dapper;

namespace AssetManagement.Services;

public class ApprovalProgressSeedService : IHostedService
{
    private readonly DbConnectionFactory _db;
    private readonly ILogger<ApprovalProgressSeedService> _logger;

    public ApprovalProgressSeedService(DbConnectionFactory db, ILogger<ApprovalProgressSeedService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var conn = _db.CreateConnection();
            await conn.OpenAsync(cancellationToken);

            var stuckJobIds = await conn.QueryAsync<int>(
                @"SELECT ""ID"" FROM ""Asset_BulkUploadJobs"" WHERE ""Job_Status"" = 'Approving...'");

            foreach (var jobId in stuckJobIds)
            {
                BulkUploadController.SeedResumingJob(jobId);
                _logger.LogInformation("Seeded resuming progress for bulk upload job {JobId} (status was 'Approving...' at startup)", jobId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ApprovalProgressSeedService: failed to seed resuming jobs on startup");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
