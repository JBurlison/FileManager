using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using WebFileExplorer.Server.Controllers;
using WebFileExplorer.Server.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Tests.Unit.Controllers;

[TestClass]
public class FileExplorerControllerPhase7Tests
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
        _controller = new FileExplorerController(_providerMock.Object, _archiveServiceMock.Object, MockHelper.GetMockRecycleBinService(), _loggerMock.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
    }

    [TestMethod]
    public async Task Download_EmptyPath_ReturnsBadRequest()
    {
        var result = await _controller.Download(string.Empty);

        var badRequestResult = result as BadRequestObjectResult;
        Assert.IsNotNull(badRequestResult);
        Assert.AreEqual("Path is required.", badRequestResult.Value);
    }

    [TestMethod]
    public async Task Download_FileNotFound_ReturnsNotFound()
    {
        var path = "C:\\Missing\\file.txt";
        _providerMock.Setup(x => x.GetFileStreamAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Stream>.Failure("File not found.", ResultErrorCodes.NotFound));

        var result = await _controller.Download(path);

        var notFoundResult = result as NotFoundObjectResult;
        Assert.IsNotNull(notFoundResult);
        Assert.AreEqual("File not found.", notFoundResult.Value);
    }

    [TestMethod]
    public async Task Download_Unauthorized_ReturnsForbidden()
    {
        var path = "C:\\Secret\\file.txt";
        _providerMock.Setup(x => x.GetFileStreamAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Stream>.Failure("Access denied.", ResultErrorCodes.Forbidden));

        var result = await _controller.Download(path);

        var objectResult = result as ObjectResult;
        Assert.IsNotNull(objectResult);
        Assert.AreEqual(403, objectResult.StatusCode);
    }

    [TestMethod]
    public async Task Download_ValidPath_ReturnsFileStreamResult()
    {
        var path = "C:\\Data\\file.txt";
        var stream = new MemoryStream();
        _providerMock.Setup(x => x.GetFileStreamAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Stream>.Success(stream));

        var result = await _controller.Download(path);

        var fileResult = result as FileStreamResult;
        Assert.IsNotNull(fileResult);
        Assert.AreEqual("text/plain", fileResult.ContentType);
        Assert.AreEqual("file.txt", fileResult.FileDownloadName);
        Assert.IsTrue(fileResult.EnableRangeProcessing);
        Assert.AreEqual("nosniff", _controller.Response.Headers["X-Content-Type-Options"].ToString());
        Assert.AreSame(stream, fileResult.FileStream);
    }

    [TestMethod]
    public async Task Download_HtmlInline_ForcesTextPlain()
    {
        var path = "C:\\Data\\index.html";
        var stream = new MemoryStream();
        _providerMock.Setup(x => x.GetFileStreamAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Stream>.Success(stream));

        var result = await _controller.Download(path, inline: true);

        var fileResult = result as FileStreamResult;
        Assert.IsNotNull(fileResult);
        Assert.AreEqual("text/plain", fileResult.ContentType);
        Assert.IsTrue(string.IsNullOrEmpty(fileResult.FileDownloadName));
        Assert.AreEqual("nosniff", _controller.Response.Headers["X-Content-Type-Options"].ToString());
        Assert.AreSame(stream, fileResult.FileStream);
    }

    [TestMethod]
    [DataRow("C:\\Data\\script.js")]
    [DataRow("C:\\Data\\module.mjs")]
    [DataRow("C:\\Data\\vector.svg")]
    public async Task Download_DangerousInlineTypes_ForceTextPlain(string path)
    {
        var stream = new MemoryStream();
        _providerMock.Setup(x => x.GetFileStreamAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Stream>.Success(stream));

        var result = await _controller.Download(path, inline: true);

        var fileResult = result as FileStreamResult;
        Assert.IsNotNull(fileResult);
        Assert.AreEqual("text/plain", fileResult.ContentType);
    }

    [TestMethod]
    public async Task Download_UnknownExtension_UsesOctetStream()
    {
        var path = "C:\\Data\\file.unknown";
        var stream = new MemoryStream();
        _providerMock.Setup(x => x.GetFileStreamAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Stream>.Success(stream));

        var result = await _controller.Download(path);

        var fileResult = result as FileStreamResult;
        Assert.IsNotNull(fileResult);
        Assert.AreEqual("application/octet-stream", fileResult.ContentType);
        Assert.AreEqual("file.unknown", fileResult.FileDownloadName);
    }
}
