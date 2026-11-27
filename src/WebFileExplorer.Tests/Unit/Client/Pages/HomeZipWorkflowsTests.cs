using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Radzen;
using Radzen.Blazor;
using WebFileExplorer.Client.Pages;
using WebFileExplorer.Client.Services;
using WebFileExplorer.Shared.Models;
using WebFileExplorer.Tests.Unit.UI;

namespace WebFileExplorer.Tests.Unit.Client.Pages;

[TestClass]
public class HomeZipWorkflowsTests : BunitContext
{
    private Mock<DialogService> _dialogServiceMock = null!;
    private NotificationService _notificationService = null!;

    private IRenderedComponent<Home> SetupAndRender(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        var httpClient = new HttpClient(new CustomMockHttpMessageHandler(handler))
        {
            BaseAddress = new Uri("http://localhost/")
        };

        Services.AddSingleton(httpClient);
        Services.AddSingleton(Mock.Of<ILogger<Home>>());
        Services.AddSingleton(new ClipboardStateContainer());
        Services.AddScoped<NotificationService>();
        Services.AddScoped<TooltipService>();
        Services.AddScoped<ContextMenuService>();
        Services.AddSingleton<DialogService>(sp =>
        {
            _dialogServiceMock = new Mock<DialogService>(
                sp.GetRequiredService<NavigationManager>(),
                sp.GetRequiredService<Microsoft.JSInterop.IJSRuntime>());
            return _dialogServiceMock.Object;
        });

        var cut = Render<Home>();
        _notificationService = Services.GetRequiredService<NotificationService>();
        return cut;
    }

