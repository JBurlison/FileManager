using System.Net;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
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
public class HomePhase4Tests : BunitContext
{
    private Mock<DialogService> _dialogServiceMock = null!;
    private NotificationService _notificationService = null!;
    private bool _apiCalled;
    private HttpResponseMessage _apiResponse = null!;

    private IRenderedComponent<Home> SetupAndRender(bool switchToListView = true)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _apiCalled = false;

        var mockHttp = (HttpRequestMessage req) =>
        {
            if (req.RequestUri!.PathAndQuery.Contains("api/fileexplorer/list"))
            {
                var items = new PagedResult<FileSystemItem>
                {
                    Items =
                    [
                        new FileSystemItem("Folder", "C:\\Folder", FileSystemItemType.Folder, 0, DateTime.Now, false),
                        new FileSystemItem("File.txt", "C:\\File.txt", FileSystemItemType.File, 100, DateTime.Now, false)
                    ],
                    TotalCount = 2
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(items)) };
            }
            if (req.RequestUri!.PathAndQuery.Contains("api/fileexplorer/roots"))
            {
                var dict = new List<DriveItem> { new DriveItem("C:\\", "C:\\", 1000, 1000) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(dict)) };
            }
            if (req.RequestUri!.PathAndQuery.Contains("api/fileexplorer/recyclebin/capabilities"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new RecycleBinCapabilities(true, false))) };
            }

            _apiCalled = true;
            return _apiResponse ?? new HttpResponseMessage(HttpStatusCode.OK);
        };

        var httpClient = new HttpClient(new CustomMockHttpMessageHandler(mockHttp))
        {
            BaseAddress = new Uri("http://localhost/")
        };

        Services.AddSingleton(httpClient);
        Services.AddSingleton(new Mock<ILogger<Home>>().Object);
        Services.AddSingleton<DialogService>(sp =>
        {
            _dialogServiceMock = new Mock<DialogService>(
                sp.GetRequiredService<NavigationManager>(),
                sp.GetRequiredService<Microsoft.JSInterop.IJSRuntime>());
            return _dialogServiceMock.Object;
        });
        Services.AddScoped<NotificationService>();
        Services.AddScoped<ContextMenuService>();
        Services.AddSingleton(new ClipboardStateContainer());
        Services.AddScoped<TooltipService>();

        var cut = Render<Home>();
        _notificationService = Services.GetRequiredService<NotificationService>();

        cut.InvokeAsync(() => typeof(Home).GetMethod("LoadDirectoryAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(cut.Instance, new object[] { "C:\\" }));
        cut.WaitForState(() => cut.Markup.Contains("File.txt"), TimeSpan.FromSeconds(2));

        if (switchToListView)
        {
            var selectBar = cut.FindComponent<RadzenSelectBar<string>>();
            cut.InvokeAsync(() => selectBar.Instance.Change.InvokeAsync("List"));
            cut.WaitForState(() => cut.FindAll(".custom-view-item").Count >= 2, TimeSpan.FromSeconds(2));
        }

        return cut;
    }

    [TestMethod]
    [TestCategory("Unit")]
    public void Task3_CommandBar_CreateFolder_ExecutesApiMethod()
    {
        _apiResponse = new HttpResponseMessage(HttpStatusCode.OK);
        var cut = SetupAndRender();

        _dialogServiceMock.Setup(d => d.OpenAsync(It.IsAny<string>(), It.IsAny<RenderFragment<DialogService>>(), It.IsAny<DialogOptions>()))
            .ReturnsAsync("NewFolderName");

        var createBtn = cut.FindComponents<RadzenButton>().FirstOrDefault(b => b.Instance.Text == "New Folder");
        Assert.IsNotNull(createBtn);

        createBtn.Find("button").Click();

        Assert.IsTrue(_apiCalled, "API should be called to create folder.");
    }

    [TestMethod]
    [TestCategory("Unit")]
    public void Task3_CommandBar_Rename_ExecutesApiMethod()
    {
        _apiResponse = new HttpResponseMessage(HttpStatusCode.OK);
        var cut = SetupAndRender();

        _dialogServiceMock.Setup(d => d.OpenAsync(It.IsAny<string>(), It.IsAny<RenderFragment<DialogService>>(), It.IsAny<DialogOptions>()))
            .ReturnsAsync("RenamedFile.txt");

        var itemDivs = cut.FindAll(".custom-view-item");
        Assert.IsNotEmpty(itemDivs);
        itemDivs[1].Click();

        var renameBtn = cut.FindComponents<RadzenButton>().FirstOrDefault(b => b.Instance.Text == "Rename");
        Assert.IsNotNull(renameBtn);

        renameBtn.Find("button").Click();

        Assert.IsTrue(_apiCalled, "API should be called to rename item.");
    }

    [TestMethod]
    [TestCategory("Unit")]
    public void Task3_CommandBar_Delete_ExecutesApiMethod()
    {
        _apiResponse = new HttpResponseMessage(HttpStatusCode.OK);
        var cut = SetupAndRender();

        _dialogServiceMock.Setup(d => d.Confirm(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ConfirmOptions>()))
            .ReturnsAsync(true);

        var itemDivs = cut.FindAll(".custom-view-item");
        Assert.IsNotEmpty(itemDivs);
        itemDivs[1].Click();

        var deleteBtn = cut.FindComponents<RadzenButton>().FirstOrDefault(b => b.Instance.Text == "Delete");
        Assert.IsNotNull(deleteBtn);

        deleteBtn.Find("button").Click();

        Assert.IsTrue(_apiCalled, "API should be called to delete item.");
    }

    [TestMethod]
    [TestCategory("Unit")]
    public void Task3_Keyboard_ShiftDelete_ExecutesApiMethod_WithPermanentTrue()
    {
        _apiResponse = new HttpResponseMessage(HttpStatusCode.OK);
        var cut = SetupAndRender();

        string? confirmMessage = null;
        _dialogServiceMock.Setup(d => d.Confirm(It.IsAny<string>(), "Permanently Delete Items", It.IsAny<ConfirmOptions>(), It.IsAny<CancellationToken?>()))
            .Callback<string, string, ConfirmOptions, CancellationToken?>((msg, _, _, _) => confirmMessage = msg)
            .ReturnsAsync(true);

        var itemDivs = cut.FindAll(".custom-view-item");
        Assert.IsNotEmpty(itemDivs);
        itemDivs[1].Click();

        cut.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "Delete", ShiftKey = true });

        Assert.IsNotNull(confirmMessage, "Delete confirmation should be shown for permanent delete.");
        Assert.DoesNotContain("Recycle Bin", confirmMessage, "Permanent delete should not mention moving to Recycle Bin.");
        Assert.IsTrue(_apiCalled, "API should be called to delete item.");
    }

    [TestMethod]
    [TestCategory("Unit")]
    public void Task3_CommandBar_Rename_DisabledWhenMultipleSelected()
    {
        var cut = SetupAndRender();

        var itemDivs = cut.FindAll(".custom-view-item");
        Assert.IsGreaterThanOrEqualTo(2, itemDivs.Count);

        itemDivs[0].Click(new MouseEventArgs { CtrlKey = false });
        itemDivs = cut.FindAll(".custom-view-item");
        itemDivs[1].Click(new MouseEventArgs { CtrlKey = true });

        var renameBtn = cut.FindComponents<RadzenButton>().FirstOrDefault(b => b.Instance.Text == "Rename");

        Assert.IsTrue(renameBtn!.Instance.Disabled, "Rename should be disabled when multiple items are selected.");
    }

    [TestMethod]
    [TestCategory("Unit")]
    public void Task3_CommandBar_CreateFolder_HandlesErrorAndNotifies()
    {
        _apiResponse = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(JsonSerializer.Serialize(Result<FileSystemItem>.Failure("Access Denied: Cannot create folder.")))
        };

        var cut = SetupAndRender();

        _dialogServiceMock.Setup(d => d.OpenAsync(It.IsAny<string>(), It.IsAny<RenderFragment<DialogService>>(), It.IsAny<DialogOptions>()))
            .ReturnsAsync("NewFolderName");

        var createBtn = cut.FindComponents<RadzenButton>().FirstOrDefault(b => b.Instance.Text == "New Folder");
        createBtn!.Find("button").Click();

        Assert.IsTrue(_apiCalled, "API should be called to create folder.");
        var notifiedError = _notificationService.Messages.LastOrDefault(m => m.Severity == NotificationSeverity.Error);
        Assert.IsNotNull(notifiedError, "Should notify user about the error.");
        Assert.AreEqual("Access Denied: Cannot create folder.", notifiedError.Detail);
    }

    [TestMethod]
    [TestCategory("Unit")]
    public void Task3_CommandBar_Delete_HandlesErrorAndRecovers()
    {
        _apiResponse = new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent(JsonSerializer.Serialize(Result.Failure("File is locked by another process.")))
        };

        var cut = SetupAndRender();

        _dialogServiceMock.Setup(d => d.Confirm(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ConfirmOptions>()))
            .ReturnsAsync(true);

        var itemDivs = cut.FindAll(".custom-view-item");
        itemDivs[1].Click();

        var deleteBtn = cut.FindComponents<RadzenButton>().FirstOrDefault(b => b.Instance.Text == "Delete");
        deleteBtn!.Find("button").Click();

        Assert.IsTrue(_apiCalled, "API should be called to delete item.");
        var notifiedError = _notificationService.Messages.FirstOrDefault(m =>
            m.Severity == NotificationSeverity.Error && m.Detail == "File is locked by another process.");
        Assert.IsNotNull(notifiedError, "Should notify user about the specific delete error.");
    }
}
