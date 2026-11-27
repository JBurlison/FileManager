using System.IO.Compression;
using Microsoft.Extensions.Options;
using WebFileExplorer.Server.Configuration;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Server.Services;

public sealed class ArchiveConflictException : IOException
{
    public ArchiveConflictException(string message) : base(message) { }
}

public interface IArchiveService
{
    Task CreateZipAsync(IEnumerable<string> sourcePaths, string destinationZipPath, CancellationToken cancellationToken = default);
    Task ExtractZipAsync(string zipPath, string destinationFolderPath, ConflictResolution resolution, CancellationToken cancellationToken = default);
}

public class ArchiveService : IArchiveService
{
    private const int BufferSize = 81_920;

    private readonly ExplorerOptions _options;

    public ArchiveService()
        : this(Options.Create(new ExplorerOptions()))
    {
    }

    public ArchiveService(IOptions<ExplorerOptions> options)
    {
        _options = options.Value;
    }

    public async Task CreateZipAsync(IEnumerable<string> sourcePaths, string destinationZipPath, CancellationToken cancellationToken = default)
    {
        var fullDestZipPath = Path.GetFullPath(destinationZipPath);
        if (File.Exists(fullDestZipPath))
        {
            throw new ArchiveConflictException($"Target file '{Path.GetFileName(fullDestZipPath)}' already exists.");
        }

        var usedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool createdFile = false;

        try
        {
            await using var fs = new FileStream(
                fullDestZipPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous);
            createdFile = true;

            using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
            foreach (var path in sourcePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullSourcePath = Path.GetFullPath(path);

                if (string.Equals(fullSourcePath, fullDestZipPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(fullSourcePath))
                {
                    var entryName = MakeUniqueEntryName(Path.GetFileName(fullSourcePath), usedEntries);
                    await AddFileToArchiveAsync(archive, fullSourcePath, entryName, cancellationToken);
                }
                else if (Directory.Exists(fullSourcePath))
                {
                    var dirInfo = new DirectoryInfo(fullSourcePath);
                    var dirEntryPrefix = MakeUniqueEntryName(dirInfo.Name, usedEntries);
                    await AddDirectoryToArchiveAsync(archive, dirInfo, dirEntryPrefix, fullDestZipPath, cancellationToken);
                }
            }
        }
        catch
        {
            if (createdFile)
            {
                try
                {
                    if (File.Exists(fullDestZipPath))
                    {
                        File.Delete(fullDestZipPath);
                    }
                }
                catch
                {
                    // Best-effort cleanup of partial archive.
                }
            }

            throw;
        }
    }

    private static string MakeUniqueEntryName(string baseName, HashSet<string> usedEntries)
    {
        if (usedEntries.Add(baseName))
        {
            return baseName;
        }

        var ext = Path.GetExtension(baseName);
        var stem = string.IsNullOrEmpty(ext) ? baseName : baseName.Substring(0, baseName.Length - ext.Length);
        int counter = 2;
        while (true)
        {
            var candidate = $"{stem} ({counter}){ext}";
            if (usedEntries.Add(candidate))
            {
                return candidate;
            }
            counter++;
        }
    }

    private static async Task AddFileToArchiveAsync(ZipArchive archive, string filePath, string entryName, CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(entryName);
        await using var entryStream = entry.Open();
        await using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await fileStream.CopyToAsync(entryStream, BufferSize, cancellationToken);
    }

    private static async Task AddDirectoryToArchiveAsync(
        ZipArchive archive,
        DirectoryInfo dirInfo,
        string entryNamePrefix,
        string fullDestZipPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        bool hasChildEntries = false;

        foreach (var file in dirInfo.EnumerateFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(file.FullName, fullDestZipPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            hasChildEntries = true;
            await AddFileToArchiveAsync(archive, file.FullName, $"{entryNamePrefix}/{file.Name}", cancellationToken);
        }

        foreach (var subDir in dirInfo.EnumerateDirectories())
        {
            hasChildEntries = true;
            await AddDirectoryToArchiveAsync(archive, subDir, $"{entryNamePrefix}/{subDir.Name}", fullDestZipPath, cancellationToken);
        }

        if (!hasChildEntries)
        {
            archive.CreateEntry($"{entryNamePrefix}/");
        }
    }

    public async Task ExtractZipAsync(string zipPath, string destinationFolderPath, ConflictResolution resolution, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException($"ZIP file '{zipPath}' not found.");
        }

        var fullDestinationFolder = Path.GetFullPath(destinationFolderPath);
        var destinationFolderWithSlash = fullDestinationFolder.EndsWith(Path.DirectorySeparatorChar)
            ? fullDestinationFolder
            : fullDestinationFolder + Path.DirectorySeparatorChar;

        long maxTotalBytes = _options.MaxExtractSizeBytes > 0 ? _options.MaxExtractSizeBytes : long.MaxValue;
        int maxEntries = _options.MaxExtractEntries > 0 ? _options.MaxExtractEntries : int.MaxValue;

        await using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read);

        if (archive.Entries.Count > maxEntries)
        {
            throw new InvalidOperationException($"Archive exceeds the maximum permitted entry count ({maxEntries}).");
        }

        // Phase 1: Validate every entry for Zip-Slip and pre-flight conflicts BEFORE touching disk.
        var validatedEntries = new List<(ZipArchiveEntry Entry, string DestinationPath)>(archive.Entries.Count);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string destinationPath;
            try
            {
                destinationPath = Path.GetFullPath(Path.Combine(fullDestinationFolder, entry.FullName));
            }
            catch (PathTooLongException ex)
            {
                throw new IOException($"Path is too long to extract: {entry.FullName}", ex);
            }

            if (!destinationPath.StartsWith(destinationFolderWithSlash, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(destinationPath, fullDestinationFolder, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Extraction path is outside the destination folder.");
            }

            if (resolution == ConflictResolution.None && !string.IsNullOrEmpty(entry.Name) && File.Exists(destinationPath))
            {
                throw new ArchiveConflictException("One or more files already exist in the destination.");
            }

            validatedEntries.Add((entry, destinationPath));
        }

        if (!Directory.Exists(fullDestinationFolder))
        {
            Directory.CreateDirectory(fullDestinationFolder);
        }

        // Phase 2: Extract validated entries while enforcing real decompressed byte limits.
        long totalExtractedBytes = 0;
        var buffer = new byte[BufferSize];

        foreach (var (entry, destinationPath) in validatedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destinationPath);
                    continue;
                }

                var parentDir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                bool fileExists = File.Exists(destinationPath);
                if (fileExists && resolution == ConflictResolution.Skip)
                {
                    continue;
                }

                if (fileExists && resolution != ConflictResolution.Overwrite && resolution != ConflictResolution.Merge)
                {
                    throw new ArchiveConflictException("Destination item already exists.");
                }

                try
                {
                    var fileMode = fileExists ? FileMode.Create : FileMode.CreateNew;
                    await using var entryStream = entry.Open();
                    await using var fileStream = new FileStream(destinationPath, fileMode, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);

                    int read;
                    while ((read = await entryStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
                    {
                        totalExtractedBytes += read;
                        if (totalExtractedBytes > maxTotalBytes)
                        {
                            throw new InvalidOperationException($"Extracted archive size exceeds the maximum permitted limit ({maxTotalBytes:N0} bytes).");
                        }

                        await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                }
                catch (IOException) when (resolution == ConflictResolution.Skip && File.Exists(destinationPath))
                {
                    // Skip on conflict race condition.
                }
            }
            catch (PathTooLongException ex)
            {
                throw new IOException($"Path is too long to extract: {entry.FullName}", ex);
            }
        }
    }
}