    private static HttpResponseMessage OkList(params FileSystemItem[] items) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new PagedResult<FileSystemItem> { Items = items, TotalCount = items.Length })
        };

    [TestMethod]
    public void CompressButton_MultipleFiles_PostsCompressRequest()
    {
        CompressRequest? capturedRequest = null;

        var cut = SetupAndRender(req =>
        {
            if (req.RequestUri!.PathAndQuery.Contains("api/fileexplorer/list"))
            {
                return OkList(
                    new FileSystemItem("a.txt", @"C:\Work\a.txt", FileSystemItemType.File, 10, DateTimeOffset.UtcNow, false),
                    new FileSystemItem("b.txt", @"C:\Work\b.txt", FileSystemItemType.File, 20, DateTimeOffset.UtcNow, false));
            }
            if (req.Method == HttpMethod.Post && req.RequestUri.PathAndQuery.Contains("api/fileexplorer/compress"))
            {
                capturedRequest = req.Content!.ReadFromJsonAsync<CompressRequest>().GetAwaiter().GetResult();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Result.Success()) };
            }
            return null!;
        });

        _dialogServiceMock
            .Setup(d => d.OpenAsync("Compress to ZIP", It.IsAny<RenderFragment<DialogService>>(), It.IsAny<DialogOptions>()))
            .ReturnsAsync("bundle.zip");

        cut.Find("#address-input").Change(@"C:\Work");
        cut.Find("button[title='Go']").Click();
        cut.WaitForState(() => cut.Markup.Contains("b.txt"));

        cut.FindAll("button").First(b => b.TextContent.Contains("Select All")).Click();
        cut.FindAll("button").First(b => b.TextContent.Contains("Compress")).Click();

        Assert.IsNotNull(capturedRequest, "Expected POST to api/fileexplorer/compress.");
        Assert.AreEqual(@"C:\Work\bundle.zip", capturedRequest.DestinationZipPath);
        CollectionAssert.AreEquivalent(new[] { @"C:\Work\a.txt", @"C:\Work\b.txt" }, capturedRequest.SourcePaths.ToList());
    }

    [TestMethod]
    public void ExtractButton_ZipFileSelected_PostsExtractRequest()
    {
        ExtractRequest? capturedRequest = null;

        var cut = SetupAndRender(req =>
        {
            if (req.RequestUri!.PathAndQuery.Contains("api/fileexplorer/list"))
            {
                return OkList(new FileSystemItem("photos.zip", @"C:\Work\photos.zip", FileSystemItemType.Archive, 500, DateTimeOffset.UtcNow, false));
            }
            if (req.Method == HttpMethod.Post && req.RequestUri.PathAndQuery.Contains("api/fileexplorer/extract"))
            {
                capturedRequest = req.Content!.ReadFromJsonAsync<ExtractRequest>().GetAwaiter().GetResult();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Result.Success()) };
            }
            return null!;
        });

        _dialogServiceMock
            .Setup(d => d.OpenAsync("Extract All", It.IsAny<RenderFragment<DialogService>>(), It.IsAny<DialogOptions>()))
            .ReturnsAsync(@"C:\Work\photos");

        cut.Find("#address-input").Change(@"C:\Work");
        cut.Find("button[title='Go']").Click();
        cut.WaitForState(() => cut.Markup.Contains("photos.zip"));

        cut.FindAll("tr").First(tr => tr.TextContent.Contains("photos.zip")).Click();
        cut.FindAll("button").First(b => b.TextContent.Contains("Extract")).Click();

        Assert.IsNotNull(capturedRequest, "Expected POST to api/fileexplorer/extract.");
        Assert.AreEqual(@"C:\Work\photos.zip", capturedRequest.ZipPath);
        Assert.AreEqual(@"C:\Work\photos", capturedRequest.DestinationFolderPath);
        Assert.AreEqual(ConflictResolution.None, capturedRequest.Resolution);
    }

    [TestMethod]
    public void Extract_OnConflict409_PromptsForResolutionAndRetriesWithOverwrite()
    {
        var requests = new List<ExtractRequest>();

        var cut = SetupAndRender(req =>
        {
            if (req.RequestUri!.PathAndQuery.Contains("api/fileexplorer/list"))
            {
                return OkList(new FileSystemItem("photos.zip", @"C:\Work\photos.zip", FileSystemItemType.Archive, 500, DateTimeOffset.UtcNow, false));
            }
            if (req.Method == HttpMethod.Post && req.RequestUri.PathAndQuery.Contains("api/fileexplorer/extract"))
            {
                var body = req.Content!.ReadFromJsonAsync<ExtractRequest>().GetAwaiter().GetResult()!;
                requests.Add(body);
                if (body.Resolution == ConflictResolution.None)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = JsonContent.Create(Result.Failure("One or more files already exist in the destination.", ResultErrorCodes.Conflict))
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Result.Success()) };
            }
            return null!;
        });

        _dialogServiceMock
            .Setup(d => d.OpenAsync("Extract All", It.IsAny<RenderFragment<DialogService>>(), It.IsAny<DialogOptions>()))
            .ReturnsAsync(@"C:\Work\photos");

        _dialogServiceMock
            .Setup(d => d.OpenAsync("File Conflict", It.IsAny<RenderFragment<DialogService>>(), It.IsAny<DialogOptions>()))
            .ReturnsAsync(ConflictResolution.Overwrite);

        cut.Find("#address-input").Change(@"C:\Work");
        cut.Find("button[title='Go']").Click();
        cut.WaitForState(() => cut.Markup.Contains("photos.zip"));

        cut.FindAll("tr").First(tr => tr.TextContent.Contains("photos.zip")).Click();
        cut.FindAll("button").First(b => b.TextContent.Contains("Extract")).Click();

        Assert.HasCount(2, requests);
        Assert.AreEqual(ConflictResolution.None, requests[0].Resolution);
        Assert.AreEqual(ConflictResolution.Overwrite, requests[1].Resolution);
    }

    [TestMethod]
    public void Extract_SurfacesErrorNotification_WhenGivenInvalidZip()
    {
        var cut = SetupAndRender(req =>
        {
            if (req.RequestUri!.PathAndQuery.Contains("api/fileexplorer/list"))
            {
                return OkList(new FileSystemItem("corrupt.zip", @"C:\Work\corrupt.zip", FileSystemItemType.Archive, 50, DateTimeOffset.UtcNow, false));
            }
            if (req.Method == HttpMethod.Post && req.RequestUri.PathAndQuery.Contains("api/fileexplorer/extract"))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = JsonContent.Create(Result.Failure("The specified file is not a valid ZIP archive.", ResultErrorCodes.InvalidInput))
                };
            }
            return null!;
        });

        _dialogServiceMock
            .Setup(d => d.OpenAsync("Extract All", It.IsAny<RenderFragment<DialogService>>(), It.IsAny<DialogOptions>()))
            .ReturnsAsync(@"C:\Work\corrupt");

        cut.Find("#address-input").Change(@"C:\Work");
        cut.Find("button[title='Go']").Click();
        cut.WaitForState(() => cut.Markup.Contains("corrupt.zip"));

        cut.FindAll("tr").First(tr => tr.TextContent.Contains("corrupt.zip")).Click();
        cut.FindAll("button").First(b => b.TextContent.Contains("Extract")).Click();

        var err = _notificationService.Messages.LastOrDefault(m => m.Severity == NotificationSeverity.Error);
        Assert.IsNotNull(err, "Expected an error notification for invalid ZIP extraction.");
        StringAssert.Contains(err.Detail, "not a valid ZIP archive");
    }
}
