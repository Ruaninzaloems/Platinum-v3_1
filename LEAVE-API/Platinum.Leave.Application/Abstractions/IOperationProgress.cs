namespace Platinum.Leave.Application.Abstractions;

/// <summary>
/// Progress of a long-running operation (loading thousands of opening balances, approving a large bulk upload batch),
/// so the page can show how far it is instead of looking stuck. Reporting is cheap and does nothing when nobody follows
/// the operation; the services never depend on it being read.
/// </summary>
public interface IOperationProgress
{
    /// <summary>The current phase, e.g. "Saving opening balances", with <paramref name="done"/> of <paramref name="total"/> (null = no count).</summary>
    void Report(string phase, int done = 0, int? total = null);
}

/// <summary>Progress nobody follows (tests, background work).</summary>
public sealed class NoOperationProgress : IOperationProgress
{
    public static readonly NoOperationProgress Instance = new();

    public void Report(string phase, int done = 0, int? total = null)
    {
    }
}
