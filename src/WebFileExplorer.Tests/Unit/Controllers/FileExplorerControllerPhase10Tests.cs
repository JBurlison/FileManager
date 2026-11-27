using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using WebFileExplorer.Server.Configuration;
using WebFileExplorer.Server.Controllers;
using WebFileExplorer.Server.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Tests.Unit.Controllers;

[TestClass]
public class FileExplorerControllerPhase10Tests
{
    private Mock<IFileSystemProvider> _mockFileSystemProvider = null!;
    private Mock<IArchiveService> _mockArchiveService = null!;
    private Mock<IRecycleBinService> _mockRecycleBinService = null!;
    private Mock<ILogger<FileExplorerController>> _mockLogger = null!;

    [TestInitialize]
    public void Setup()
    {
        _mockFileSystemProvider = new Mock<IFileSystemProvider>();
        _mockArchiveService = new Mock<IArchiveService>();
        _mockRecycleBinService = new Mock<IRecycleBinService>();
        _mockRecycleBinService.Setup(s => s.IsSupported).Returns(true);
        _mockLogger = new Mock<ILogger<FileExplorerController>>();
    }

    private FileExplorerController CreateController(ExplorerOptions? options = null)
    {
        return new FileExplorerController(
            _mockFileSystemProvider.Object,
            _mockArchiveService.Object,
            _mockRecycleBinService.Object,
            _mockLogger.Object,
            options != null ? Options.Create(options) : null
        );
    }

    [TestMethod]
    public async Task GetRecycleBin_ReturnsOnlyAuthorizedItems()
    {
        var controller = CreateController();
        var allowedItem = new RecycleBinItem("Allowed.txt", @"C:\Allowed", DateTimeOffset.Now, "123", 100);
        var secretItem = new RecycleBinItem("Secret.txt", @"D:\Secret", DateTimeOffset.Now, "456", 200);
        _mockRecycleBinService.Setup(s => s.GetDeletedItems()).Returns([allowedItem, secretItem]);
        _mockFileSystemProvider.Setup(p => p.IsAuthorizedPathAsync(@"C:\Allowed", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _mockFileSystemProvider.Setup(p => p.IsAuthorizedPathAsync(@"D:\Secret", It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await controller.GetRecycleBin();

        var okResult = result.Result as OkObjectResult;
        Assert.IsNotNull(okResult);
        var items = (okResult.Value as IEnumerable<RecycleBinItem>)?.ToList();
        Assert.IsNotNull(items);
        Assert.HasCount(1, items);
        Assert.AreEqual("Allowed.txt", items[0].Name);
    }

    [TestMethod]
    public async Task RestoreRecycleBinItem_AuthorizedItem_ReturnsOkResult()
    {
        var controller = CreateController();
        _mockRecycleBinService.Setup(s => s.GetDeletedItems())
            .Returns([new RecycleBinItem("Test", @"C:\Allowed", DateTimeOffset.Now, "123", 100)]);
        _mockFileSystemProvider.Setup(p => p.IsAuthorizedPathAsync(@"C:\Allowed", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _mockRecycleBinService.Setup(s => s.RestoreItem("123")).Returns(true);

        var result = await controller.RestoreRecycleBinItem("123");

        Assert.IsInstanceOfType<OkObjectResult>(result.Result);
    }

    [TestMethod]
    public async Task RestoreRecycleBinItem_UnauthorizedItem_Returns403()
    {
        var controller = CreateController();
        _mockRecycleBinService.Setup(s => s.GetDeletedItems())
            .Returns([new RecycleBinItem("Secret", @"D:\Secret", DateTimeOffset.Now, "999", 100)]);
        _mockFileSystemProvider.Setup(p => p.IsAuthorizedPathAsync(@"D:\Secret", It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await controller.RestoreRecycleBinItem("999");

        var statusResult = result.Result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(403, statusResult.StatusCode);
        _mockRecycleBinService.Verify(s => s.RestoreItem(It.IsAny<string>()), Times.Never);
    }

    [TestMethod]
    public async Task DeleteRecycleBinItem_UnauthorizedItem_Returns403()
    {
        var controller = CreateController();
        _mockRecycleBinService.Setup(s => s.GetDeletedItems())
            .Returns([new RecycleBinItem("Secret", @"D:\Secret", DateTimeOffset.Now, "999", 100)]);
        _mockFileSystemProvider.Setup(p => p.IsAuthorizedPathAsync(@"D:\Secret", It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await controller.DeleteRecycleBinItem("999");

        var statusResult = result.Result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(403, statusResult.StatusCode);
        _mockRecycleBinService.Verify(s => s.DeleteItem(It.IsAny<string>()), Times.Never);
    }

    [TestMethod]
    public async Task EmptyRecycleBin_DisabledByDefault_Returns403()
    {
        var controller = CreateController();

        var result = await controller.EmptyRecycleBin();

        var statusResult = result.Result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(403, statusResult.StatusCode);
        _mockRecycleBinService.Verify(s => s.EmptyBin(), Times.Never);
    }

    [TestMethod]
    public async Task EmptyRecycleBin_WhenExplicitlyEnabled_ReturnsOkResult()
    {
        var controller = CreateController(new ExplorerOptions { AllowEmptyRecycleBin = true });
        _mockRecycleBinService.Setup(s => s.EmptyBin()).Returns(true);

        var result = await controller.EmptyRecycleBin();

        Assert.IsInstanceOfType<OkObjectResult>(result.Result);
        _mockRecycleBinService.Verify(s => s.EmptyBin(), Times.Once);
    }

    [TestMethod]
    public async Task GetRecycleBin_WhenNotSupported_Returns501()
    {
        var controller = CreateController();
        _mockRecycleBinService.Setup(s => s.IsSupported).Returns(false);

        var result = await controller.GetRecycleBin();

        var statusResult = result.Result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(501, statusResult.StatusCode);
        Assert.AreEqual("Recycle Bin is unsupported or unavailable on this system.", statusResult.Value);
    }

    [TestMethod]
    public async Task RestoreRecycleBinItem_WhenNotSupported_Returns501()
    {
        var controller = CreateController();
        _mockRecycleBinService.Setup(s => s.IsSupported).Returns(false);

        var result = await controller.RestoreRecycleBinItem("123");

        var statusResult = result.Result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(501, statusResult.StatusCode);
    }

    [TestMethod]
    public async Task EmptyRecycleBin_WhenNotSupported_Returns501()
    {
        var controller = CreateController(new ExplorerOptions { AllowEmptyRecycleBin = true });
        _mockRecycleBinService.Setup(s => s.IsSupported).Returns(false);

        var result = await controller.EmptyRecycleBin();

        var statusResult = result.Result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(501, statusResult.StatusCode);
    }

    [TestMethod]
    public async Task DeleteRecycleBinItem_WhenNotSupported_Returns501()
    {
        var controller = CreateController();
        _mockRecycleBinService.Setup(s => s.IsSupported).Returns(false);

        var result = await controller.DeleteRecycleBinItem("123");

        var statusResult = result.Result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(501, statusResult.StatusCode);
    }
}
