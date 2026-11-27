using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using WebFileExplorer.Server.Configuration;

namespace WebFileExplorer.Server;

public sealed class AllowedIPMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<AllowedIPMiddleware> _logger;
    private readonly IpAllowList _allowList;
    private readonly bool _allowLoopback;

    public AllowedIPMiddleware(
        RequestDelegate next,
        IConfiguration configuration,
        ILogger<AllowedIPMiddleware> logger,
        IWebHostEnvironment environment)
    {
        _next = next;
        _logger = logger;
        _allowList = new IpAllowList(NetworkBindingConfiguration.GetAllowedPrefixes(configuration));
        _allowLoopback = environment.IsDevelopment();
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var remoteIp = context.Connection.RemoteIpAddress;

        if (remoteIp is null)
        {
            _logger.LogWarning("Blocking request with no remote IP address.");
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (_allowLoopback && IPAddress.IsLoopback(remoteIp))
        {
            await _next(context);
            return;
        }

        if (_allowList.Matches(remoteIp))
        {
            await _next(context);
            return;
        }

        _logger.LogWarning("Blocking request from remote IP address {RemoteIpAddress}.", remoteIp);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
    }
}
