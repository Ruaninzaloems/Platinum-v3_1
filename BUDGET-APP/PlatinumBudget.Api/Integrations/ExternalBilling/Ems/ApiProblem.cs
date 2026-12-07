namespace PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

public sealed record FieldError(string Field, string Message);

/// <summary>Thrown anywhere in a request to return an application/problem+json response (spec §10).</summary>
public sealed class ApiProblemException(int status, string code, string title, string detail, IReadOnlyList<FieldError>? errors = null)
    : Exception(detail)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public string Title { get; } = title;
    public IReadOnlyList<FieldError>? Errors { get; } = errors;

    public static ApiProblemException BadRequest(string code, string detail, params FieldError[] errors) =>
        new(400, code, "Invalid request", detail, errors.Length > 0 ? errors : null);
    public static ApiProblemException NotFound(string code, string detail) => new(404, code, "Not found", detail);
    public static ApiProblemException Forbidden(string detail) => new(403, "FORBIDDEN", "Forbidden", detail);
    public static ApiProblemException SnapshotExpired(string snapshotId) =>
        new(410, "SNAPSHOT_EXPIRED", "Snapshot expired",
            $"Snapshot '{snapshotId}' is no longer available. Request /consumer-snapshots/current and restart pagination.");
}
