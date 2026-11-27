using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using WebFileExplorer.Server.Controllers;
using WebFileExplorer.Server.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Tests.Unit.Controllers;

[TestClass]
public class FileExplorerControllerPhase4Tests
{
    private Mock<IFileSystemProvider> _providerMock = null!;
    private Mock<IArchiveService> _archiveServiceMock = null!;
    private Mock<IRecycleBinService> _recycleBinMock = null!;
    private Mock<ILogger<FileExplorerController>> _loggerMock = null!;
    private FileExplorerController _controller = null!;

    [TestInitialize]
    public void Setup()
    {
        _providerMock = new Mock<IFileSystemProvider>();
        _archiveServiceMock = new Mock<IArchiveService>();
        _recycleBinMock = new Mock<IRecycleBinService>();
        _recycleBinMock.Setup(r => r.IsSupported).Returns(true);
        _recycleBinMock.Setup(r => r.MoveToRecycleBin(It.IsAny<string>())).Returns(true);
        _loggerMock = new Mock<ILogger<FileExplorerController>>();
        _controller = new FileExplorerController(_providerMock.Object, _archiveServiceMock.Object, _recycleBinMock.Object, _loggerMock.Object);
    }

    [TestMethod]
    public async Task CreateFolder_ValidParameters_ReturnsOk()
    {
        var item = new FileSystemItem("New Folder", @"C:\Parent\New Folder", FileSystemItemType.Folder, 0, DateTime.Now, false);
        var expectedResult = Result<FileSystemItem>.Success(item);
        _providerMock.Setup(p => p.CreateFolderAsync(@"C:\Parent", "New Folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedResult);

        var result = await _controller.CreateFolder(@"C:\Parent", "New Folder");

        var okResult = result.Result as OkObjectResult;
        Assert.IsNotNull(okResult);
        Assert.AreEqual(200, okResult.StatusCode);
        Assert.AreEqual(expectedResult, okResult.Value);
    }

    [TestMethod]
    public async Task CreateFolder_EmptyParentPath_ReturnsBadRequest()
    {
        var result = await _controller.CreateFolder("", "New Folder");

        var badRequest = result.Result as BadRequestObjectResult;
        Assert.IsNotNull(badRequest);
        Assert.AreEqual(400, badRequest.StatusCode);
    }

    [TestMethod]
    public async Task Rename_ValidParameters_ReturnsOk()
    {
        var item = new FileSystemItem("Renamed", @"C:\Parent\Renamed", FileSystemItemType.Folder, 0, DateTime.Now, false);
        var expectedResult = Result<FileSystemItem>.Success(item);
        _providerMock.Setup(p => p.RenameAsync(@"C:\Parent\Original", "Renamed", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedResult);

        var result = await _controller.Rename(@"C:\Parent\Original", "Renamed");

        var okResult = result.Result as OkObjectResult;
        Assert.IsNotNull(okResult);
        Assert.AreEqual(200, okResult.StatusCode);
        Assert.AreEqual(expectedResult, okResult.Value);
    }

    [TestMethod]
    public async Task Delete_ValidPath_ReturnsOk()
    {
        var expectedResult = Result.Success();
        _providerMock.Setup(p => p.DeleteAsync(@"C:\Parent\ToDelete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedResult);

        var result = await _controller.Delete(@"C:\Parent\ToDelete", permanent: true);

        var okResult = result.Result as OkObjectResult;
        Assert.IsNotNull(okResult);
        Assert.AreEqual(200, okResult.StatusCode);
        Assert.AreEqual(expectedResult, okResult.Value);
    }

    [TestMethod]
    public async Task Delete_SoftDelete_UnauthorizedPath_ReturnsForbiddenAndDoesNotMoveToRecycleBin()
    {
        _providerMock.Setup(p => p.IsAuthorizedPathAsync(@"D:\Secret\file.txt", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _controller.Delete(@"D:\Secret\file.txt", permanent: false);

        var statusResult = result.Result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(403, statusResult.StatusCode);
        _recycleBinMock.Verify(r => r.MoveToRecycleBin(It.IsAny<string>()), Times.Never);
    }

    [TestMethod]
    public async Task Delete_SoftDelete_AuthorizedPath_MovesToRecycleBin()
    {
        _providerMock.Setup(p => p.IsAuthorizedPathAsync(@"C:\Parent\file.txt", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _controller.Delete(@"C:\Parent\file.txt", permanent: false);

        var okResult = result.Result as OkObjectResult;
        Assert.IsNotNull(okResult);
        _recycleBinMock.Verify(r => r.MoveToRecycleBin(@"C:\Parent\file.txt"), Times.Once);
    }

    [TestMethod]
    public async Task Rename_EmptyPath_ReturnsBadRequest()
    {
        var result = await _controller.Rename("", "NewName");

        var badRequest = result.Result as BadRequestObjectResult;
        Assert.IsNotNull(badRequest);
    }

    [TestMethod]
    public async Task Delete_EmptyPath_ReturnsBadRequest()
    {
        var result = await _controller.Delete("");

        var badRequest = result.Result as BadRequestObjectResult;
        Assert.IsNotNull(badRequest);
    }

    [TestMethod]
    public async Task Rename_ProviderFails_ReturnsBadRequestWithError()
    {
        _providerMock.Setup(p => p.RenameAsync(@"C:\Parent\Original", "Renamed", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<FileSystemItem>.Failure("Access denied."));

        var result = await _controller.Rename(@"C:\Parent\Original", "Renamed");

        var badResult = result.Result as BadRequestObjectResult;
        Assert.IsNotNull(badResult);
        var resValue = badResult.Value as Result<FileSystemItem>;
        Assert.IsNotNull(resValue);
        Assert.IsFalse(resValue.IsSuccess);
        Assert.AreEqual("Access denied.", resValue.ErrorMessage);
    }

    [TestMethod]
    public async Task Delete_ProviderFails_ReturnsBadRequestWithError()
    {
        _providerMock.Setup(p => p.DeleteAsync(@"C:\Parent\ToDelete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure("Access denied."));

        var result = await _controller.Delete(@"C:\Parent\ToDelete", permanent: true);

        var badResult = result.Result as BadRequestObjectResult;
        Assert.IsNotNull(badResult);
        var resValue = badResult.Value as Result;
        Assert.IsNotNull(resValue);
        Assert.IsFalse(resValue.IsSuccess);
        Assert.AreEqual("Access denied.", resValue.ErrorMessage);
    }
}
