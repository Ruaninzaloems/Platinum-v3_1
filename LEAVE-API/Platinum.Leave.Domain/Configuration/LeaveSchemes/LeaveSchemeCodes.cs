namespace Platinum.Leave.Domain.Configuration.LeaveSchemes;

// Stored as tinyint; the values match the CHECK constraints on the scheme history tables.

/// <summary>Kind of change recorded in dbo.Leave_SchemeHistory. Saved schemes are ended, never deleted.</summary>
public enum SchemeChangeType : byte
{
    Created = 1,
    Updated = 2,
    Ended = 3,
    Migrated = 4,
}

/// <summary>Kind of change recorded in dbo.Leave_SchemeLeaveTypeHistory.</summary>
public enum SchemeLinkChangeType : byte
{
    Added = 1,
    Updated = 2,
    Removed = 3,
    Migrated = 4,
}

/// <summary>The validity period of a Leave Type, used to check scheme links against it.</summary>
public sealed record LeaveTypePeriod(int Id, string Description, DateOnly StartDate, DateOnly EndDate);
