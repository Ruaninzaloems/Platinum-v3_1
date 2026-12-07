namespace Platinum.Leave.Api;

/// <summary>
/// Serves the Angular production build from <c>wwwroot</c>, so the client and the API share one origin. That is what
/// the SameSite=Strict session cookie and Angular's XSRF support require (no CORS).
/// <list type="bullet">
/// <item>The client files are public: they hold no data, and the login page is part of them. Every <c>/api</c> endpoint
/// keeps its own authorization.</item>
/// <item>A page link such as <c>/leave-management/capture</c>, opened or refreshed in the browser, returns
/// <c>index.html</c> and the Angular router takes over. <c>/api/...</c> paths and paths that look like files never fall
/// back, so an unknown API route or a missing file still gets an error (401 signed out, otherwise 404), never the
/// app.</item>
/// <item><c>index.html</c> is never cached, so a deployment takes effect on the next page load; the other files have
/// content-hashed names.</item>
/// </list>
/// In local development <c>wwwroot</c> doesn't exist: <c>ng serve</c> serves the client and proxies <c>/api</c> here.
/// </summary>
public static class ClientApp
{
    public const string IndexFile = "index.html";

    /// <summary>
    /// Catch-all route for client pages: not a file name, and not <c>api</c> or under it (the regex constraint ignores
    /// case).
    /// </summary>
    private const string PageRoute = "{**path:nonfile:regex(^(?!api(/|$)).*$)}";

    private static readonly StaticFileOptions FileOptions = new()
    {
        OnPrepareResponse = context =>
        {
            if (string.Equals(context.File.Name, IndexFile, StringComparison.OrdinalIgnoreCase))
            {
                context.Context.Response.Headers.CacheControl = "no-cache";
            }
        },
    };

    /// <summary>Serves the client's files, and <c>index.html</c> for <c>/</c>. Call before authentication: the files are public.</summary>
    public static IApplicationBuilder UseClientAppFiles(this IApplicationBuilder app) =>
        app.UseDefaultFiles(new DefaultFilesOptions { DefaultFileNames = [IndexFile] }).UseStaticFiles(FileOptions);

    /// <summary>
    /// Returns <c>index.html</c> for client page links (GET and HEAD; other methods get 404). Map after every API
    /// endpoint.
    /// <para>
    /// Not <c>MapFallbackToFile</c>: it carries GET/HEAD method metadata, and routing applies the method check before
    /// the route constraint, so a POST to an unknown /api path would get 405 from this fallback instead of 404.
    /// </para>
    /// </summary>
    public static IEndpointConventionBuilder MapClientAppFallback(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapFallback(PageRoute, ServeIndexAsync).AllowAnonymous();

    private static async Task ServeIndexAsync(HttpContext context)
    {
        var index = context.RequestServices.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider.GetFileInfo(IndexFile);
        var method = context.Request.Method;
        if (!index.Exists || !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength = index.Length;
        context.Response.Headers.CacheControl = "no-cache";
        if (HttpMethods.IsGet(method))
        {
            await context.Response.SendFileAsync(index, context.RequestAborted);
        }
    }
}
