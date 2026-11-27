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
public class HomePhase8Tests : BunitContext
{
    private ClipboardStateContainer _clipboard = null!;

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

    private IRenderedComponent<Home> SetupAndRender(Func<HttpRequestMessage, Task<HttpResponseMessage>>? asyncHandler = null)
    {
        var handler = new MockHttpMessageHandler(async req =>
        {
            if (asyncHandler != null)
            {
                var custom = await asyncHandler(req);
                if (custom != null)
                {
                    return custom;
                }
            }

            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new[] { new DriveItem("C:", "C:\\", 100, 100) }) };

            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/recyclebin/capabilities") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new RecycleBinCapabilities(true, false)) };

            if (req.Method == HttpMethod.Get && req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = JsonContent.Create(new PagedResult<FileSystemItem>
                    {
                        Items = [new FileSystemItem("test.txt", "C:\\test.txt", FileSystemItemType.File, 10, DateTimeOffset.Now, false)],
                        TotalCount = 1
                    })
                };

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        Services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        return Render<Home>();
    }

    private static void NavigateToRoot(IRenderedComponent<Home> comp)
    {
        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.FindComponents<RadzenDataGrid<FileSystemItem>>().Count > 0);
    }

    [TestMethod]
    public void SearchBox_InitializesCorrectly()
    {
        var comp = SetupAndRender();
        comp.WaitForState(() => comp.FindComponents<RadzenTextBox>().Count > 0);

        var searchTextBoxes = comp.FindComponents<RadzenTextBox>();
        Assert.IsTrue(searchTextBoxes.Any(tb => tb.Instance.Placeholder == "Search..."));
    }

    [TestMethod]
    public async Task Search_UpdatesGridWithLocationColumn()
    {
        bool searchCalled = false;
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/search") == true)
            {
                searchCalled = true;
                return Task.FromResult(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = JsonContent.Create(new PagedResult<FileSystemItem>
                    {
                        Items = [new FileSystemItem("search_match.txt", "C:\\sub1\\search_match.txt", FileSystemItemType.File, 500, DateTimeOffset.Now, false)],
                        TotalCount = 1
                    })
                });
            }
            return Task.FromResult<HttpResponseMessage>(null!);
        });

        NavigateToRoot(comp);

        comp.Find("#search-input").Change("search_match");
        await comp.InvokeAsync(async () =>
        {
            var task = (Task)typeof(Home).GetMethod("PerformSearch", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(comp.Instance, null)!;
            await task;
        });

        comp.WaitForState(() => searchCalled);

        var columns = comp.FindComponents<RadzenDataGridColumn<FileSystemItem>>();
        Assert.IsTrue(columns.Any(c => c.Instance.Title == "Location" || c.Instance.Title == "Path"));
    }

    [TestMethod]
    public async Task CancelSearch_RestoresNormalView()
    {
        var comp = SetupAndRender();
        NavigateToRoot(comp);

        typeof(Home).GetField("_isSearching", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(comp.Instance, true);
        comp.Render();

        await comp.InvokeAsync(() =>
        {
            typeof(Home).GetMethod("CancelSearch", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(comp.Instance, null);
        });

        var isSearching = (bool)typeof(Home).GetField("_isSearching", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(comp.Instance)!;
        Assert.IsFalse(isSearching);
    }

    [TestMethod]
    public async Task Search_ShowsLoadingIndicator()
    {
        var searchCompletionSource = new TaskCompletionSource<HttpResponseMessage>();

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/search") == true)
            {
                return searchCompletionSource.Task;
            }
            return Task.FromResult<HttpResponseMessage>(null!);
        });

        NavigateToRoot(comp);

        comp.Find("#search-input").Change("search_match");

        Task searchTask = null!;
        await comp.InvokeAsync(() =>
        {
            searchTask = (Task)typeof(Home).GetMethod("PerformSearch", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(comp.Instance, null)!;
        });

        comp.WaitForState(() => comp.FindComponents<RadzenProgressBar>().Any(pb => pb.Instance.Mode == ProgressBarMode.Indeterminate));

        searchCompletionSource.SetResult(new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = JsonContent.Create(new PagedResult<FileSystemItem>
            {
                Items = [new FileSystemItem("search_match.txt", "C:\\search_match.txt", FileSystemItemType.File, 500, DateTimeOffset.Now, false)],
                TotalCount = 1
            })
        });

        await comp.InvokeAsync(async () => await searchTask);

        var isLoading = (bool)typeof(Home).GetField("_isLoading", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(comp.Instance)!;
        Assert.IsFalse(isLoading);
    }
}
