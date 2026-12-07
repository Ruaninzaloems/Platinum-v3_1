using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Application.Configuration;

public enum OperationStatus
{
    Succeeded,
    NotFound,
    Invalid,
    Conflict,

    /// <summary>
    /// The change also changes other entitlement rows (additional Leave Types split, superseded or losing scheme
    /// coverage): nothing was saved; <see cref="OperationResult{T}.Impact"/> holds the preview to confirm.
    /// </summary>
    ConfirmationRequired,

    /// <summary>The user may not perform this action on this record (e.g. they hold no position of the approval level).</summary>
    Forbidden,
}

/// <summary>
/// Outcome of a configuration change. <see cref="OperationStatus.Invalid"/> carries field errors (a blank field means
/// the whole record); <see cref="OperationStatus.Conflict"/> and <see cref="OperationStatus.NotFound"/> carry a message;
/// <see cref="OperationStatus.ConfirmationRequired"/> carries the impact preview.
/// </summary>
public sealed record OperationResult<T>(
    OperationStatus Status,
    T? Value,
    IReadOnlyList<FieldError> Errors,
    string? Message,
    Employees.ExtrasImpact? Impact = null)
    where T : class;

public static class OperationResult
{
    public static OperationResult<T> Succeeded<T>(T value)
        where T : class => new(OperationStatus.Succeeded, value, [], null);

    public static OperationResult<T> NotFound<T>(string message)
        where T : class => new(OperationStatus.NotFound, null, [], message);

    public static OperationResult<T> Invalid<T>(IReadOnlyList<FieldError> errors)
        where T : class => new(OperationStatus.Invalid, null, errors, null);

    public static OperationResult<T> Invalid<T>(string field, string message)
        where T : class => Invalid<T>([new FieldError(field, message)]);

    public static OperationResult<T> Conflict<T>(string message)
        where T : class => new(OperationStatus.Conflict, null, [], message);

    public static OperationResult<T> Forbidden<T>(string message)
        where T : class => new(OperationStatus.Forbidden, null, [], message);

    public static OperationResult<T> ConfirmationRequired<T>(Employees.ExtrasImpact impact, string message)
        where T : class => new(OperationStatus.ConfirmationRequired, null, [], message, impact);
}
