using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Api.Endpoints;

// Shared contract for writes that can change employees' additional Leave Types (U3). A write whose impact has not been
// confirmed is answered with 428 Precondition Required and the impact preview; the client shows it, collects the
// resolutions and repeats the write with "confirmation" set.

/// <param name="Action">Reinstate or Cancel, for a row whose scheme coverage was removed.</param>
internal sealed record ExtraResolutionRequest(int ExtraId, ExtraResolution Action);

/// <param name="Token">The token of the previewed impact being confirmed.</param>
internal sealed record ExtrasConfirmationRequest(string? Token, IReadOnlyList<ExtraResolutionRequest>? Resolutions, string? ChangeReason)
{
    public static ExtrasConfirmation ToConfirmation(ExtrasConfirmationRequest? request) => request is null
        ? ExtrasConfirmation.None
        : new ExtrasConfirmation(
            request.Token,
            (request.Resolutions ?? []).GroupBy(r => r.ExtraId).ToDictionary(g => g.Key, g => g.Last().Action),
            request.ChangeReason);
}

internal static class ExtrasImpactResults
{
    /// <summary>428 with the problem title and an "impact" extension: { token, requiresResolution, items[] }.</summary>
    public static ProblemHttpResult ConfirmationRequired<T>(OperationResult<T> result)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(result);
        return TypedResults.Problem(
            statusCode: StatusCodes.Status428PreconditionRequired,
            title: result.Message,
            extensions: new Dictionary<string, object?>
            {
                ["impact"] = new
                {
                    result.Impact!.Token,
                    result.Impact.RequiresResolution,
                    result.Impact.Items,
                },
            });
    }
}
