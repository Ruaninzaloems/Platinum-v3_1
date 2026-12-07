namespace Platinum.Leave.Api;

/// <summary>
/// Ends a request quietly when the client has gone away (navigated off the page, or a newer search replaced it), so a
/// cancelled query is neither logged as a server error nor stops the debugger. Any other cancellation, such as a
/// command timeout, still reaches the exception handler.
/// </summary>
public static class ClientDisconnects
{
    /// <summary>The nginx convention for "client closed request"; nobody receives it.</summary>
    public const int ClientClosedRequest = 499;

    public static IApplicationBuilder UseClientDisconnects(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = ClientClosedRequest;
                }
            }
        });
}
