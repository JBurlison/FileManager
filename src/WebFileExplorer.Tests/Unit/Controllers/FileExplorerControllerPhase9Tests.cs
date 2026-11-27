using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using WebFileExplorer.Server.Controllers;
using WebFileExplorer.Server.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Tests.Unit.Controllers;

[TestClass]
public class FileExplorerControllerPhase9Tests
{
    private Mock<IFileSystemProvider> _providerMock = null!;
    private Mock<IArchiveService> _archiveServiceMock = null!;
    private Mock<ILogger<FileExplorerController>> _loggerMock = null!;
    private FileExplorerController _controller = null!;

    [TestInitialize]
    public void Setup()
    {
        _providerMock = new Mock<IFileSystemProvider>();
        _archiveServiceMock = new Mock<IArchiveService>();
        _loggerMock = new Mock<ILogger<FileExplorerController>>();
        _controller = new FileExplorerController(_providerMock.Object, _archiveServiceMock.Object, MockHelper.GetMockRecycleBinService(), _loggerMock.Object);
    }

    [TestMethod]
    public async Task Compress_ValidRequest_CallsServiceAndReturnsOk()
    {
        var request = new CompressRequest
        {
            SourcePaths = new List<string> { "C:\\Source\\file1.txt" },
            DestinationZipPath = "C:\\Source\\archive.zip"
        };

        _providerMock.Setup(p => p.IsAuthorizedPathAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await _controller.Compress(request);

        var okResult = result.Result as OkObjectResult;
        Assert.IsNotNull(okResult);
        Assert.AreEqual(200, okResult.StatusCode);
        _archiveServiceMock.Verify(a => a.CreateZipAsync(request.SourcePaths, request.DestinationZipPath, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task Compress_ArchiveConflictException_ReturnsConflict()
    {
        var request = new CompressRequest
        {
            SourcePaths = new List<string> { "C:\\Source\\file1.txt" },
            DestinationZipPath = "C:\\Source\\archive.zip"
        };

        _providerMock.Setup(p => p.IsAuthorizedPathAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _archiveServiceMock.Setup(a => a.CreateZipAsync(request.SourcePaths, request.DestinationZipPath, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ArchiveConflictException("Target file 'archive.zip' already exists."));

        var result = await _controller.Compress(request);

        var conflictResult = result.Result as ConflictObjectResult;
        Assert.IsNotNull(conflictResult);
        Assert.AreEqual(409, conflictResult.StatusCode);
        var payload = conflictResult.Value as Result;
        Assert.IsNotNull(payload);
        Assert.AreEqual(ResultErrorCodes.Conflict, payload.ErrorCode);
    }

    [TestMethod]
    public async Task Extract_ValidRequest_CallsServiceAndReturnsOk()
    {
        var request = new ExtractRequest
        {
            ZipPath = "C:\\Source\\archive.zip",
            DestinationFolderPath = "C:\\Source\\Folder",
            Resolution = ConflictResolution.Overwrite
        };

        _providerMock.Setup(p => p.IsAuthorizedPathAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await _controller.Extract(request);

        var okResult = result.Result as OkObjectResult;
        Assert.IsNotNull(okResult);
        Assert.AreEqual(200, okResult.StatusCode);
        _archiveServiceMock.Verify(a => a.ExtractZipAsync(request.ZipPath, request.DestinationFolderPath, request.Resolution, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task Extract_ArchiveConflictException_ReturnsConflictWithErrorCode()
    {
        var request = new ExtractRequest
        {
            ZipPath = "C:\\Source\\archive.zip",
            DestinationFolderPath = "C:\\Source\\Folder",
            Resolution = ConflictResolution.None
        };

        _providerMock.Setup(p => p.IsAuthorizedPathAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _archiveServiceMock.Setup(a => a.ExtractZipAsync(request.ZipPath, request.DestinationFolderPath, request.Resolution, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ArchiveConflictException("One or more files already exist in the destination."));

        var result = await _controller.Extract(request);

        var conflictResult = result.Result as ConflictObjectResult;
        Assert.IsNotNull(conflictResult);
        Assert.AreEqual(409, conflictResult.StatusCode);
        var payload = conflictResult.Value as Result;
        Assert.IsNotNull(payload);
        Assert.AreEqual(ResultErrorCodes.Conflict, payload.ErrorCode);
        StringAssert.Contains(payload.ErrorMessage!, "already exist");
    }

    [TestMethod]
    public async Task Extract_InvalidDataException_ReturnsBadRequest()
    {
        var request = new ExtractRequest
        {
            ZipPath = "C:\\Source\\invalid.zip",
            DestinationFolderPath = "C:\\Source\\Folder",
            Resolution = ConflictResolution.None
        };

        _providerMock.Setup(p => p.IsAuthorizedPathAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _archiveServiceMock.Setup(a => a.ExtractZipAsync(request.ZipPath, request.DestinationFolderPath, request.Resolution, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidDataException("Invalid ZIP file"));

        var result = await _controller.Extract(request);

        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.IsNotNull(badRequestResult, "Should return BadRequest when InvalidDataException is thrown");
        Assert.AreEqual(400, badRequestResult.StatusCode);
    }

    [TestMethod]
    public async Task Extract_ZipBombLimitExceeded_ReturnsBadRequest()
    {
        var request = new ExtractRequest
        {
            ZipPath = "C:\\Source\\bomb.zip",
            DestinationFolderPath = "C:\\Source\\Folder",
            Resolution = ConflictResolution.Overwrite
        };

        _providerMock.Setup(p => p.IsAuthorizedPathAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _archiveServiceMock.Setup(a => a.ExtractZipAsync(request.ZipPath, request.DestinationFolderPath, request.Resolution, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Extracted archive size exceeds the maximum permitted limit."));

        var result = await _controller.Extract(request);

        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.IsNotNull(badRequestResult);
        Assert.AreEqual(400, badRequestResult.StatusCode);
    }
}
