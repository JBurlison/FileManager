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

namespace WebFileExplorer.Tests.Unit.UI;

[TestClass]
public class HomePhase10Tests : BunitContext
{
    private ClipboardStateContainer _clipboard = null!;

    [TestInitialize]
    public void Setup()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupVoid("open", _ => true).SetVoidResult();
        JSInterop.SetupVoid("registerKeyboardInterceptor", _ => true).SetVoidResult();

        _clipboard = new ClipboardStateContainer();
        Services.AddSingleton(_clipboard);
        Services.AddScoped<DialogService>();
        Services.AddScoped<NotificationService>();
        Services.AddSingleton(Mock.Of<ILogger<Home>>());
        Services.AddScoped<TooltipService>();
        Services.AddScoped<ContextMenuService>();
    }

    private IRenderedComponent<Home> SetupAndRender(string? path = null, bool allowEmptyRecycleBin = false, bool isSupported = true)
    {
        Func<HttpRequestMessage, HttpResponseMessage> handler = req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new[] { new DriveItem("C:", "C:\\", 100, 100) }) };

            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/recyclebin/capabilities") == true)
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(new RecycleBinCapabilities(isSupported, allowEmptyRecycleBin)) };

            if (req.Method == HttpMethod.Get && req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/recyclebin") == true)
            {
                if (!isSupported)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotImplemented)
                    {
                        Content = new StringContent("Recycle Bin is unsupported or unavailable on this system.")
                    };
                }

                var rbItems = new[]
                {
                    new RecycleBinItem("deleted.txt", "C:\\deleted.txt", DateTimeOffset.Now, "C:\\deleted.txt", 10)
                };
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(rbItems) };
            }

            return null!;
        };

        var httpClient = new HttpClient(new CustomMockHttpMessageHandler(handler))
        {
            BaseAddress = new Uri("http://localhost/")
        };
        Services.AddSingleton(httpClient);

        if (path != null)
        {
            var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
            var uri = nav.GetUriWithQueryParameter("Path", path);
            nav.NavigateTo(uri);
        }
        return Render<Home>();
    }

    [TestMethod]
    public void RecycleBin_Navigation_ShowsSpecialColumnsAndDisablesEmptyByDefault()
    {
        var comp = SetupAndRender("::RecycleBin::", allowEmptyRecycleBin: false);
        comp.WaitForState(() => comp.FindComponents<RadzenDataGridColumn<FileSystemItem>>().Any(c => c.Instance.Title == "Original Path"));

        var columns = comp.FindComponents<RadzenDataGridColumn<FileSystemItem>>();
        Assert.IsTrue(columns.Any(c => c.Instance.Title == "Original Path"), "Missing Original Path column");
        Assert.IsTrue(columns.Any(c => c.Instance.Title == "Date Deleted"), "Missing Date Deleted column");

        var buttons = comp.FindComponents<RadzenButton>();
        var emptyBinBtn = buttons.FirstOrDefault(b => b.Instance.Text == "Empty Bin");
        Assert.IsNotNull(emptyBinBtn, "Empty Bin button missing");
        Assert.IsTrue(emptyBinBtn.Instance.Disabled, "Empty Bin button should be disabled when AllowEmptyRecycleBin is false");

        var newFolderBtn = buttons.FirstOrDefault(b => b.Instance.Text == "New Folder");
        Assert.IsTrue(newFolderBtn!.Instance.Disabled, "New Folder should be disabled in Recycle Bin view");
    }

    [TestMethod]
    public void RecycleBin_WhenAllowEmptyEnabled_EnablesEmptyBinButton()
    {
        var comp = SetupAndRender("::RecycleBin::", allowEmptyRecycleBin: true);
        comp.WaitForState(() => comp.FindComponents<RadzenDataGridColumn<FileSystemItem>>().Any(c => c.Instance.Title == "Original Path"));

        var emptyBinBtn = comp.FindComponents<RadzenButton>().FirstOrDefault(b => b.Instance.Text == "Empty Bin");
        Assert.IsNotNull(emptyBinBtn, "Empty Bin button missing");
        Assert.IsFalse(emptyBinBtn.Instance.Disabled, "Empty Bin button should be enabled when server enables AllowEmptyRecycleBin");
    }

    [TestMethod]
    public void RecycleBin_WhenNotSupported_DisplaysClearMessage()
    {
        var comp = SetupAndRender("::RecycleBin::", allowEmptyRecycleBin: false, isSupported: false);

        comp.WaitForState(() => comp.FindComponents<RadzenAlert>().Count > 0);

        var alert = comp.FindComponent<RadzenAlert>();
        StringAssert.Contains(alert.Markup, "Recycle Bin is unsupported or unavailable on this system.");
    }
}
