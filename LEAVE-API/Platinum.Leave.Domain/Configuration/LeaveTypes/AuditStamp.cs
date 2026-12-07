namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>
/// ModifiedDate doubles as the optimistic-concurrency token. The column stores whole seconds, so two saves within one
/// second could otherwise leave it unchanged; stamps therefore always move forward.
/// </summary>
internal static class AuditStamp
{
    public static DateTime Next(DateTime now, DateTime previous) => now > previous ? now : previous.AddSeconds(1);

    /// <summary>Opaque version handed to clients: the last write time of the row.</summary>
    public static long Version(DateTime createdDate, DateTime? modifiedDate) => (modifiedDate ?? createdDate).Ticks;
}
