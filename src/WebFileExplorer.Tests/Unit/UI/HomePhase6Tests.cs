using System.Net;
using System.Net.Http.Json;
using Bunit;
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
public class HomePhase6Tests : BunitContext
{
    private ClipboardStateContainer _clipboard = null!;
    private DialogService _dialogService = null!;
    private ContextMenuService _contextMenuService = null!;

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
        _contextMenuService = Services.GetRequiredService<ContextMenuService>();

        return Render<Home>();
    }

    private static HttpResponseMessage OkList(params FileSystemItem[] items) =>
        new()
        {
            StatusCode = HttpStatusCode.OK,
            Content = JsonContent.Create(new PagedResult<FileSystemItem> { Items = items, TotalCount = items.Length })
        };

    private static HttpResponseMessage OkRoots() =>
        new()
        {
            StatusCode = HttpStatusCode.OK,
            Content = JsonContent.Create(new[] { new DriveItem("C:", "C:\\", 100, 100) })
        };

    [TestMethod]
    public void ContextMenu_OnTreeNode_OpensContextMenu()
    {
        bool menuOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return OkRoots();
            return null!;
        });

        _contextMenuService.OnOpen += (_, _) => { menuOpened = true; };

        comp.WaitForState(() => comp.Markup.Contains("C:"));

        var node = comp.FindAll("div.tree-node-row").FirstOrDefault(div => div.TextContent.Contains("C:"));
        Assert.IsNotNull(node, "Could not find tree node for C:");

        node.ContextMenu();

        Assert.IsTrue(menuOpened, "Context menu should have been triggered for tree node.");
    }

    [TestMethod]
    public void ContextMenu_OnRow_OpensContextMenuWithValidItems()
    {
        bool menuOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/roots") == true)
                return OkRoots();
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        _contextMenuService.OnOpen += (_, _) => { menuOpened = true; };

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var row = comp.FindAll("tr").FirstOrDefault(tr => tr.TextContent.Contains("test.txt"));
        Assert.IsNotNull(row, "Could not find row for test.txt");

        row.ContextMenu();

        Assert.IsTrue(menuOpened, "Context menu should have been triggered.");
    }

    [TestMethod]
    public async Task Keyboard_F2_TriggersRenameAction()
    {
        bool dialogOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        _dialogService.OnOpen += (title, _, _, _) =>
        {
            if (title == "Rename") dialogOpened = true;
        };

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var gridComponent = comp.FindComponent<RadzenDataGrid<FileSystemItem>>();
        var item = gridComponent.Instance.Data?.FirstOrDefault(i => i.Name == "test.txt");
        Assert.IsNotNull(item);
        await comp.InvokeAsync(async () =>
        {
            await gridComponent.Instance.SelectRow(item);
            await gridComponent.Instance.RowSelect.InvokeAsync(item);
        });

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "F2" });

        Assert.IsTrue(dialogOpened, "F2 should trigger rename dialog.");
    }

    [TestMethod]
    public async Task Keyboard_Delete_TriggersDeleteAction()
    {
        bool dialogOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        _dialogService.OnOpen += (title, _, _, _) =>
        {
            if (title != null && title.Contains("Delete")) dialogOpened = true;
        };

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var gridComponent = comp.FindComponent<RadzenDataGrid<FileSystemItem>>();
        var item = gridComponent.Instance.Data?.FirstOrDefault(i => i.Name == "test.txt");
        Assert.IsNotNull(item);
        await comp.InvokeAsync(async () =>
        {
            await gridComponent.Instance.SelectRow(item);
            await gridComponent.Instance.RowSelect.InvokeAsync(item);
        });

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "Delete" });

        Assert.IsTrue(dialogOpened, "Delete key should trigger delete confirmation dialog.");
    }

    [TestMethod]
    public void Keyboard_ShiftF10_OpensContextMenu()
    {
        bool menuOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        _contextMenuService.OnOpen += (_, _) => { menuOpened = true; };

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "F10", ShiftKey = true });

        Assert.IsTrue(menuOpened, "Shift+F10 should trigger context menu.");
    }

    [TestMethod]
    public async Task Keyboard_TypeToFocus_FocusesItem()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(
                    new FileSystemItem("apple.txt", @"C:\apple.txt", FileSystemItemType.File, 10, DateTimeOffset.UtcNow, false),
                    new FileSystemItem("banana.txt", @"C:\banana.txt", FileSystemItemType.File, 20, DateTimeOffset.UtcNow, false),
                    new FileSystemItem("cherry.txt", @"C:\cherry.txt", FileSystemItemType.File, 30, DateTimeOffset.UtcNow, false)
                );
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("banana.txt"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "b" });
        await Task.Delay(50);

        var gridComponent = comp.FindComponent<RadzenDataGrid<FileSystemItem>>();
        var selectedValue = gridComponent.Instance.Value?.Cast<FileSystemItem>().FirstOrDefault();

        Assert.IsNotNull(selectedValue, "An item should be selected.");
        Assert.AreEqual("banana.txt", selectedValue.Name, "banana.txt should be focused and selected.");
    }

    [TestMethod]
    public void Keyboard_CtrlShiftN_TriggersNewFolderDialog()
    {
        bool dialogOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        _dialogService.OnOpen += (title, _, _, _) =>
        {
            if (title == "New Folder") dialogOpened = true;
        };

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "N", CtrlKey = true, ShiftKey = true });

        Assert.IsTrue(dialogOpened, "Ctrl+Shift+N should trigger New Folder dialog.");
    }

    [TestMethod]
    public void Keyboard_Backspace_NavigatesBack()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
            {
                if (req.RequestUri.Query.Contains("subdir"))
                    return OkList(new FileSystemItem("file2.txt", @"C:\test\subdir\file2.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));

                return OkList(new FileSystemItem("subdir", @"C:\test\subdir", FileSystemItemType.Folder, 0, DateTimeOffset.UtcNow, false));
            }
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\test");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("subdir"));

        var subDirCell = comp.FindAll(".rz-data-row td").FirstOrDefault(td => td.TextContent.Contains("subdir"));
        subDirCell?.DoubleClick();
        comp.WaitForState(() => comp.Markup.Contains("file2.txt"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "Backspace" });

        comp.WaitForState(() => comp.Markup.Contains("subdir"));
        StringAssert.Contains(comp.Markup, "subdir", "Backspace should navigate back to previous folder.");
    }

    [TestMethod]
    public async Task Keyboard_NavigationKeys_UpdatesFocus()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(
                    new FileSystemItem("file1.txt", @"C:\file1.txt", FileSystemItemType.File, 10, DateTimeOffset.UtcNow, false),
                    new FileSystemItem("file2.txt", @"C:\file2.txt", FileSystemItemType.File, 20, DateTimeOffset.UtcNow, false),
                    new FileSystemItem("file3.txt", @"C:\file3.txt", FileSystemItemType.File, 30, DateTimeOffset.UtcNow, false)
                );
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("file1.txt"));

        var mainContainer = comp.Find("#file-container");
        var gridComponent = comp.FindComponent<RadzenDataGrid<FileSystemItem>>();

        // First focus an item, then test End / Home / PageDown / PageUp.
        mainContainer.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        await Task.Delay(20);

        mainContainer.KeyDown(new KeyboardEventArgs { Key = "End" });
        await Task.Delay(20);
        Assert.AreEqual("file3.txt", gridComponent.Instance.Value?.Cast<FileSystemItem>().FirstOrDefault()?.Name, "End key should select the last item.");

        mainContainer.KeyDown(new KeyboardEventArgs { Key = "Home" });
        await Task.Delay(20);
        Assert.AreEqual("file1.txt", gridComponent.Instance.Value?.Cast<FileSystemItem>().FirstOrDefault()?.Name, "Home key should select the first item.");

        mainContainer.KeyDown(new KeyboardEventArgs { Key = "PageDown" });
        await Task.Delay(20);
        Assert.AreEqual("file3.txt", gridComponent.Instance.Value?.Cast<FileSystemItem>().FirstOrDefault()?.Name, "PageDown key should select item further down.");

        mainContainer.KeyDown(new KeyboardEventArgs { Key = "PageUp" });
        await Task.Delay(20);
        Assert.AreEqual("file1.txt", gridComponent.Instance.Value?.Cast<FileSystemItem>().FirstOrDefault()?.Name, "PageUp key should select item further up.");
    }

    [TestMethod]
    public void Keyboard_ContextMenuKey_OpensContextMenu()
    {
        bool menuOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        _contextMenuService.OnOpen += (_, _) => { menuOpened = true; };

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "ContextMenu" });

        Assert.IsTrue(menuOpened, "ContextMenu key should trigger context menu.");
    }

    [TestMethod]
    public async Task Buttons_DisabledState_ReflectsSelectionAndClipboardState()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(
                    new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false),
                    new FileSystemItem("test2.txt", @"C:\test2.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false)
                );
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));

        var newFolderBtn = comp.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("New Folder"));
        Assert.IsTrue(newFolderBtn?.HasAttribute("disabled"), "New Folder should be disabled initially");

        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var renameBtn = comp.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Rename"));
        var deleteBtn = comp.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Delete"));
        var copyBtn = comp.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Copy"));

        Assert.IsTrue(renameBtn?.HasAttribute("disabled"), "Rename should be disabled when no selection");
        Assert.IsTrue(deleteBtn?.HasAttribute("disabled"), "Delete should be disabled when no selection");
        Assert.IsTrue(copyBtn?.HasAttribute("disabled"), "Copy should be disabled when no selection");

        var gridComponent = comp.FindComponent<RadzenDataGrid<FileSystemItem>>();
        var item = gridComponent.Instance.Data?.FirstOrDefault(i => i.Name == "test.txt");
        Assert.IsNotNull(item);
        await comp.InvokeAsync(async () =>
        {
            await gridComponent.Instance.SelectRow(item);
            await gridComponent.Instance.RowSelect.InvokeAsync(item);
        });

        renameBtn = comp.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Rename"));
        deleteBtn = comp.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Delete"));
        copyBtn = comp.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Copy"));

        Assert.IsFalse(renameBtn?.HasAttribute("disabled"), "Rename should be enabled for single selection");
        Assert.IsFalse(deleteBtn?.HasAttribute("disabled"), "Delete should be enabled for selection");
        Assert.IsFalse(copyBtn?.HasAttribute("disabled"), "Copy should be enabled for selection");

        await comp.InvokeAsync(() =>
        {
            _clipboard.SetState(false, new List<string> { item.FullPath }, "C:\\");
        });
        await Task.Delay(50);

        var pasteBtn = comp.FindAll("button").FirstOrDefault(b => b.TextContent.Contains("Paste"));
        Assert.IsFalse(pasteBtn?.HasAttribute("disabled"), "Paste should be enabled since clipboard has items");
    }

    [TestMethod]
    public async Task Keyboard_TextInput_DoesNotTriggerHotkeys()
    {
        bool dialogOpened = false;

        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        _dialogService.OnOpen += (title, _, _, _) =>
        {
            if (title == "New Folder") dialogOpened = true;
        };

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        var addressInput = comp.Find("#address-input");
        addressInput.Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        // Address input is outside #file-container and only handles Enter on keyup, not file hotkeys.
        Assert.IsNull(comp.Find("#file-container").QuerySelector("#address-input"));
        comp.Find("#address-input").KeyUp(new KeyboardEventArgs { Key = "N", CtrlKey = true, ShiftKey = true });
        await Task.Delay(50);

        Assert.IsFalse(dialogOpened, "Shortcuts should not fire when a text input is focused and receiving keys.");
    }

    [TestMethod]
    public void Keyboard_AltLeft_TriggersNavigateBack()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest%5Csubdir") == true)
                return OkList(new FileSystemItem("file2.txt", @"C:\test\subdir\file2.txt", FileSystemItemType.File, 10, DateTimeOffset.UtcNow, false));
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest") == true)
                return OkList(new FileSystemItem("subdir", @"C:\test\subdir", FileSystemItemType.Folder, 0, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\test");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("subdir"));

        var subDirCell = comp.FindAll(".rz-data-row td").FirstOrDefault(td => td.TextContent.Contains("subdir"));
        subDirCell?.DoubleClick();
        comp.WaitForState(() => comp.Markup.Contains("file2.txt"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft", AltKey = true });

        comp.WaitForState(() => comp.Markup.Contains("subdir"));
        StringAssert.Contains(comp.Markup, "subdir", "Alt+Left should navigate back.");
    }

    [TestMethod]
    public void Keyboard_AltRight_TriggersNavigateForward()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest%5Csubdir") == true)
                return OkList(new FileSystemItem("file2.txt", @"C:\test\subdir\file2.txt", FileSystemItemType.File, 10, DateTimeOffset.UtcNow, false));
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest") == true)
                return OkList(new FileSystemItem("subdir", @"C:\test\subdir", FileSystemItemType.Folder, 0, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\test");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("subdir"));

        var subDirCell = comp.FindAll(".rz-data-row td").FirstOrDefault(td => td.TextContent.Contains("subdir"));
        subDirCell?.DoubleClick();
        comp.WaitForState(() => comp.Markup.Contains("file2.txt"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft", AltKey = true });
        comp.WaitForState(() => comp.Markup.Contains("subdir"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "ArrowRight", AltKey = true });
        comp.WaitForState(() => comp.Markup.Contains("file2.txt"));

        StringAssert.Contains(comp.Markup, "file2.txt", "Alt+Right should navigate forward.");
    }

    [TestMethod]
    public void Keyboard_AltUp_TriggersNavigateUp()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest%5Csubdir") == true)
                return OkList(new FileSystemItem("file2.txt", @"C:\test\subdir\file2.txt", FileSystemItemType.File, 10, DateTimeOffset.UtcNow, false));
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest") == true)
                return OkList(new FileSystemItem("subdir", @"C:\test\subdir", FileSystemItemType.Folder, 0, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\test\\subdir");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("file2.txt"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "ArrowUp", AltKey = true });

        comp.WaitForState(() => comp.Markup.Contains("subdir"));
        StringAssert.Contains(comp.Markup, "subdir", "Alt+Up should navigate to parent directory.");
    }

    [TestMethod]
    public async Task Keyboard_Enter_OpensItem()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest%5Csubdir") == true)
                return OkList(new FileSystemItem("file2.txt", @"C:\test\subdir\file2.txt", FileSystemItemType.File, 10, DateTimeOffset.UtcNow, false));
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest") == true)
                return OkList(new FileSystemItem("subdir", @"C:\test\subdir", FileSystemItemType.Folder, 0, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\test");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("subdir"));

        var mainContainer = comp.Find("#file-container");
        mainContainer.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        await Task.Delay(50);

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        comp.WaitForState(() => comp.Markup.Contains("file2.txt"));

        StringAssert.Contains(comp.Markup, "file2.txt", "Enter should open the selected folder.");
    }

    [TestMethod]
    public void Keyboard_F5_RefreshesCurrentDirectory()
    {
        int fetchCount = 0;
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains(@"api/fileexplorer/list?path=C%3A%5Ctest") == true)
            {
                fetchCount++;
                return OkList(new FileSystemItem("file.txt", @"C:\test\file.txt", FileSystemItemType.File, 10, DateTimeOffset.UtcNow, false));
            }
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\test");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("file.txt"));

        int preCount = fetchCount;

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "F5" });

        comp.WaitForState(() => fetchCount > preCount);
        Assert.IsGreaterThan(preCount, fetchCount, "F5 should trigger a directory reload.");
    }

    [TestMethod]
    public async Task Keyboard_CtrlC_CopiesItem()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var gridComponent = comp.FindComponent<RadzenDataGrid<FileSystemItem>>();
        var item = gridComponent.Instance.Data?.FirstOrDefault(i => i.Name == "test.txt");
        Assert.IsNotNull(item);
        await comp.InvokeAsync(async () =>
        {
            await gridComponent.Instance.SelectRow(item);
            await gridComponent.Instance.RowSelect.InvokeAsync(item);
        });

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "c", CtrlKey = true });

        Assert.IsFalse(_clipboard.IsCut, "Operation should be Copy");
        Assert.HasCount(1, _clipboard.Items);
        StringAssert.EndsWith(_clipboard.Items.First(), "test.txt");
    }

    [TestMethod]
    public async Task Keyboard_CtrlX_CutsItem()
    {
        var comp = SetupAndRender(req =>
        {
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("test.txt", @"C:\test.txt", FileSystemItemType.File, 1024, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("test.txt"));

        var gridComponent = comp.FindComponent<RadzenDataGrid<FileSystemItem>>();
        var item = gridComponent.Instance.Data?.FirstOrDefault(i => i.Name == "test.txt");
        Assert.IsNotNull(item);
        await comp.InvokeAsync(async () =>
        {
            await gridComponent.Instance.SelectRow(item);
            await gridComponent.Instance.RowSelect.InvokeAsync(item);
        });

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "x", CtrlKey = true });

        Assert.IsTrue(_clipboard.IsCut, "Operation should be Cut");
        Assert.HasCount(1, _clipboard.Items);
        StringAssert.EndsWith(_clipboard.Items.First(), "test.txt");
    }

    [TestMethod]
    public void Keyboard_CtrlV_PastesItem()
    {
        bool requestSent = false;
        _clipboard.SetState(false, new[] { @"C:\test.txt" }, "C:\\");

        var comp = SetupAndRender(req =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/copy") == true)
            {
                requestSent = true;
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = JsonContent.Create(Result.Success()) };
            }
            if (req.RequestUri?.PathAndQuery.Contains("api/fileexplorer/list") == true)
                return OkList(new FileSystemItem("subdir", @"C:\subdir", FileSystemItemType.Folder, 0, DateTimeOffset.UtcNow, false));
            return null!;
        });

        comp.WaitForState(() => comp.Markup.Contains("C:"));
        comp.Find("#address-input").Change("C:\\subdir");
        comp.Find("button[title='Go']").Click();
        comp.WaitForState(() => comp.Markup.Contains("subdir"));

        comp.Find("#file-container").KeyDown(new KeyboardEventArgs { Key = "v", CtrlKey = true });

        comp.WaitForState(() => requestSent);
        Assert.IsTrue(requestSent, "Ctrl+V should trigger a paste API request.");
    }
}
