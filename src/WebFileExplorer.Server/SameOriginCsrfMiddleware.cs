using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace WebFileExplorer.Server;

/// <summary>
/// Rejects cross-site state-mutating browser requests based on Fetch Metadata
/// (<c>Sec-Fetch-Site</c>) and <c>Origin</c> headers, preventing CSRF from external
/// pages opened in a browser on the private LAN.
/// </summary>
public sealed class SameOriginCsrfMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<SameOriginCsrfMiddleware> _logger;

    public SameOriginCsrfMiddleware(RequestDelegate next, ILogger<SameOriginCsrfMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method))
        {
            await _next(context);
            return;
        }

        var secFetchSite = context.Request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(secFetchSite, "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Blocking cross-site {Method} request to {Path} (Sec-Fetch-Site: {SecFetchSite}).",
                method, context.Request.Path, secFetchSite);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var origin = context.Request.Headers.Origin.ToString();
        if (!string.IsNullOrWhiteSpace(origin))
        {
            if (string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase) ||
                !Uri.TryCreate(origin, UriKind.Absolute, out var originUri) ||
                !IsSameHostAndPort(originUri, context.Request))
            {
                _logger.LogWarning("Blocking cross-origin {Method} request to {Path} from Origin {Origin}.",
                    method, context.Request.Path, origin);
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
        }

        await _next(context);
    }

    private static bool IsSameHostAndPort(Uri originUri, HttpRequest request)
    {
        if (!request.Host.HasValue)
        {
            return false;
        }

        if (!string.Equals(originUri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int originPort = originUri.Port;
        int requestPort = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        return originPort == requestPort;
    }
}
