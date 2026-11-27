using Microsoft.Extensions.Options;
using WebFileExplorer.Server.Configuration;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Server.Services;

public class FileSystemProvider : IFileSystemProvider
{
    private const int ERROR_SHARING_VIOLATION = 32;
    private const int ERROR_LOCK_VIOLATION = 33;
    private const int CopyBufferSize = 81_920;
    private const int MaxLinkResolutionHops = 16;

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private readonly ExplorerOptions _options;
    private readonly ILogger<FileSystemProvider> _logger;

    public FileSystemProvider(IOptions<ExplorerOptions> options, ILogger<FileSystemProvider> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    private static string EnsureTrailingSlash(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
    }

    private static bool IsValidSingleSegmentName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (name == "." || name == "..")
        {
            return false;
        }

        if (name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar))
        {
            return false;
        }

        return name.IndexOfAny(InvalidFileNameChars) < 0;
    }

    /// <summary>
    /// Checks if a given path is authorized by the configured roots.
    /// </summary>
    public Task<bool> IsAuthorizedPathAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.FromResult(false);
        }

        try
        {
            EnsureAuthorizedPath(path);
            return Task.FromResult(true);
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult(false);
        }
        catch (ArgumentException)
        {
            return Task.FromResult(false);
        }
        catch (PathTooLongException)
        {
            return Task.FromResult(false);
        }
        catch (NotSupportedException)
        {
            return Task.FromResult(false);
        }
    }

    private void EnsureAuthorizedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new UnauthorizedAccessException("Path is required.");
        }

        var fullPath = Path.GetFullPath(path);
        var canonicalPath = ResolveFinalPath(fullPath, failClosed: true);

        if (_options.AuthorizedRoots == null || _options.AuthorizedRoots.Length == 0)
        {
            throw new UnauthorizedAccessException("No authorized roots are configured.");
        }

        bool authorized = false;
        var pathWithSlash = EnsureTrailingSlash(canonicalPath);

        foreach (var root in _options.AuthorizedRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var fullRoot = ResolveFinalPath(Path.GetFullPath(root), failClosed: false);
            var rootWithSlash = EnsureTrailingSlash(fullRoot);

            if (pathWithSlash.StartsWith(rootWithSlash, StringComparison.OrdinalIgnoreCase))
            {
                authorized = true;
                break;
            }
        }

        if (!authorized)
        {
            _logger.LogWarning("Access denied to unauthorized path: {Path}", fullPath);
            throw new UnauthorizedAccessException($"Access to the path '{fullPath}' is denied.");
        }
    }

    /// <summary>
    /// Resolves reparse points (junctions, symlinks) across every existing segment of the path
    /// from root to leaf. Unlike calling ResolveLinkTarget only on the leaf, walking each segment
    /// prevents an intermediate junction/symlink inside an authorized root from escaping outside.
    /// </summary>
    private static string ResolveFinalPath(string fullPath, bool failClosed)
    {
        try
        {
            var currentFull = Path.GetFullPath(fullPath);

            for (int hop = 0; hop < MaxLinkResolutionHops; hop++)
            {
                var root = Path.GetPathRoot(currentFull);
                if (string.IsNullOrEmpty(root))
                {
                    return currentFull;
                }

                var relative = currentFull.Substring(root.Length);
                var segments = relative.Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                    StringSplitOptions.RemoveEmptyEntries);

                var current = root;
                bool redirected = false;

                for (int i = 0; i < segments.Length; i++)
                {
                    var next = Path.Combine(current, segments[i]);

                    if (TryResolveSegmentLink(next, out var targetPath))
                    {
                        var remaining = segments.Skip(i + 1).ToArray();
                        currentFull = remaining.Length == 0
                            ? Path.GetFullPath(targetPath)
                            : Path.GetFullPath(Path.Combine(new[] { targetPath }.Concat(remaining).ToArray()));
                        redirected = true;
                        break;
                    }

                    if (!Directory.Exists(next) && !File.Exists(next))
                    {
                        var remaining = segments.Skip(i).ToArray();
                        current = Path.GetFullPath(Path.Combine(new[] { current }.Concat(remaining).ToArray()));
                        break;
                    }

                    current = next;
                }

                if (!redirected)
                {
                    return Path.GetFullPath(current);
                }
            }

            if (failClosed)
            {
                throw new UnauthorizedAccessException("Path link resolution exceeded maximum hop limit.");
            }

            return currentFull;
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (Exception ex) when (failClosed)
        {
            throw new UnauthorizedAccessException($"Unable to securely resolve path '{fullPath}'.", ex);
        }
        catch
        {
            return fullPath;
        }
    }

    private static bool TryResolveSegmentLink(string segmentPath, out string resolvedTarget)
    {
        resolvedTarget = string.Empty;

        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(segmentPath);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            // Non-existent drive or unready media for non-existent path.
            if (!Directory.Exists(segmentPath) && !File.Exists(segmentPath))
            {
                return false;
            }
            throw;
        }

        if ((attributes & FileAttributes.ReparsePoint) == 0)
        {
            return false;
        }

        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(segmentPath)
            : new FileInfo(segmentPath);

        // If this reparse point is a symlink or junction, ResolveLinkTarget returns its target.
        // Non-symlink reparse points (e.g., OneDrive cloud placeholders) have LinkTarget == null.
        if (info.LinkTarget == null)
        {
            return false;
        }

        var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
        if (resolved != null)
        {
            resolvedTarget = Path.GetFullPath(resolved.FullName);
            return true;
        }

        // Dangling symlink: resolve relative LinkTarget lexically against the parent directory.
        var parentDir = Path.GetDirectoryName(segmentPath) ?? Path.GetPathRoot(segmentPath) ?? string.Empty;
        resolvedTarget = Path.GetFullPath(Path.Combine(parentDir, info.LinkTarget));
        return true;
    }

    public Task<IEnumerable<DriveItem>> GetAuthorizedRootsAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IEnumerable<DriveItem>>(() =>
        {
            if (_options.AuthorizedRoots == null)
            {
                return Enumerable.Empty<DriveItem>();
            }

            var result = new List<DriveItem>(_options.AuthorizedRoots.Length);
            var drives = DriveInfo.GetDrives();

            foreach (var root in _options.AuthorizedRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var fullRoot = Path.GetFullPath(root);

                    if (Directory.Exists(fullRoot))
                    {
                        DriveInfo? match = drives
                            .FirstOrDefault(d => fullRoot.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase));

                        if (match != null && match.IsReady)
                        {
                            var name = string.Equals(fullRoot, match.Name, StringComparison.OrdinalIgnoreCase)
                                ? match.Name
                                : new DirectoryInfo(fullRoot).Name;
                            result.Add(new DriveItem(name, fullRoot, match.AvailableFreeSpace, match.TotalSize));
                        }
                        else
                        {
                            var dirInfo = new DirectoryInfo(fullRoot);
                            result.Add(new DriveItem(dirInfo.Name, fullRoot, 0, 0));
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to get drive info for root: {Root}", root);
                }
            }

            return result;
        }, cancellationToken);
    }

    public Task<PagedResult<FileSystemItem>> ListDirectoriesAsync(
        string path,
        bool showHidden = false,
        int? skip = null,
        int? take = null,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        EnsureAuthorizedPath(fullPath);

        return Task.Run(() =>
        {
            var directoryInfo = new DirectoryInfo(fullPath);
            if (!directoryInfo.Exists)
            {
                throw new DirectoryNotFoundException($"Directory '{fullPath}' not found.");
            }

            try
            {
                var options = new EnumerationOptions { IgnoreInaccessible = true };
                var items = new List<FileSystemItem>();

                foreach (var entry in directoryInfo.EnumerateFileSystemInfos("*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var isHidden = (entry.Attributes & FileAttributes.Hidden) != 0;
                    if (!showHidden && isHidden)
                    {
                        continue;
                    }

                    if (entry is DirectoryInfo dir)
                    {
                        items.Add(new FileSystemItem(
                            dir.Name,
                            dir.FullName,
                            FileSystemItemType.Folder,
                            0,
                            dir.LastWriteTimeUtc,
                            isHidden));
                    }
                    else if (entry is FileInfo file)
                    {
                        var isArchive = file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase);
                        items.Add(new FileSystemItem(
                            file.Name,
                            file.FullName,
                            isArchive ? FileSystemItemType.Archive : FileSystemItemType.File,
                            file.Length,
                            file.LastWriteTimeUtc,
                            isHidden));
                    }
                }

                var sorted = items
                    .OrderBy(i => i.Type != FileSystemItemType.Folder)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                int total = sorted.Count;
                IEnumerable<FileSystemItem> paged = sorted.Skip(Math.Max(0, skip ?? 0));
                if (take.HasValue)
                {
                    paged = paged.Take(Math.Max(0, take.Value));
                }

                return new PagedResult<FileSystemItem>
                {
                    Items = paged.ToList(),
                    TotalCount = total
                };
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied when enumerating directory: {Path}", fullPath);
                throw;
            }
        }, cancellationToken);
    }

    public async Task<Result<FileSystemItem>> CreateFolderAsync(string parentPath, string folderName, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!IsValidSingleSegmentName(folderName))
            {
                return Result<FileSystemItem>.Failure("The provided folder name is invalid.", ResultErrorCodes.InvalidInput);
            }

            var fullParentPath = Path.GetFullPath(parentPath);
            EnsureAuthorizedPath(fullParentPath);

            var newFolderPath = Path.Combine(fullParentPath, folderName);
            var fullNewPath = Path.GetFullPath(newFolderPath);

            // Verify newFolderPath stays a direct child of fullParentPath (blocks path traversal).
            var expectedParent = Path.GetDirectoryName(fullNewPath);
            if (!string.Equals(
                    EnsureTrailingSlash(expectedParent ?? string.Empty),
                    EnsureTrailingSlash(fullParentPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                return Result<FileSystemItem>.Failure("The provided folder name is invalid.", ResultErrorCodes.InvalidInput);
            }

            EnsureAuthorizedPath(fullNewPath);

            var dirInfo = await Task.Run(() =>
            {
                if (Directory.Exists(fullNewPath) || File.Exists(fullNewPath))
                {
                    return null;
                }
                return Directory.CreateDirectory(fullNewPath);
            }, cancellationToken);

            if (dirInfo == null)
            {
                return Result<FileSystemItem>.Failure($"An item with the name '{folderName}' already exists.", ResultErrorCodes.Conflict);
            }

            var item = new FileSystemItem(
                dirInfo.Name,
                dirInfo.FullName,
                FileSystemItemType.Folder,
                0,
                dirInfo.LastWriteTimeUtc,
                (dirInfo.Attributes & FileAttributes.Hidden) == FileAttributes.Hidden
            );
            return Result<FileSystemItem>.Success(item);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied creating folder {FolderName} in {ParentPath}.", folderName, parentPath);
            return Result<FileSystemItem>.Failure("Access denied. You do not have permission to create this folder.", ResultErrorCodes.Forbidden);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Invalid name supplied creating folder {FolderName}.", folderName);
            return Result<FileSystemItem>.Failure("The provided folder name is invalid.", ResultErrorCodes.InvalidInput);
        }
        catch (PathTooLongException ex)
        {
            _logger.LogWarning(ex, "Path too long creating folder {FolderName} in {ParentPath}.", folderName, parentPath);
            return Result<FileSystemItem>.Failure("The folder name or path is too long.", ResultErrorCodes.InvalidInput);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == ERROR_SHARING_VIOLATION || (ex.HResult & 0xFFFF) == ERROR_LOCK_VIOLATION)
        {
            _logger.LogWarning(ex, "File lock error creating folder {FolderName} in {ParentPath}.", folderName, parentPath);
            return Result<FileSystemItem>.Failure("The location is currently locked or in use by another process.", ResultErrorCodes.Error);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "I/O error creating folder {FolderName} in {ParentPath}.", folderName, parentPath);
            return Result<FileSystemItem>.Failure("An I/O error occurred while creating the folder.", ResultErrorCodes.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create folder {FolderName} in {ParentPath}.", folderName, parentPath);
            return Result<FileSystemItem>.Failure("An unexpected error occurred while creating the folder.", ResultErrorCodes.Error);
        }
    }

    public async Task<Result<FileSystemItem>> RenameAsync(string path, string newName, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!IsValidSingleSegmentName(newName))
            {
                return Result<FileSystemItem>.Failure("The provided name or path is invalid.", ResultErrorCodes.InvalidInput);
            }

            var fullPath = Path.GetFullPath(path);
            EnsureAuthorizedPath(fullPath);

            var trimmedFullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parentDir = Path.GetDirectoryName(trimmedFullPath);
            if (parentDir == null)
            {
                return Result<FileSystemItem>.Failure("Cannot rename root directory.", ResultErrorCodes.InvalidInput);
            }

            var newPath = Path.Combine(parentDir, newName);
            var fullNewPath = Path.GetFullPath(newPath);

            if (!string.Equals(
                    EnsureTrailingSlash(Path.GetDirectoryName(fullNewPath) ?? string.Empty),
                    EnsureTrailingSlash(parentDir),
                    StringComparison.OrdinalIgnoreCase))
            {
                return Result<FileSystemItem>.Failure("The provided name or path is invalid.", ResultErrorCodes.InvalidInput);
            }

            EnsureAuthorizedPath(fullNewPath);

            return await Task.Run(() =>
            {
                bool isSameNameCaseSensitive = string.Equals(trimmedFullPath, fullNewPath, StringComparison.Ordinal);
                bool isCaseOnlyRename = string.Equals(trimmedFullPath, fullNewPath, StringComparison.OrdinalIgnoreCase) && !isSameNameCaseSensitive;

                if (isSameNameCaseSensitive)
                {
                    return Result<FileSystemItem>.Failure($"An item with the name '{newName}' already exists.", ResultErrorCodes.Conflict);
                }

                if (!isCaseOnlyRename && (Directory.Exists(fullNewPath) || File.Exists(fullNewPath)))
                {
                    return Result<FileSystemItem>.Failure($"An item with the name '{newName}' already exists.", ResultErrorCodes.Conflict);
                }

                if (Directory.Exists(trimmedFullPath))
                {
                    if (isCaseOnlyRename)
                    {
                        var tempPath = Path.Combine(parentDir, $".__wfe_rename_{Guid.NewGuid():N}");
                        Directory.Move(trimmedFullPath, tempPath);
                        Directory.Move(tempPath, fullNewPath);
                    }
                    else
                    {
                        Directory.Move(trimmedFullPath, fullNewPath);
                    }

                    var dirInfo = new DirectoryInfo(fullNewPath);
                    var item = new FileSystemItem(
                        dirInfo.Name,
                        dirInfo.FullName,
                        FileSystemItemType.Folder,
                        0,
                        dirInfo.LastWriteTimeUtc,
                        (dirInfo.Attributes & FileAttributes.Hidden) == FileAttributes.Hidden
                    );
                    return Result<FileSystemItem>.Success(item);
                }
                else if (File.Exists(trimmedFullPath))
                {
                    if (isCaseOnlyRename)
                    {
                        var tempPath = Path.Combine(parentDir, $".__wfe_rename_{Guid.NewGuid():N}");
                        File.Move(trimmedFullPath, tempPath);
                        File.Move(tempPath, fullNewPath);
                    }
                    else
                    {
                        File.Move(trimmedFullPath, fullNewPath);
                    }

                    var fileInfo = new FileInfo(fullNewPath);
                    var isArchive = fileInfo.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase);
                    var item = new FileSystemItem(
                        fileInfo.Name,
                        fileInfo.FullName,
                        isArchive ? FileSystemItemType.Archive : FileSystemItemType.File,
                        fileInfo.Length,
                        fileInfo.LastWriteTimeUtc,
                        (fileInfo.Attributes & FileAttributes.Hidden) == FileAttributes.Hidden
                    );
                    return Result<FileSystemItem>.Success(item);
                }

                return Result<FileSystemItem>.Failure("Source item does not exist.", ResultErrorCodes.NotFound);
            }, cancellationToken);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied renaming {Path} to {NewName}.", path, newName);
            return Result<FileSystemItem>.Failure("Access denied. You do not have permission to rename this item.", ResultErrorCodes.Forbidden);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Invalid name renaming {Path} to {NewName}.", path, newName);
            return Result<FileSystemItem>.Failure("The provided name or path is invalid.", ResultErrorCodes.InvalidInput);
        }
        catch (PathTooLongException ex)
        {
            _logger.LogWarning(ex, "Path too long renaming {Path} to {NewName}.", path, newName);
            return Result<FileSystemItem>.Failure("The name or path is too long.", ResultErrorCodes.InvalidInput);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == ERROR_SHARING_VIOLATION || (ex.HResult & 0xFFFF) == ERROR_LOCK_VIOLATION)
        {
            _logger.LogWarning(ex, "File lock error renaming {Path} to {NewName}.", path, newName);
            return Result<FileSystemItem>.Failure("The item is currently locked or in use by another process.", ResultErrorCodes.Error);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "I/O error renaming {Path} to {NewName}.", path, newName);
            return Result<FileSystemItem>.Failure("An I/O error occurred while renaming the item.", ResultErrorCodes.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to rename {Path} to {NewName}.", path, newName);
            return Result<FileSystemItem>.Failure("An unexpected error occurred while renaming the item.", ResultErrorCodes.Error);
        }
    }

    public async Task<Result> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            EnsureAuthorizedPath(fullPath);

            return await Task.Run(() =>
            {
                if (Directory.Exists(fullPath))
                {
                    Directory.Delete(fullPath, recursive: true);
                    return Result.Success();
                }
                else if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                    return Result.Success();
                }

                return Result.Failure("Item does not exist.", ResultErrorCodes.NotFound);
            }, cancellationToken);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied deleting {Path}.", path);
            return Result.Failure("Access denied. You do not have permission to delete this item.", ResultErrorCodes.Forbidden);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Invalid path deleting {Path}.", path);
            return Result.Failure("The provided path is invalid.", ResultErrorCodes.InvalidInput);
        }
        catch (PathTooLongException ex)
        {
            _logger.LogWarning(ex, "Path too long deleting {Path}.", path);
            return Result.Failure("The path is too long.", ResultErrorCodes.InvalidInput);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == ERROR_SHARING_VIOLATION || (ex.HResult & 0xFFFF) == ERROR_LOCK_VIOLATION)
        {
            _logger.LogWarning(ex, "File lock error deleting {Path}.", path);
            return Result.Failure("The item is currently locked or in use by another process.", ResultErrorCodes.Error);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "I/O error deleting {Path}.", path);
            return Result.Failure("An I/O error occurred while deleting the item.", ResultErrorCodes.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete {Path}.", path);
            return Result.Failure("An unexpected error occurred while deleting the item.", ResultErrorCodes.Error);
        }
    }

    private Result ValidateTransferSources(
        IReadOnlyList<string> sources,
        string fullDestPath,
        ConflictResolution resolution,
        bool isMove,
        CancellationToken cancellationToken)
    {
        if (sources.Count == 0)
        {
            return Result.Failure("At least one source item is required.", ResultErrorCodes.InvalidInput);
        }

        if (!Directory.Exists(fullDestPath))
        {
            return Result.Failure("Destination directory does not exist.", ResultErrorCodes.NotFound);
        }

        var canonicalDestDir = ResolveFinalPath(fullDestPath, failClosed: true);
        var verb = isMove ? "move" : "copy";

        foreach (var path in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(path))
            {
                return Result.Failure("Source item path cannot be empty.", ResultErrorCodes.InvalidInput);
            }

            var fullSrcPath = Path.GetFullPath(path);
            EnsureAuthorizedPath(fullSrcPath);

            bool srcIsFile = File.Exists(fullSrcPath);
            bool srcIsDir = Directory.Exists(fullSrcPath);

            if (!srcIsFile && !srcIsDir)
            {
                return Result.Failure($"Source item does not exist: {Path.GetFileName(fullSrcPath)}", ResultErrorCodes.NotFound);
            }

            var canonicalSrc = ResolveFinalPath(fullSrcPath, failClosed: true);

            if (srcIsDir)
            {
                var srcWithSlash = EnsureTrailingSlash(canonicalSrc);
                var destWithSlash = EnsureTrailingSlash(canonicalDestDir);
                if (destWithSlash.StartsWith(srcWithSlash, StringComparison.OrdinalIgnoreCase))
                {
                    return Result.Failure($"Cannot {verb} a folder into itself or its descendant.", ResultErrorCodes.InvalidInput);
                }
            }

            var itemName = Path.GetFileName(fullSrcPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(itemName))
            {
                return Result.Failure($"Cannot {verb} a root drive directly.", ResultErrorCodes.InvalidInput);
            }

            var destItemPath = Path.Combine(fullDestPath, itemName);
            EnsureAuthorizedPath(destItemPath);

            var canonicalDestItem = ResolveFinalPath(destItemPath, failClosed: true);
            if (string.Equals(canonicalSrc, canonicalDestItem, StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure($"Cannot {verb} an item onto itself.", ResultErrorCodes.InvalidInput);
            }

            bool destIsFile = File.Exists(destItemPath);
            bool destIsDir = Directory.Exists(destItemPath);

            if (destIsFile || destIsDir)
            {
                if (resolution == ConflictResolution.None)
                {
                    return Result.Failure("Destination item already exists.", ResultErrorCodes.Conflict);
                }

                if (resolution != ConflictResolution.Skip)
                {
                    if (srcIsFile && destIsDir)
                    {
                        return Result.Failure($"Cannot overwrite directory '{itemName}' with a file.", ResultErrorCodes.Conflict);
                    }

                    if (srcIsDir && destIsFile)
                    {
                        return Result.Failure($"Cannot overwrite file '{itemName}' with a directory.", ResultErrorCodes.Conflict);
                    }
                }
            }
        }

        return Result.Success();
    }

    public async Task<Result> CopyAsync(
        IEnumerable<string> items,
        string destinationPath,
        ConflictResolution resolution = ConflictResolution.None,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var fullDestPath = Path.GetFullPath(destinationPath);
            EnsureAuthorizedPath(fullDestPath);
            var sources = items?.ToList() ?? [];

            var validationResult = await Task.Run(
                () => ValidateTransferSources(sources, fullDestPath, resolution, isMove: false, cancellationToken),
                cancellationToken);

            if (!validationResult.IsSuccess)
            {
                return validationResult;
            }

            var batchResult = Result.Success();

            foreach (var path in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullSrcPath = Path.GetFullPath(path);
                var itemName = Path.GetFileName(fullSrcPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var destItemPath = Path.Combine(fullDestPath, itemName);

                bool exists = File.Exists(destItemPath) || Directory.Exists(destItemPath);
                if (exists && resolution == ConflictResolution.Skip)
                {
                    continue;
                }

                if (File.Exists(fullSrcPath))
                {
                    await CopyFileAsync(fullSrcPath, destItemPath, resolution, cancellationToken);
                }
                else if (Directory.Exists(fullSrcPath))
                {
                    if (exists && resolution == ConflictResolution.Overwrite)
                    {
                        await Task.Run(() => Directory.Delete(destItemPath, recursive: true), cancellationToken);
                    }
                    await CopyDirectoryRecurseAsync(new DirectoryInfo(fullSrcPath), new DirectoryInfo(destItemPath), resolution, cancellationToken);
                }

                batchResult.SuccessfulCount++;
            }

            return batchResult;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied copying to {Dest}.", destinationPath);
            return Result.Failure("Access denied.", ResultErrorCodes.Forbidden);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == ERROR_SHARING_VIOLATION || (ex.HResult & 0xFFFF) == ERROR_LOCK_VIOLATION)
        {
            _logger.LogWarning(ex, "File lock error copying to {Dest}.", destinationPath);
            return Result.Failure("File lock error occurred.", ResultErrorCodes.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to copy items to {Dest}.", destinationPath);
            return Result.Failure("Failed to copy items due to an unexpected error.", ResultErrorCodes.Error);
        }
    }

    private static async Task CopyFileAsync(string sourceFile, string destFile, ConflictResolution resolution, CancellationToken cancellationToken)
    {
        if (File.Exists(destFile) && resolution == ConflictResolution.Skip)
        {
            return;
        }

        var fileMode = File.Exists(destFile) && (resolution == ConflictResolution.Overwrite || resolution == ConflictResolution.Merge)
            ? FileMode.Create
            : FileMode.CreateNew;

        await using var sourceStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destStream = new FileStream(destFile, fileMode, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
        await sourceStream.CopyToAsync(destStream, CopyBufferSize, cancellationToken);
    }

    private static async Task CopyDirectoryRecurseAsync(DirectoryInfo source, DirectoryInfo target, ConflictResolution resolution, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(target.FullName);

        foreach (var file in source.EnumerateFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await CopyFileAsync(file.FullName, Path.Combine(target.FullName, file.Name), resolution, cancellationToken);
        }

        foreach (var subDir in source.EnumerateDirectories())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetSubDir = new DirectoryInfo(Path.Combine(target.FullName, subDir.Name));
            if (targetSubDir.Exists && resolution == ConflictResolution.Skip)
            {
                continue;
            }

            if (targetSubDir.Exists && resolution == ConflictResolution.Overwrite)
            {
                await Task.Run(() => targetSubDir.Delete(recursive: true), cancellationToken);
            }

            await CopyDirectoryRecurseAsync(subDir, targetSubDir, resolution, cancellationToken);
        }
    }

    public async Task<Result> MoveAsync(
        IEnumerable<string> items,
        string destinationPath,
        ConflictResolution resolution = ConflictResolution.None,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var fullDestPath = Path.GetFullPath(destinationPath);
            EnsureAuthorizedPath(fullDestPath);
            var sources = items?.ToList() ?? [];

            var validationResult = await Task.Run(
                () => ValidateTransferSources(sources, fullDestPath, resolution, isMove: true, cancellationToken),
                cancellationToken);

            if (!validationResult.IsSuccess)
            {
                return validationResult;
            }

            var batchResult = Result.Success();

            foreach (var path in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullSrcPath = Path.GetFullPath(path);
                var itemName = Path.GetFileName(fullSrcPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var destItemPath = Path.Combine(fullDestPath, itemName);

                bool exists = File.Exists(destItemPath) || Directory.Exists(destItemPath);
                if (exists && resolution == ConflictResolution.Skip)
                {
                    continue;
                }

                if (File.Exists(fullSrcPath))
                {
                    await Task.Run(() =>
                    {
                        bool overwrite = exists && (resolution == ConflictResolution.Overwrite || resolution == ConflictResolution.Merge);
                        File.Move(fullSrcPath, destItemPath, overwrite);
                    }, cancellationToken);
                }
                else if (Directory.Exists(fullSrcPath))
                {
                    bool sameDrive = Path.GetPathRoot(fullSrcPath)?.Equals(Path.GetPathRoot(destItemPath), StringComparison.OrdinalIgnoreCase) == true;

                    if (exists && resolution == ConflictResolution.Overwrite)
                    {
                        await Task.Run(() => Directory.Delete(destItemPath, recursive: true), cancellationToken);
                        if (sameDrive)
                        {
                            await Task.Run(() => Directory.Move(fullSrcPath, destItemPath), cancellationToken);
                        }
                        else
                        {
                            await CopyDirectoryRecurseAsync(new DirectoryInfo(fullSrcPath), new DirectoryInfo(destItemPath), resolution, cancellationToken);
                            await Task.Run(() => Directory.Delete(fullSrcPath, recursive: true), cancellationToken);
                        }
                    }
                    else if (exists && resolution == ConflictResolution.Merge)
                    {
                        await CopyDirectoryRecurseAsync(new DirectoryInfo(fullSrcPath), new DirectoryInfo(destItemPath), resolution, cancellationToken);
                        await Task.Run(() => Directory.Delete(fullSrcPath, recursive: true), cancellationToken);
                    }
                    else
                    {
                        if (sameDrive)
                        {
                            await Task.Run(() => Directory.Move(fullSrcPath, destItemPath), cancellationToken);
                        }
                        else
                        {
                            await CopyDirectoryRecurseAsync(new DirectoryInfo(fullSrcPath), new DirectoryInfo(destItemPath), resolution, cancellationToken);
                            await Task.Run(() => Directory.Delete(fullSrcPath, recursive: true), cancellationToken);
                        }
                    }
                }

                batchResult.SuccessfulCount++;
            }

            return batchResult;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied moving to {Dest}.", destinationPath);
            return Result.Failure("Access denied.", ResultErrorCodes.Forbidden);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == ERROR_SHARING_VIOLATION || (ex.HResult & 0xFFFF) == ERROR_LOCK_VIOLATION)
        {
            _logger.LogWarning(ex, "File lock error moving to {Dest}.", destinationPath);
            return Result.Failure("File lock error occurred.", ResultErrorCodes.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move items to {Dest}.", destinationPath);
            return Result.Failure("Failed to move items due to an unexpected error.", ResultErrorCodes.Error);
        }
    }

    public Task<Result<Stream>> GetFileStreamAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            EnsureAuthorizedPath(fullPath);

            var fileInfo = new FileInfo(fullPath);
            if (!fileInfo.Exists)
            {
                return Task.FromResult(Result<Stream>.Failure("File not found.", ResultErrorCodes.NotFound));
            }

            // Open stream with FileShare.ReadWrite to allow reading even if another process is writing.
            Stream fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Task.FromResult(Result<Stream>.Success(fs));
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied reading file {Path}.", path);
            return Task.FromResult(Result<Stream>.Failure("Access denied to the requested file.", ResultErrorCodes.Forbidden));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading file {Path}.", path);
            return Task.FromResult(Result<Stream>.Failure("An error occurred while accessing the file.", ResultErrorCodes.Error));
        }
    }

    public Task<PagedResult<FileSystemItem>> SearchAsync(
        string path,
        string query,
        bool showHidden = false,
        bool recurse = true,
        int? skip = null,
        int? take = null,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        EnsureAuthorizedPath(fullPath);

        return Task.Run(() =>
        {
            var directoryInfo = new DirectoryInfo(fullPath);
            if (!directoryInfo.Exists)
            {
                throw new DirectoryNotFoundException($"Directory '{fullPath}' not found.");
            }

            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = recurse,
                    MatchType = MatchType.Simple,
                    MatchCasing = MatchCasing.CaseInsensitive
                };

                var matchedItems = new List<FileSystemItem>();

                // Single-pass traversal using literal "*" with per-entry cancellation checks
                // before filtering, so long searches cancel promptly even with zero matches.
                foreach (var entry in directoryInfo.EnumerateFileSystemInfos("*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var isHidden = (entry.Attributes & FileAttributes.Hidden) != 0;
                    if (!showHidden && isHidden)
                    {
                        continue;
                    }

                    if (!entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (entry is DirectoryInfo dir)
                    {
                        matchedItems.Add(new FileSystemItem(
                            dir.Name,
                            dir.FullName,
                            FileSystemItemType.Folder,
                            0,
                            dir.LastWriteTimeUtc,
                            isHidden));
                    }
                    else if (entry is FileInfo file)
                    {
                        var isArchive = file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase);
                        matchedItems.Add(new FileSystemItem(
                            file.Name,
                            file.FullName,
                            isArchive ? FileSystemItemType.Archive : FileSystemItemType.File,
                            file.Length,
                            file.LastWriteTimeUtc,
                            isHidden));
                    }
                }

                var sorted = matchedItems
                    .OrderBy(i => i.Type != FileSystemItemType.Folder)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                int total = sorted.Count;
                IEnumerable<FileSystemItem> paged = sorted.Skip(Math.Max(0, skip ?? 0));
                if (take.HasValue)
                {
                    paged = paged.Take(Math.Max(0, take.Value));
                }

                return new PagedResult<FileSystemItem>
                {
                    Items = paged.ToList(),
                    TotalCount = total
                };
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied when searching directory: {Path}", fullPath);
                throw;
            }
        }, cancellationToken);
    }

    public Task<FileProperties?> GetPropertiesAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var pathsList = paths?.ToList();
        if (pathsList == null || pathsList.Count == 0)
        {
            throw new ArgumentException("At least one path must be provided.", nameof(paths));
        }

        var fullPaths = pathsList.Select(Path.GetFullPath).ToList();
        foreach (var fp in fullPaths)
        {
            EnsureAuthorizedPath(fp);
        }

        return Task.Run<FileProperties?>(() =>
        {
            long size = 0;
            int fileCount = 0;
            int folderCount = 0;
            int existingCount = 0;

            bool? isHidden = null;
            bool? isReadOnly = null;
            bool? isSystem = null;
            bool? isArchiveProp = null;

            DateTimeOffset? created = null;
            DateTimeOffset? modified = null;
            DateTimeOffset? accessed = null;

            bool first = true;

            foreach (var fp in fullPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(fp))
                {
                    existingCount++;
                    var fileInfo = new FileInfo(fp);
                    size += fileInfo.Length;
                    fileCount++;

                    MergeAttributes(fileInfo.Attributes, fileInfo.CreationTimeUtc, fileInfo.LastWriteTimeUtc, fileInfo.LastAccessTimeUtc,
                        ref first, ref isHidden, ref isReadOnly, ref isSystem, ref isArchiveProp, ref created, ref modified, ref accessed);
                }
                else if (Directory.Exists(fp))
                {
                    existingCount++;
                    var dirInfo = new DirectoryInfo(fp);
                    folderCount++;

                    try
                    {
                        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                        foreach (var entry in dirInfo.EnumerateFileSystemInfos("*", options))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (entry is FileInfo nestedFile)
                            {
                                size += nestedFile.Length;
                                fileCount++;
                            }
                            else if (entry is DirectoryInfo)
                            {
                                folderCount++;
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Partial error calculating directory properties for {Path}.", fp);
                    }

                    MergeAttributes(dirInfo.Attributes, dirInfo.CreationTimeUtc, dirInfo.LastWriteTimeUtc, dirInfo.LastAccessTimeUtc,
                        ref first, ref isHidden, ref isReadOnly, ref isSystem, ref isArchiveProp, ref created, ref modified, ref accessed);
                }
            }

            if (existingCount == 0)
            {
                return null;
            }

            string name;
            string location;
            string type;

            if (fullPaths.Count == 1)
            {
                var fp = fullPaths[0];
                name = Path.GetFileName(fp);
                if (string.IsNullOrEmpty(name))
                {
                    name = fp;
                }
                location = Path.GetDirectoryName(fp) ?? fp;

                if (File.Exists(fp))
                {
                    var ext = Path.GetExtension(fp);
                    type = ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)
                        ? "Compressed (zipped) Folder"
                        : string.IsNullOrEmpty(ext) ? "File" : $"{ext.ToUpperInvariant()} File";
                }
                else
                {
                    type = "File Folder";
                }
            }
            else
            {
                name = $"{existingCount} Items Selected";
                location = Path.GetDirectoryName(fullPaths[0]) ?? string.Empty;
                type = "Multiple Types";
            }

            return new FileProperties(
                name,
                location,
                type,
                size,
                fileCount,
                folderCount,
                created,
                modified,
                accessed,
                isHidden,
                isReadOnly,
                isSystem,
                isArchiveProp
            );
        }, cancellationToken);
    }

    private static void MergeAttributes(
        FileAttributes attrs,
        DateTime createdUtc,
        DateTime modifiedUtc,
        DateTime accessedUtc,
        ref bool first,
        ref bool? isHidden,
        ref bool? isReadOnly,
        ref bool? isSystem,
        ref bool? isArchiveProp,
        ref DateTimeOffset? created,
        ref DateTimeOffset? modified,
        ref DateTimeOffset? accessed)
    {
        bool h = (attrs & FileAttributes.Hidden) == FileAttributes.Hidden;
        bool r = (attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly;
        bool s = (attrs & FileAttributes.System) == FileAttributes.System;
        bool a = (attrs & FileAttributes.Archive) == FileAttributes.Archive;

        if (first)
        {
            isHidden = h;
            isReadOnly = r;
            isSystem = s;
            isArchiveProp = a;
            created = createdUtc;
            modified = modifiedUtc;
            accessed = accessedUtc;
            first = false;
        }
        else
        {
            if (isHidden != h) isHidden = null;
            if (isReadOnly != r) isReadOnly = null;
            if (isSystem != s) isSystem = null;
            if (isArchiveProp != a) isArchiveProp = null;
            created = null;
            modified = null;
            accessed = null;
        }
    }
}
