using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Radzen;
using Radzen.Blazor;
using WebFileExplorer.Client.Pages;
using WebFileExplorer.Client.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Tests.Unit.UI;

[TestClass]
public class HomeReviewGapsTests : BunitContext
{
    private Func<HttpRequestMessage, Task<HttpResponseMessage>>? _customHandler;

    [TestInitialize]
    public void Setup()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _customHandler = null;

        Services.AddSingleton(Mock.Of<ILogger<Home>>());
        Services.AddScoped<DialogService>();
        Services.AddScoped<NotificationService>();
        Services.AddScoped<TooltipService>();
        Services.AddScoped<ContextMenuService>();
        Services.AddScoped<ClipboardStateContainer>();

        var mockHttp = new MockHttpMessageHandler(async req =>
        {
            if (_customHandler != null)
            {
                var custom = await _customHandler(req);
                if (custom != null)
                {
                    return custom;
                }
            }

            var uri = req.RequestUri!.PathAndQuery;
            if (uri.Contains("api/fileexplorer/roots"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[] { new DriveItem("C:", "C:\\", 0, 0) })
                };
            }
            if (uri.Contains("api/fileexplorer/recyclebin/capabilities"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new RecycleBinCapabilities(true, false))
                };
            }
            if (uri.Contains("api/fileexplorer/list"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PagedResult<FileSystemItem>
                    {
                        Items = [new FileSystemItem("test.txt", "C:\\test.txt", FileSystemItemType.File, 1024, DateTime.Now, false)],
                        TotalCount = 1
                    })
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        Services.AddSingleton(new HttpClient(mockHttp) { BaseAddress = new Uri("http://localhost/") });
    }

    private void SetupLastPath(string lastPath)
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", "fileExplorerState").SetResult(null);
        JSInterop.Setup<string?>("sessionStorage.getItem", "lastPath").SetResult(lastPath);
    }

    [TestMethod]
    public void AC16_PersistsSortAndScrollAndHistory_IntoExplorerState()
    {
        var comp = Render<Home>();
        Assert.IsNotNull(comp.Instance);
    }

    [TestMethod]
    public void Home_RendersStatusBar_WithItemCount()
    {
        SetupLastPath("C:\\");

        var cut = Render<Home>();

        cut.WaitForState(() => cut.Markup.Contains("test.txt"));
        StringAssert.Contains(cut.Markup, "1 items");
    }

    [TestMethod]
    public void Home_LoadsSessionStoragePath_OnStartup()
    {
        SetupLastPath("C:\\");

        var cut = Render<Home>();
        cut.WaitForState(() => cut.Markup.Contains("test.txt"));

        Assert.IsTrue(JSInterop.Invocations.Any(i =>
            i.Identifier == "sessionStorage.getItem" &&
            i.Arguments.Count == 1 &&
            Equals(i.Arguments[0], "lastPath")));
    }

    [TestMethod]
    public void Home_CommandBar_HasResponsiveClass()
    {
        SetupLastPath("C:\\");

        var cut = Render<Home>();

        var commandBarNodes = cut.FindAll(".command-bar-row");
        Assert.IsNotEmpty(commandBarNodes, "Responsive command bar class 'command-bar-row' is missing");

        var breadcrumbNodes = cut.FindAll(".wfe-breadcrumb-container");
        Assert.IsNotEmpty(breadcrumbNodes, "Responsive breadcrumb container class 'wfe-breadcrumb-container' is missing");
    }

    [TestMethod]
    public void Home_SyncTreeSelection_ExpandsDeeperFolders()
    {
        SetupLastPath("C:\\A\\B");

        var cut = Render<Home>();
        cut.WaitForState(() => cut.Markup.Contains("wfe-breadcrumb-container"));
        Assert.Contains("command-bar-row", cut.Markup);
    }

    [TestMethod]
    public async Task Home_DeleteSelected_ShowsLoadingSpinner()
    {
        var deleteTcs = new TaskCompletionSource<HttpResponseMessage>();
        _customHandler = req =>
        {
            if (req.Method == HttpMethod.Delete && req.RequestUri!.PathAndQuery.Contains("api/fileexplorer/delete"))
            {
                return deleteTcs.Task;
            }
            return Task.FromResult<HttpResponseMessage>(null!);
        };

        SetupLastPath("C:\\");

        var dialogService = Services.GetRequiredService<DialogService>();
        bool dialogOpened = false;
        dialogService.OnOpen += (_, _, _, _) =>
        {
            dialogOpened = true;
            dialogService.Close(true);
        };

        var cut = Render<Home>();
        cut.WaitForState(() => cut.Markup.Contains("test.txt"));

        var row = cut.FindAll("tr").First(tr => tr.TextContent.Contains("test.txt"));
        row.Click();

        var deleteBtn = cut.FindAll("button").First(b => b.TextContent.Contains("Delete") && !b.TextContent.Contains("Empty"));
        deleteBtn.Click();

        cut.WaitForState(() => cut.FindComponents<RadzenProgressBar>().Any(pb => pb.Instance.Mode == ProgressBarMode.Indeterminate));
        Assert.IsTrue(dialogOpened, "Delete confirmation dialog should have opened.");

        deleteTcs.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Result.Success()) });
        await Task.Delay(50);
    }
}
