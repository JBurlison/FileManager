using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Radzen;
using WebFileExplorer.Client.Components;
using WebFileExplorer.Client.Pages;
using WebFileExplorer.Client.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Tests.Unit.UI;

[TestClass]
public class HomePhase7Tests : BunitContext
{
    private ClipboardStateContainer _clipboard = null!;
    private DialogService _dialogService = null!;

    [TestInitialize]
    public void Setup()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupVoid("open", _ => true).SetVoidResult();

        _clipboard = new ClipboardStateContainer();

        Services.AddSingleton(_clipboard);
        Services.AddScoped<DialogService>();
        Services.AddScoped<NotificationService>();
        Services.AddSingleton(Mock.Of<ILogger<Home>>());
        Services.AddScoped<TooltipService>();
        Services.AddScoped<ContextMenuService>();
    }

    private IRenderedComponent<Home> SetupAndRender(Func<HttpRequestMessage, HttpResponseMessage>? mockHttpHandler = null)
    {
        var httpClient = new HttpClient(new CustomMockHttpMessageHandler(mockHttpHandler))
        {
            BaseAddress = new Uri("http://localhost/")
        };
        Services.AddSingleton(httpClient);

        _dialogService = Services.GetRequiredService<DialogService>();

        return Render<Home>();
    }

    [TestMethod]
    public async Task DoubleClick_ImageFile_OpensPreviewDialog()
    {
        bool dialogOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list?path=C%3A%5C") == true)
            {
                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = JsonContent.Create(new PagedResult<FileSystemItem>
                    {
                        Items = [new FileSystemItem("photo.jpg", "C:\\photo.jpg", FileSystemItemType.File, 1000, DateTimeOffset.Now, false)],
                        TotalCount = 1
                    })
                };
            }
            return null!;
        });

        comp.WaitForState(() => comp.FindAll(".tree-node-row").Count > 0);
        await comp.InvokeAsync(() => typeof(Home).GetMethod("LoadDirectoryAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(comp.Instance, new object[] { "C:\\" }));

        comp.WaitForState(() => comp.FindAll(".rz-data-row").Count > 0);

        _dialogService.OnOpen += (string? _, Type type, Dictionary<string, object?> parameters, DialogOptions _) =>
        {
            if (type == typeof(PreviewDialog))
            {
                dialogOpened = true;
                Assert.AreEqual("C:\\photo.jpg", parameters["FilePath"]);
                Assert.AreEqual("photo.jpg", parameters["FileName"]);
            }
        };

        comp.Find(".rz-data-row td").DoubleClick();

        Assert.IsTrue(dialogOpened);
    }

    [TestMethod]
    public async Task DoubleClick_NonPreviewableFile_CallsDownloadViaJS()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list?path=C%3A%5C") == true)
            {
                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = JsonContent.Create(new PagedResult<FileSystemItem>
                    {
                        Items = [new FileSystemItem("unknown.xyz", "C:\\unknown.xyz", FileSystemItemType.File, 1000, DateTimeOffset.Now, false)],
                        TotalCount = 1
                    })
                };
            }
            return null!;
        });

        comp.WaitForState(() => comp.FindAll(".tree-node-row").Count > 0);
        await comp.InvokeAsync(() => typeof(Home).GetMethod("LoadDirectoryAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(comp.Instance, new object[] { "C:\\" }));

        comp.WaitForState(() => comp.FindAll(".rz-data-row").Count > 0);

        comp.Find(".rz-data-row td").DoubleClick();

        bool foundOpen = JSInterop.Invocations.Any(call =>
            call.Identifier == "open" &&
            call.Arguments.Count >= 2 &&
            call.Arguments[0]?.ToString() == "api/fileexplorer/download?path=C%3A%5Cunknown.xyz" &&
            call.Arguments[1]?.ToString() == "_blank");

        Assert.IsTrue(foundOpen, "Expected JSInterop call to open download URL was not made.");
    }

    [TestMethod]
    public void PreviewDialog_TextFile_CutoffBoundary_Evaluated()
    {
        var largeText = new string('A', 150 * 1024);

        var handler = new MockHttpMessageHandler(_ =>
        {
            var content = new StringContent(largeText);
            content.Headers.ContentLength = largeText.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        Services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });

        var comp = Render<PreviewDialog>(parameters => parameters
            .Add(p => p.FilePath, "C:\\verylarge.txt")
            .Add(p => p.FileName, "verylarge.txt")
        );

        var isLoadingField = typeof(PreviewDialog).GetField("IsLoading", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        comp.WaitForState(() => !Equals(isLoadingField.GetValue(comp.Instance), true));

        var textContent = typeof(PreviewDialog).GetField("TextContent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(comp.Instance)?.ToString();
        Assert.IsNotNull(textContent);
        StringAssert.Contains(textContent, "Preview truncated at 100KB");
    }
}

public class MockHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

    public MockHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        _handler = req => Task.FromResult(handler(req));
    }

    public MockHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> asyncHandler)
    {
        _handler = asyncHandler;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return _handler(request);
    }
}
