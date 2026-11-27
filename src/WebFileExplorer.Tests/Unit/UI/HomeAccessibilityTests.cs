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
public class HomeAccessibilityTests : BunitContext
{
    [TestInitialize]
    public void Setup()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        var handler = new CustomMockHttpMessageHandler(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PagedResult<FileSystemItem>
                    {
                        Items = [new FileSystemItem("doc.txt", @"C:\doc.txt", FileSystemItemType.File, 42, DateTimeOffset.UtcNow, false)],
                        TotalCount = 1
                    })
                };
            }
            return null!;
        });

        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };

        Services.AddSingleton(httpClient);
        Services.AddSingleton(Mock.Of<ILogger<Home>>());
        Services.AddScoped<DialogService>();
        Services.AddScoped<NotificationService>();
        Services.AddScoped<TooltipService>();
        Services.AddScoped<ContextMenuService>();
        Services.AddSingleton<ClipboardStateContainer>();
    }

    [TestMethod]
    public void Home_ShouldHave_AriaAttributes_For_Accessibility()
    {
        var comp = Render<Home>();

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.FindAll("#file-container").Count > 0);

        var toolbarRow = comp.Find(".command-bar-row");
        Assert.AreEqual("toolbar", toolbarRow.GetAttribute("role"));
        Assert.AreEqual("Action Toolbar", toolbarRow.GetAttribute("aria-label"));

        var upBtn = comp.Find("button[title='Up']");
        Assert.AreEqual("Navigate Up", upBtn.GetAttribute("aria-label"));

        var addressInput = comp.Find(".wfe-breadcrumb-container input");
        Assert.AreEqual("Address", addressInput.GetAttribute("aria-label"));

        var searchInput = comp.Find("input[placeholder='Search...']");
        Assert.AreEqual("Search items", searchInput.GetAttribute("aria-label"));

        var viewModeSelect = comp.Find(".rz-selectbar");
        Assert.AreEqual("Select View Mode", viewModeSelect.GetAttribute("aria-label"));

        var fileContainer = comp.Find("#file-container");
        Assert.AreEqual("region", fileContainer.GetAttribute("role"));
        Assert.AreEqual("File List", fileContainer.GetAttribute("aria-label"));
    }
}
