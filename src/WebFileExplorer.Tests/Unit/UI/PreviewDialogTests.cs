using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using WebFileExplorer.Client.Components;

namespace WebFileExplorer.Tests.Unit.UI;

[TestClass]
public class PreviewDialogTests : BunitContext
{
    private Func<HttpRequestMessage, HttpResponseMessage>? _mockHandler;

    [TestInitialize]
    public void Setup()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var httpMessageHandler = new CustomMockHttpMessageHandler(req => _mockHandler != null ? _mockHandler(req) : new HttpResponseMessage(HttpStatusCode.OK));
        var httpClient = new HttpClient(httpMessageHandler)
        {
            BaseAddress = new Uri("http://localhost/")
        };
        Services.AddSingleton(httpClient);
    }

    [TestMethod]
    public void PreviewDialog_WithImage_SetsImageUrl()
    {
        var cut = Render<PreviewDialog>(parameters => parameters
            .Add(p => p.FilePath, "C:\\Photos\\image.jpg")
            .Add(p => p.FileName, "image.jpg")
        );

        cut.WaitForState(() => cut.FindAll("img").Count > 0);
        var img = cut.Find("img");
        Assert.IsNotNull(img);
        var src = img.GetAttribute("src");
        Assert.IsNotNull(src);
        StringAssert.Contains(src, "api/fileexplorer/download");
        StringAssert.Contains(src, "path=C%3A%5CPhotos%5Cimage.jpg");
        StringAssert.Contains(src, "inline=true");
    }

    [TestMethod]
    public void PreviewDialog_WithText_LoadsTextContent()
    {
        _mockHandler = request =>
        {
            if (request.RequestUri != null && request.RequestUri.PathAndQuery.Contains("download"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("Hello World text")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };

        var cut = Render<PreviewDialog>(parameters => parameters
            .Add(p => p.FilePath, "C:\\Docs\\notes.txt")
            .Add(p => p.FileName, "notes.txt")
        );

        cut.WaitForState(() => cut.FindAll("textarea").Count > 0);
        var textArea = cut.Find("textarea");
        var actualText = textArea.GetAttribute("value") ?? textArea.TextContent;
        Assert.AreEqual("Hello World text", actualText);
    }

    [TestMethod]
    public void PreviewDialog_LargeFile_ShowsSizeWarning()
    {
        var largeBody = new string('x', 150 * 1024);
        _mockHandler = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(largeBody)
        };

        var cut = Render<PreviewDialog>(parameters => parameters
            .Add(p => p.FilePath, "C:\\Docs\\big.log")
            .Add(p => p.FileName, "big.log")
        );

        cut.WaitForState(() => cut.FindAll("textarea").Count > 0);
        var textArea = cut.Find("textarea");
        var actualText = textArea.GetAttribute("value") ?? textArea.TextContent;
        StringAssert.Contains(actualText, "Preview truncated at 100KB");
        Assert.IsLessThan(largeBody.Length, actualText.Length,
            "Preview should be truncated below the full body size.");
    }

    [TestMethod]
    public void PreviewDialog_HttpError_ShowsErrorMessage()
    {
        _mockHandler = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);

        var cut = Render<PreviewDialog>(parameters => parameters
            .Add(p => p.FilePath, "C:\\Docs\\secret.txt")
            .Add(p => p.FileName, "secret.txt")
        );

        cut.WaitForState(() => cut.Markup.Contains("Failed to load file."));
        StringAssert.Contains(cut.Markup, "Forbidden");
    }
}
