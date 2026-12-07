namespace Platinum.Leave.Application.Abstractions;

/// <summary>A row being updated or deleted was changed by someone else since it was read.</summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException()
    {
    }

    public ConcurrencyConflictException(string message)
        : base(message)
    {
    }

    public ConcurrencyConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A write was rejected by a unique index or constraint; <see cref="ConstraintName"/> names it when known.</summary>
public sealed class UniqueConstraintViolationException : Exception
{
    public UniqueConstraintViolationException()
    {
    }

    public UniqueConstraintViolationException(string message)
        : base(message)
    {
    }

    public UniqueConstraintViolationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public UniqueConstraintViolationException(string? constraintName, string message, Exception innerException)
        : base(message, innerException)
    {
        ConstraintName = constraintName;
    }

    public string? ConstraintName { get; }

    public bool IsConstraint(string name) => string.Equals(ConstraintName, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// An application lock that serialises a configuration save could not be acquired (timeout, deadlock or error), so
/// the save did not run. <see cref="ResultCode"/> is the database's lock result (e.g. sp_getapplock's -1 timeout).
/// </summary>
public sealed class ConfigurationLockUnavailableException : Exception
{
    public ConfigurationLockUnavailableException()
    {
    }

    public ConfigurationLockUnavailableException(string message)
        : base(message)
    {
    }

    public ConfigurationLockUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ConfigurationLockUnavailableException(string resource, int resultCode, string message)
        : base(message)
    {
        Resource = resource;
        ResultCode = resultCode;
    }

    public string? Resource { get; }

    public int? ResultCode { get; }
}
