using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using WebFileExplorer.Server;
using WebFileExplorer.Server.Configuration;

namespace WebFileExplorer.Tests.Unit.Middlewares;

[TestClass]
[TestCategory("Unit")]
public class SameOriginCsrfMiddlewareTests
{
    [TestMethod]
    public async Task InvokeAsync_GetRequestWithCrossSiteHeader_AllowsThrough()
    {
        bool nextCalled = false;
        var middleware = new SameOriginCsrfMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, NullLogger<SameOriginCsrfMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers["Sec-Fetch-Site"] = "cross-site";

        await middleware.InvokeAsync(context);

        Assert.IsTrue(nextCalled);
    }

    [TestMethod]
    public async Task InvokeAsync_PostWithCrossSiteFetchMetadata_Returns403()
    {
        bool nextCalled = false;
        var middleware = new SameOriginCsrfMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, NullLogger<SameOriginCsrfMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Host = new HostString("10.0.0.5", 5000);
        context.Request.Headers["Sec-Fetch-Site"] = "cross-site";

        await middleware.InvokeAsync(context);

        Assert.IsFalse(nextCalled);
        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task InvokeAsync_PostWithMismatchedOrigin_Returns403()
    {
        bool nextCalled = false;
        var middleware = new SameOriginCsrfMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, NullLogger<SameOriginCsrfMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Host = new HostString("10.0.0.5", 5000);
        context.Request.Headers.Origin = "https://evil.example";

        await middleware.InvokeAsync(context);

        Assert.IsFalse(nextCalled);
        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task InvokeAsync_PostWithNullOrigin_Returns403()
    {
        bool nextCalled = false;
        var middleware = new SameOriginCsrfMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, NullLogger<SameOriginCsrfMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Delete;
        context.Request.Host = new HostString("10.0.0.5", 5000);
        context.Request.Headers.Origin = "null";

        await middleware.InvokeAsync(context);

        Assert.IsFalse(nextCalled);
        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task InvokeAsync_PostWithSameOrigin_AllowsThrough()
    {
        bool nextCalled = false;
        var middleware = new SameOriginCsrfMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, NullLogger<SameOriginCsrfMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Host = new HostString("10.0.0.5", 5000);
        context.Request.Headers.Origin = "http://10.0.0.5:5000";
        context.Request.Headers["Sec-Fetch-Site"] = "same-origin";

        await middleware.InvokeAsync(context);

        Assert.IsTrue(nextCalled);
    }

    [TestMethod]
    public void FormatHttpUrl_Ipv6_WrapsInBracketsAndStripsScopeId()
    {
        var ipv6 = IPAddress.Parse("fe80::1%12");
        var url = NetworkBindingExtensions.FormatHttpUrl(ipv6, 5000);

        Assert.AreEqual("http://[fe80::1]:5000", url);
    }
}
