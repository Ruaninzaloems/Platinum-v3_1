using Microsoft.AspNetCore.Mvc;
using PlatinumBudget.Api.Services;

namespace PlatinumBudget.Api.Controllers;

/// <summary>
/// Shared base for all budget controllers.
/// Provides <see cref="GetCurrentActor"/> which resolves the authenticated
/// official via the injected <see cref="IActorProvider"/> (Guardrail F.22/23 — MFMA s.79).
/// The provider reads from a trusted server-side source (JWT principal via
/// <c>HttpSessionActorProvider</c> in production; a fixed stub in direct-construction
/// tests via <c>TestActorProvider</c>), so callers cannot forge the audit actor.
///
/// Monorepo adaptation: returns "system" when no authentication middleware is configured
/// (the monorepo does not yet wire Budget's backend into POS JWT auth). Once auth
/// middleware is added to Program.cs, this will automatically resolve the real actor.
/// </summary>
public abstract class BudgetControllerBase : ControllerBase
{
    private readonly IActorProvider _actorProvider;

    protected BudgetControllerBase(IActorProvider actorProvider)
    {
        _actorProvider = actorProvider;
    }

    /// <summary>
    /// Returns the identity of the acting official for audit-trail purposes,
    /// resolved through the injected <see cref="IActorProvider"/>.
    /// Falls back to "system" when no authenticated session is active
    /// (monorepo adaptation — standalone throws instead).
    /// </summary>
    protected string GetCurrentActor()
    {
        var actor = _actorProvider.GetActor();
        return string.IsNullOrWhiteSpace(actor) ? "system" : actor;
    }
}
