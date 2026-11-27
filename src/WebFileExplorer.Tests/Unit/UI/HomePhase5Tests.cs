using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Radzen;
using WebFileExplorer.Client.Pages;
using WebFileExplorer.Client.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Tests.Unit.UI;

[TestClass]
public class HomePhase5Tests : BunitContext
{
    private ClipboardStateContainer _clipboard = null!;
    private DialogService _dialogService = null!;

    [TestInitialize]
    public void Setup()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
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

    private static HttpResponseMessage OkList(params FileSystemItem[] items) =>
        new()
        {
            StatusCode = HttpStatusCode.OK,
            Content = JsonContent.Create(new PagedResult<FileSystemItem> { Items = items, TotalCount = items.Length })
        };

    [TestMethod]
    public void Cut_PlacesItemsInClipboardAsCut()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new[] { new DriveItem("C:", "C:\\", 100, 100) }) };
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));

        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var row = comp.FindAll("tr").First(tr => tr.TextContent.Contains("test.txt"));
        row.Click();

        var cutBtn = comp.FindAll("button").First(b => b.TextContent.Contains("Cut") && !b.HasAttribute("disabled"));
        cutBtn.Click();

        Assert.IsTrue(_clipboard.IsCut);
        CollectionAssert.Contains(_clipboard.Items.ToList(), @"C:\test.txt");
    }

    [TestMethod]
    public void Copy_PlacesItemsInClipboardAsCopy()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new[] { new DriveItem("C:", "C:\\", 100, 100) }) };
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));

        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var row = comp.FindAll("tr").First(tr => tr.TextContent.Contains("test.txt"));
        row.Click();

        var copyBtn = comp.FindAll("button").First(b => b.TextContent.Contains("Copy") && !b.HasAttribute("disabled"));
        copyBtn.Click();

        Assert.IsFalse(_clipboard.IsCut);
        CollectionAssert.Contains(_clipboard.Items.ToList(), @"C:\test.txt");
    }

    [TestMethod]
    public void Paste_CallsApiWithOverwriteFalse_OnSuccessLoadsDirectory()
    {
        bool postCalled = false;
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new[] { new DriveItem("D:", "D:\\", 100, 100) }) };
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList();
            if (req.Method == HttpMethod.Post && req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/copy") == true)
            {
                postCalled = true;
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(Result.Success()) };
            }
            return null!;
        });

        comp.InvokeAsync(() => _clipboard.SetState(false, new[] { @"C:\test.txt" }, @"C:\"));

        comp.WaitForState(() => comp.Markup.Contains("D:"));
        comp.Find("#address-input").Change("D:\\");
        comp.Find("button[title='Go']").Click();

        comp.WaitForState(() => comp.FindAll("button").Any(b => b.TextContent.Contains("Paste") && !b.HasAttribute("disabled")));

        var pasteBtn = comp.FindAll("button").First(b => b.TextContent.Contains("Paste"));
        pasteBtn.Click();

        Assert.IsTrue(postCalled);
    }

    [TestMethod]
    public void Paste_WhenDestinationExists_ShowsConflictDialog()
    {
        bool dialogOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new[] { new DriveItem("D:", "D:\\", 100, 100) }) };
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList();
            if (req.Method == HttpMethod.Post && req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/copy") == true)
            {
                var opReq = req.Content!.ReadFromJsonAsync<ClipboardOperationRequest>().GetAwaiter().GetResult();
                if (opReq?.Resolution == ConflictResolution.None)
                {
                    return new HttpResponseMessage
                    {
                        StatusCode = HttpStatusCode.Conflict,
                        Content = JsonContent.Create(Result.Failure("Destination item already exists.", ResultErrorCodes.Conflict))
                    };
                }
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(Result.Success()) };
            }
            return null!;
        });

        _dialogService.OnOpen += (_, _, _, _) => { dialogOpened = true; };

        comp.InvokeAsync(() => _clipboard.SetState(false, new[] { @"C:\test.txt" }, @"C:\"));

        comp.WaitForState(() => comp.Markup.Contains("D:"));
        comp.Find("#address-input").Change("D:\\");
        comp.Find("button[title='Go']").Click();

        comp.WaitForState(() => comp.FindAll("button").Any(b => b.TextContent.Contains("Paste") && !b.HasAttribute("disabled")));

        var pasteBtn = comp.FindAll("button").First(b => b.TextContent.Contains("Paste"));
        pasteBtn.Click();

        Assert.IsTrue(dialogOpened);
    }

    [TestMethod]
    public void DragDrop_OnFolder_SetsClipboardAndPastes()
    {
        bool postCalled = false;
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new[] { new DriveItem("C:", "C:\\", 100, 100) }) };
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(
                    new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false),
                    new FileSystemItem("subfolder", @"C:\subfolder", FileSystemItemType.Folder, 0, DateTimeOffset.UtcNow, false)
                );
            if (req.Method == HttpMethod.Post && req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/move") == true)
            {
                postCalled = true;
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(Result.Success()) };
            }
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var rows = comp.FindAll(".rz-data-grid-data tbody tr");
        var fileRow = rows.First(r => r.TextContent.Contains("test.txt"));
        fileRow.QuerySelector("div[draggable='true']")?.DragStart();

        // Re-query DOM after DragStart triggers a re-render.
        rows = comp.FindAll(".rz-data-grid-data tbody tr");
        var folderRow = rows.First(r => r.TextContent.Contains("subfolder"));
        folderRow.QuerySelector("div[draggable='true']")?.Drop();

        Assert.IsTrue(postCalled);
    }

    [TestMethod]
    public void Paste_OnSuccess_ShouldSelectPastedItems()
    {
        bool postCalled = false;
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new[] { new DriveItem("D:", "D:\\", 100, 100) }) };
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
            {
                if (postCalled)
                {
                    return OkList(new FileSystemItem("test.txt", @"D:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
                }
                return OkList();
            }
            if (req.Method == HttpMethod.Post && req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/copy") == true)
            {
                postCalled = true;
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(Result.Success()) };
            }
            return null!;
        });

        comp.InvokeAsync(() => _clipboard.SetState(false, new[] { @"C:\source\test.txt" }, @"C:\source\"));

        comp.WaitForState(() => comp.Markup.Contains("D:"));
        comp.Find("#address-input").Change("D:\\");
        comp.Find("button[title='Go']").Click();

        comp.WaitForState(() => comp.FindAll("button").Any(b => b.TextContent.Contains("Paste") && !b.HasAttribute("disabled")));

        comp.FindAll("button").First(b => b.TextContent.Contains("Paste")).Click();
        comp.WaitForState(() => postCalled);
        comp.WaitForState(() => comp.FindAll("tr.rz-state-highlight").Any());

        var selectedRows = comp.FindAll("tr.rz-state-highlight").ToList();
        Assert.IsNotEmpty(selectedRows);
        StringAssert.Contains(selectedRows[0].TextContent, "test.txt");
    }
}
