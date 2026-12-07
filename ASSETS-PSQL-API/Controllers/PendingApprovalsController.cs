using Microsoft.AspNetCore.Mvc;
using AssetManagement.Data;
using AssetManagement.Services;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/pending-approvals")]
public class PendingApprovalsController : ControllerBase
{
    private readonly DbConnectionFactory _db;
    private readonly TransactionService _txnService;

    public PendingApprovalsController(DbConnectionFactory db, TransactionService txnService)
    {
        _db = db;
        _txnService = txnService;
    }

    [HttpGet("counts")]
    public async Task<IActionResult> GetCounts()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var (imp, disp, reval, rev, wipT, wipU, bulk) =
            await _txnService.GetAllPendingTransactionCounts(conn);
        return Ok(new
        {
            impairments    = imp,
            disposals      = disp,
            revaluations   = reval,
            reversals      = rev,
            wipTransfers   = wipT,
            wipUnbundlings = wipU,
            bulkJobs       = bulk,
            total          = imp + disp + reval + rev + wipT + wipU + bulk
        });
    }
}
