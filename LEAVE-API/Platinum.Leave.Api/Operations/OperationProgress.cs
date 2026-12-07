using System.Collections.Concurrent;
using Platinum.Leave.Application.Abstractions;

namespace Platinum.Leave.Api.Operations;

/// <summary>
/// The progress of long-running requests, in memory, for the page that started them to poll. The page names its request
/// with an <see cref="HeaderName"/> header (a GUID it generates); only the user who started it can read it. Entries are
/// forgotten 30 minutes after their last report. Progress is informational only: nothing depends on it.
/// </summary>
internal sealed class OperationProgressStore(TimeProvider timeProvider)
{
    public const string HeaderName = "X-Operation-Id";

    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, OperationProgressView> operations = new(StringComparer.OrdinalIgnoreCase);

    public void Report(string operationId, int userId, string phase, int done, int? total)
    {
        var now = timeProvider.GetUtcNow();
        operations.AddOrUpdate(
            operationId,
            _ => new OperationProgressView(userId, phase, done, total, now, now, now),
            (_, current) => current.UserId != userId
                ? current // another user's id: never overwritten
                : current with
                {
                    Phase = phase,
                    Done = done,
                    Total = total,
                    PhaseStartedAt = current.Phase == phase ? current.PhaseStartedAt : now,
                    UpdatedAt = now,
                });

        // Forget old operations now and then (cheap: a handful of entries at most).
        if (operations.Count > 50)
        {
            foreach (var (id, view) in operations)
            {
                if (now - view.UpdatedAt > KeepFor)
                {
                    operations.TryRemove(id, out _);
                }
            }
        }
    }

    public OperationProgressView? Get(string operationId, int userId) =>
        operations.TryGetValue(operationId, out var view) && view.UserId == userId ? view : null;

    /// <summary>A GUID, as the page sends it; anything else is ignored.</summary>
    public static bool IsValidId(string? operationId) => Guid.TryParse(operationId, out _);
}

/// <param name="Done">Items done in the current phase.</param>
/// <param name="Total">Items in the current phase; null when the phase has no count.</param>
/// <param name="PhaseStartedAt">When the current phase started (for the page's time-remaining estimate).</param>
internal sealed record OperationProgressView(
    int UserId,
    string Phase,
    int Done,
    int? Total,
    DateTimeOffset StartedAt,
    DateTimeOffset PhaseStartedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// The current request's progress: reported under its <see cref="OperationProgressStore.HeaderName"/> header, or not at
/// all when the request has none.
/// </summary>
internal sealed class HttpOperationProgress(IHttpContextAccessor httpContextAccessor, ICurrentUser currentUser, OperationProgressStore store) : IOperationProgress
{
    private string? operationId;
    private bool resolved;

    public void Report(string phase, int done = 0, int? total = null)
    {
        if (!resolved)
        {
            var header = httpContextAccessor.HttpContext?.Request.Headers[OperationProgressStore.HeaderName].ToString();
            operationId = OperationProgressStore.IsValidId(header) ? header : null;
            resolved = true;
        }

        if (operationId is not null)
        {
            store.Report(operationId, currentUser.UserId, phase, done, total);
        }
    }
}

internal static class OperationProgressEndpoints
{
    public static IEndpointRouteBuilder MapOperationProgressEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Polled by the page while its long request runs; 204 until the request has reported anything.
        endpoints.MapGet("/api/leave/operations/{operationId}", IResult (string operationId, OperationProgressStore store, ICurrentUser user) =>
                OperationProgressStore.IsValidId(operationId) && store.Get(operationId, user.UserId) is { } view
                    ? TypedResults.Ok(new OperationProgressResponse(view.Phase, view.Done, view.Total, view.StartedAt, view.PhaseStartedAt, view.UpdatedAt))
                    : TypedResults.NoContent())
            .RequireAuthorization()
            .WithTags("Operations")
            .WithName("GetOperationProgress");

        return endpoints;
    }
}

internal sealed record OperationProgressResponse(
    string Phase,
    int Done,
    int? Total,
    DateTimeOffset StartedAt,
    DateTimeOffset PhaseStartedAt,
    DateTimeOffset UpdatedAt);
