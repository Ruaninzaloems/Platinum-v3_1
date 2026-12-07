namespace PlatinumBudget.Api.Services;

/// <summary>
/// Provides the identity of the authenticated user performing the current request.
/// Implementations read from a trusted server-side source (e.g. HTTP session) so
/// callers cannot forge the audit actor through the request body.
/// </summary>
public interface IActorProvider
{
    /// <summary>
    /// Returns the authenticated user ID, or <c>null</c> if no session is active.
    /// </summary>
    string? GetActor();
}
