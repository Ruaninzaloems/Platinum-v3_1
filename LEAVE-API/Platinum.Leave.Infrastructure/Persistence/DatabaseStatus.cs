namespace Platinum.Leave.Infrastructure.Persistence;

public sealed record DatabaseStatus(
    DatabaseProvider Provider,
    bool Connected,
    string? DatabaseName,
    string? ServerVersion,
    string? Error);
