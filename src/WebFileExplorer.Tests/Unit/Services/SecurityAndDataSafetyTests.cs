using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using WebFileExplorer.Server.Configuration;
using WebFileExplorer.Server.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Tests.Unit.Services;

[TestClass]
public class SecurityAndDataSafetyTests
{
    private string _sandboxDir = null!;
    private string _allowedRoot = null!;
    private string _outsideRoot = null!;
    private FileSystemProvider _provider = null!;

    [TestInitialize]
    public void Setup()
    {
        _sandboxDir = Path.Combine(Path.GetTempPath(), "WfeSecurityTests_" + Guid.NewGuid().ToString("N"));
        _allowedRoot = Path.Combine(_sandboxDir, "Allowed");
        _outsideRoot = Path.Combine(_sandboxDir, "Outside");
        Directory.CreateDirectory(_allowedRoot);
        Directory.CreateDirectory(_outsideRoot);

        var options = Options.Create(new ExplorerOptions
        {
            AuthorizedRoots = [_allowedRoot],
            MaxExtractSizeBytes = 1024,
            MaxExtractEntries = 5
        });

        _provider = new FileSystemProvider(options, Mock.Of<ILogger<FileSystemProvider>>());
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_sandboxDir))
        {
            try { Directory.Delete(_sandboxDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task CreateFolderAsync_TraversalAndRootedNames_AreRejected()
    {
        var sub = Path.Combine(_allowedRoot, "Sub");
        Directory.CreateDirectory(sub);

        var traversalResult = await _provider.CreateFolderAsync(sub, @"..\Escaped");
        var nestedResult = await _provider.CreateFolderAsync(sub, @"Nested\Child");
        var rootedResult = await _provider.CreateFolderAsync(sub, Path.Combine(_allowedRoot, "Other"));

        Assert.IsFalse(traversalResult.IsSuccess);
        Assert.IsFalse(nestedResult.IsSuccess);
        Assert.IsFalse(rootedResult.IsSuccess);
        Assert.IsFalse(Directory.Exists(Path.Combine(_allowedRoot, "Escaped")));
        Assert.IsFalse(Directory.Exists(Path.Combine(sub, "Nested")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_allowedRoot, "Other")));
    }

    [TestMethod]
    public async Task RenameAsync_TraversalName_IsRejected()
    {
        var sub = Path.Combine(_allowedRoot, "Sub");
        Directory.CreateDirectory(sub);
        var file = Path.Combine(sub, "file.txt");
        await File.WriteAllTextAsync(file, "data");

        var result = await _provider.RenameAsync(file, @"..\moved.txt");

        Assert.IsFalse(result.IsSuccess);
        Assert.IsTrue(File.Exists(file));
        Assert.IsFalse(File.Exists(Path.Combine(_allowedRoot, "moved.txt")));
    }

    [TestMethod]
    public async Task RenameAsync_CaseOnlyChange_SucceedsForFilesAndFolders()
    {
        var file = Path.Combine(_allowedRoot, "notes.txt");
        var dir = Path.Combine(_allowedRoot, "myfolder");
        await File.WriteAllTextAsync(file, "hello");
        Directory.CreateDirectory(dir);

        var fileResult = await _provider.RenameAsync(file, "Notes.txt");
        var dirResult = await _provider.RenameAsync(dir, "MyFolder");

        Assert.IsTrue(fileResult.IsSuccess, fileResult.ErrorMessage);
        Assert.IsTrue(dirResult.IsSuccess, dirResult.ErrorMessage);
        Assert.AreEqual("Notes.txt", new DirectoryInfo(_allowedRoot).GetFiles("Notes.txt").Single().Name);
        Assert.AreEqual("MyFolder", new DirectoryInfo(_allowedRoot).GetDirectories("MyFolder").Single().Name);
    }

    [TestMethod]
    public async Task MoveAsync_OntoSelfWithOverwrite_DoesNotDeleteSourceFileOrFolder()
    {
        var file = Path.Combine(_allowedRoot, "important.txt");
        await File.WriteAllTextAsync(file, "critical data");

        var subDir = Path.Combine(_allowedRoot, "ImportantDir");
        Directory.CreateDirectory(subDir);
        var nested = Path.Combine(subDir, "keep.txt");
        await File.WriteAllTextAsync(nested, "keep me");

        var fileMoveResult = await _provider.MoveAsync([file], _allowedRoot, ConflictResolution.Overwrite);
        var dirMoveResult = await _provider.MoveAsync([subDir], _allowedRoot, ConflictResolution.Overwrite);

        Assert.IsFalse(fileMoveResult.IsSuccess);
        Assert.IsFalse(dirMoveResult.IsSuccess);
        Assert.IsTrue(File.Exists(file), "Source file must not be deleted on self-move overwrite.");
        Assert.AreEqual("critical data", await File.ReadAllTextAsync(file));
        Assert.IsTrue(File.Exists(nested), "Source directory contents must not be deleted on self-move overwrite.");
        Assert.AreEqual("keep me", await File.ReadAllTextAsync(nested));
    }

    [TestMethod]
    public async Task CopyAsync_OntoSelfWithOverwrite_DoesNotCorruptSourceFile()
    {
        var file = Path.Combine(_allowedRoot, "important.txt");
        await File.WriteAllTextAsync(file, "original bytes");

        var result = await _provider.CopyAsync([file], _allowedRoot, ConflictResolution.Overwrite);

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual("original bytes", await File.ReadAllTextAsync(file));
    }

    [TestMethod]
    public async Task MoveAsync_FileOverExistingDirectory_FailsCleanlyWithoutDataLoss()
    {
        var srcDir = Path.Combine(_allowedRoot, "Src");
        var destDir = Path.Combine(_allowedRoot, "Dest");
        var collidingDir = Path.Combine(destDir, "item");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(collidingDir);
        var srcFile = Path.Combine(srcDir, "item");
        await File.WriteAllTextAsync(srcFile, "file content");

        var result = await _provider.MoveAsync([srcFile], destDir, ConflictResolution.Overwrite);

        Assert.IsFalse(result.IsSuccess);
        Assert.IsTrue(File.Exists(srcFile));
        Assert.IsTrue(Directory.Exists(collidingDir));
    }

    [TestMethod]
    public async Task GetPropertiesAsync_NonExistentPath_ReturnsNull()
    {
        var missing = Path.Combine(_allowedRoot, "does-not-exist.txt");

        var props = await _provider.GetPropertiesAsync([missing]);

        Assert.IsNull(props);
    }

    [TestMethod]
    public async Task IntermediateDirectoryJunction_ToOutsideRoot_IsBlockedForNestedFile()
    {
        var secretFile = Path.Combine(_outsideRoot, "secret.txt");
        await File.WriteAllTextAsync(secretFile, "top secret");

        var junctionPath = Path.Combine(_allowedRoot, "escape_link");
        // Create an NTFS directory junction (requires no elevation on Windows).
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{_outsideRoot}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        await proc.WaitForExitAsync();

        if (proc.ExitCode != 0 || !Directory.Exists(junctionPath))
        {
            Assert.Inconclusive("Unable to create NTFS directory junction in this environment.");
        }

        var escapedFilePath = Path.Combine(junctionPath, "secret.txt");
        var authorized = await _provider.IsAuthorizedPathAsync(escapedFilePath);
        var streamResult = await _provider.GetFileStreamAsync(escapedFilePath);

        Assert.IsFalse(authorized, "Nested file reached through an intermediate junction pointing outside AuthorizedRoots must be denied.");
        Assert.IsFalse(streamResult.IsSuccess);
        Assert.AreEqual(ResultErrorCodes.Forbidden, streamResult.ErrorCode);
    }

    [TestMethod]
    public async Task ArchiveService_ZipSlipEntry_IsRejectedBeforeConflictCheck()
    {
        var outsideExisting = Path.Combine(_outsideRoot, "exists.txt");
        await File.WriteAllTextAsync(outsideExisting, "outside");

        var zipPath = Path.Combine(_allowedRoot, "slip.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../Outside/exists.txt");
            await using var sw = new StreamWriter(entry.Open());
            await sw.WriteAsync("pwned");
        }

        var archiveService = new ArchiveService();
        var ex = await Assert.ThrowsExactlyAsync<IOException>(() =>
            archiveService.ExtractZipAsync(zipPath, _allowedRoot, ConflictResolution.None));

        StringAssert.Contains(ex.Message, "outside the destination folder");
        Assert.AreEqual("outside", await File.ReadAllTextAsync(outsideExisting));
    }

    [TestMethod]
    public async Task ArchiveService_ZipBombSizeLimit_ThrowsInvalidOperationException()
    {
        var zipPath = Path.Combine(_allowedRoot, "large.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("payload.txt");
            await using var sw = new StreamWriter(entry.Open());
            await sw.WriteAsync(new string('A', 4096));
        }

        var archiveService = new ArchiveService(Options.Create(new ExplorerOptions
        {
            MaxExtractSizeBytes = 512,
            MaxExtractEntries = 100
        }));

        var extractDir = Path.Combine(_allowedRoot, "out");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            archiveService.ExtractZipAsync(zipPath, extractDir, ConflictResolution.Overwrite));
    }

    [TestMethod]
    public void ExplorerPath_HandlesWindowsDriveRootsAndNestedPaths()
    {
        Assert.AreEqual(@"D:\test.txt", WebFileExplorer.Shared.Utilities.ExplorerPath.Combine(@"D:\", "test.txt"));
        Assert.AreEqual(@"C:\Users\Photos", WebFileExplorer.Shared.Utilities.ExplorerPath.Combine(@"C:\Users", "Photos"));
        Assert.AreEqual(@"C:\Users", WebFileExplorer.Shared.Utilities.ExplorerPath.GetDirectoryName(@"C:\Users\Photos"));
        Assert.AreEqual(@"C:\", WebFileExplorer.Shared.Utilities.ExplorerPath.GetDirectoryName(@"C:\Users"));
        Assert.AreEqual(string.Empty, WebFileExplorer.Shared.Utilities.ExplorerPath.GetDirectoryName(@"C:\"));
    }
}
