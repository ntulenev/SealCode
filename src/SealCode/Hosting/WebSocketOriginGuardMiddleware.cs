namespace SealCode.Hosting;

/// <summary>
/// Applies the WebSocketOriginGuardMiddleware policy to a request.
/// </summary>
internal sealed class WebSocketOriginGuardMiddleware
{
    /// <summary>
    /// Initializes a new instance of the <see cref="WebSocketOriginGuardMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next request handler in the pipeline.</param>
    public WebSocketOriginGuardMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    /// <summary>
    /// Processes the current request.
    /// </summary>
    /// <param name="context">The current request context.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        if ((context.Request.Path.StartsWithSegments("/roomHub", StringComparison.OrdinalIgnoreCase)
                || context.Request.Path.StartsWithSegments("/observerHub", StringComparison.OrdinalIgnoreCase))
            && context.Request.Headers.TryGetValue("Origin", out var origins)
            && (origins.Count != 1 || !IsAllowedOrigin(origins[0], context.Request)))
        {
            context.Response.StatusCode = 403;
            return;
        }
        await _next(context).ConfigureAwait(false);
    }

    internal static bool IsAllowedOrigin(string? value, HttpRequest request)
    {
        // Origin is a scheme/host/port tuple, not a URL with credentials or a path.
        if (!Uri.TryCreate(value, UriKind.Absolute, out var origin)
            || !string.IsNullOrEmpty(origin.UserInfo)
            || !value.StartsWith($"{origin.Scheme}://", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || value.AsSpan(origin.Scheme.Length + 3).IndexOfAny("/?#\\@") >= 0)
        {
            return false;
        }

        return IsSameOrigin(origin, request);
    }

    internal static bool IsSameOrigin(Uri origin, HttpRequest request)
    {
        var port = request.Host.Port
            ?? (request.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? 443 : 80);
        return origin.Scheme.Equals(request.Scheme, StringComparison.OrdinalIgnoreCase)
            && origin.Host.Equals(request.Host.Host, StringComparison.OrdinalIgnoreCase)
            && origin.Port == port;
    }

    private readonly RequestDelegate _next;
}
