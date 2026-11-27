using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;
using WebFileExplorer.Server.Configuration;
using WebFileExplorer.Server.Services;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Server.Controllers;

[ApiController]
[Route("api/fileexplorer")]
public class FileExplorerController : ControllerBase
{
    private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();

    private readonly IFileSystemProvider _provider;
    private readonly IArchiveService _archiveService;
    private readonly IRecycleBinService _recycleBinService;
    private readonly ILogger<FileExplorerController> _logger;
    private readonly ExplorerOptions _options;

    public FileExplorerController(
        IFileSystemProvider provider,
        IArchiveService archiveService,
        IRecycleBinService recycleBinService,
        ILogger<FileExplorerController> logger,
        IOptions<ExplorerOptions>? options = null)
    {
        _provider = provider;
        _archiveService = archiveService;
        _recycleBinService = recycleBinService;
        _logger = logger;
        _options = options?.Value ?? new ExplorerOptions();
    }

    [HttpPost("properties")]
    public async Task<ActionResult<Result<FileProperties>>> GetAggregateProperties([FromBody] string[] paths, CancellationToken cancellationToken = default)
    {
        if (paths == null || paths.Length == 0)
        {
            return BadRequest(Result<FileProperties>.Failure("Paths are required.", ResultErrorCodes.InvalidInput));
        }

        try
        {
            var item = await _provider.GetPropertiesAsync(paths, cancellationToken);
            if (item == null)
            {
                return NotFound(Result<FileProperties>.Failure("File or folder not found.", ResultErrorCodes.NotFound));
            }
            return Ok(Result<FileProperties>.Success(item));
        }
        catch (UnauthorizedAccessException)
        {
            return StatusCode(403, Result<FileProperties>.Failure("Access denied.", ResultErrorCodes.Forbidden));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting aggregate properties for paths.");
            return StatusCode(500, Result<FileProperties>.Failure("An unexpected error occurred.", ResultErrorCodes.Error));
        }
    }

    [HttpGet("properties")]
    public async Task<ActionResult<Result<FileProperties>>> GetProperties([FromQuery] string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return BadRequest(Result<FileProperties>.Failure("Path is required.", ResultErrorCodes.InvalidInput));
        }

        try
        {
            var item = await _provider.GetPropertiesAsync([path], cancellationToken);
            if (item == null)
            {
                return NotFound(Result<FileProperties>.Failure("File or folder not found.", ResultErrorCodes.NotFound));
            }
            return Ok(Result<FileProperties>.Success(item));
        }
        catch (UnauthorizedAccessException)
        {
            return StatusCode(403, Result<FileProperties>.Failure("Access denied.", ResultErrorCodes.Forbidden));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting properties for {Path}", path);
            return StatusCode(500, Result<FileProperties>.Failure("An unexpected error occurred.", ResultErrorCodes.Error));
        }
    }

    [HttpGet("roots")]
    public async Task<ActionResult<IEnumerable<DriveItem>>> GetAuthorizedRoots(CancellationToken cancellationToken)
    {
        var roots = await _provider.GetAuthorizedRootsAsync(cancellationToken);
        return Ok(roots);
    }

    [HttpGet("list")]
    public async Task<ActionResult<PagedResult<FileSystemItem>>> ListDirectories(
        [FromQuery] string path,
        [FromQuery] bool showHidden = false,
        [FromQuery] int? skip = null,
        [FromQuery] int? take = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return BadRequest("Path is required.");
        }

        try
        {
            var items = await _provider.ListDirectoriesAsync(path, showHidden, skip, take, cancellationToken);
            return Ok(items);
        }
        catch (UnauthorizedAccessException)
        {
            return StatusCode(403, "Access to the requested path is denied.");
        }
        catch (DirectoryNotFoundException)
        {
            return NotFound("The specified directory does not exist.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing directories for path: {Path}", path);
            return StatusCode(500, "An unexpected error occurred.");
        }
    }

    [HttpPost("create-folder")]
    public async Task<ActionResult<Result<FileSystemItem>>> CreateFolder(
        [FromQuery] string parentPath,
        [FromQuery] string folderName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(parentPath) || string.IsNullOrWhiteSpace(folderName))
        {
            return BadRequest(Result<FileSystemItem>.Failure("Parent path and folder name are required.", ResultErrorCodes.InvalidInput));
        }

        var result = await _provider.CreateFolderAsync(parentPath, folderName, cancellationToken);
        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.Forbidden => StatusCode(403, result),
                ResultErrorCodes.Conflict => Conflict(result),
                _ => BadRequest(result)
            };
        }

        return Ok(result);
    }

    [HttpPut("rename")]
    public async Task<ActionResult<Result<FileSystemItem>>> Rename(
        [FromQuery] string path,
        [FromQuery] string newName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(newName))
        {
            return BadRequest(Result<FileSystemItem>.Failure("Path and new name are required.", ResultErrorCodes.InvalidInput));
        }

        var result = await _provider.RenameAsync(path, newName, cancellationToken);
        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.Forbidden => StatusCode(403, result),
                ResultErrorCodes.Conflict => Conflict(result),
                ResultErrorCodes.NotFound => NotFound(result),
                _ => BadRequest(result)
            };
        }

        return Ok(result);
    }

    [HttpDelete("delete")]
    public async Task<ActionResult<Result>> Delete(
        [FromQuery] string path,
        [FromQuery] bool permanent = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return BadRequest(Result.Failure("Path is required.", ResultErrorCodes.InvalidInput));
        }

        if (permanent)
        {
            var result = await _provider.DeleteAsync(path, cancellationToken);
            if (!result.IsSuccess)
            {
                return result.ErrorCode switch
                {
                    ResultErrorCodes.Forbidden => StatusCode(403, result),
                    ResultErrorCodes.NotFound => NotFound(result),
                    _ => BadRequest(result)
                };
            }
            return Ok(result);
        }

        if (!await _provider.IsAuthorizedPathAsync(path, cancellationToken))
        {
            return StatusCode(403, Result.Failure("Access denied. Path is outside authorized roots.", ResultErrorCodes.Forbidden));
        }

        if (!_recycleBinService.IsSupported)
        {
            return StatusCode(501, Result.Failure("Recycle Bin is unsupported or unavailable on this system."));
        }

        var success = await Task.Run(() => _recycleBinService.MoveToRecycleBin(path), cancellationToken);
        if (!success)
        {
            return BadRequest(Result.Failure("Failed to move item to recycle bin."));
        }

        return Ok(Result.Success());
    }

    [HttpGet("recyclebin/status")]
    public ActionResult<Result<bool>> GetRecycleBinStatus()
    {
        return Ok(Result<bool>.Success(_recycleBinService.IsSupported));
    }

    [HttpGet("recyclebin/capabilities")]
    public ActionResult<RecycleBinCapabilities> GetRecycleBinCapabilities()
    {
        return Ok(new RecycleBinCapabilities(_recycleBinService.IsSupported, _options.AllowEmptyRecycleBin));
    }

    [HttpGet("recyclebin")]
    public async Task<ActionResult<IEnumerable<RecycleBinItem>>> GetRecycleBin(CancellationToken cancellationToken = default)
    {
        if (!_recycleBinService.IsSupported)
        {
            return StatusCode(501, "Recycle Bin is unsupported or unavailable on this system.");
        }

        var allItems = await Task.Run(() => _recycleBinService.GetDeletedItems().ToList(), cancellationToken);
        var authorizedItems = new List<RecycleBinItem>(allItems.Count);

        foreach (var item in allItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsRecycleBinItemAuthorizedAsync(item, cancellationToken))
            {
                authorizedItems.Add(item);
            }
        }

        return Ok(authorizedItems);
    }

    [HttpPost("recyclebin/restore")]
    public async Task<ActionResult<Result>> RestoreRecycleBinItem([FromQuery] string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return BadRequest(Result.Failure("Recycle Bin item id is required.", ResultErrorCodes.InvalidInput));
        }

        if (!_recycleBinService.IsSupported)
        {
            return StatusCode(501, Result.Failure("Recycle Bin is unsupported or unavailable on this system."));
        }

        var item = await FindRecycleBinItemAsync(id, cancellationToken);
        if (item == null)
        {
            return NotFound(Result.Failure("Recycle Bin item not found.", ResultErrorCodes.NotFound));
        }

        if (!await IsRecycleBinItemAuthorizedAsync(item, cancellationToken))
        {
            return StatusCode(403, Result.Failure("Access denied. Recycle Bin item is outside authorized roots.", ResultErrorCodes.Forbidden));
        }

        var success = await Task.Run(() => _recycleBinService.RestoreItem(id), cancellationToken);
        if (success)
        {
            return Ok(Result.Success());
        }

        return BadRequest(Result.Failure("Failed to restore item."));
    }

    [HttpPost("recyclebin/empty")]
    public async Task<ActionResult<Result>> EmptyRecycleBin(CancellationToken cancellationToken = default)
    {
        if (!_recycleBinService.IsSupported)
        {
            return StatusCode(501, Result.Failure("Recycle Bin is unsupported or unavailable on this system."));
        }

        if (!_options.AllowEmptyRecycleBin)
        {
            return StatusCode(403, Result.Failure("Emptying the Recycle Bin is disabled by server configuration.", ResultErrorCodes.Forbidden));
        }

        var success = await Task.Run(() => _recycleBinService.EmptyBin(), cancellationToken);
        if (success)
        {
            return Ok(Result.Success());
        }

        return BadRequest(Result.Failure("Failed to empty recycle bin."));
    }

    [HttpPost("recyclebin/delete")]
    public async Task<ActionResult<Result>> DeleteRecycleBinItem([FromQuery] string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return BadRequest(Result.Failure("Recycle Bin item id is required.", ResultErrorCodes.InvalidInput));
        }

        if (!_recycleBinService.IsSupported)
        {
            return StatusCode(501, Result.Failure("Recycle Bin is unsupported or unavailable on this system."));
        }

        var item = await FindRecycleBinItemAsync(id, cancellationToken);
        if (item == null)
        {
            return NotFound(Result.Failure("Recycle Bin item not found.", ResultErrorCodes.NotFound));
        }

        if (!await IsRecycleBinItemAuthorizedAsync(item, cancellationToken))
        {
            return StatusCode(403, Result.Failure("Access denied. Recycle Bin item is outside authorized roots.", ResultErrorCodes.Forbidden));
        }

        var success = await Task.Run(() => _recycleBinService.DeleteItem(id), cancellationToken);
        if (success)
        {
            return Ok(Result.Success());
        }

        return BadRequest(Result.Failure("Failed to delete recycle bin item."));
    }

    private async Task<RecycleBinItem?> FindRecycleBinItemAsync(string id, CancellationToken cancellationToken)
    {
        var items = await Task.Run(() => _recycleBinService.GetDeletedItems().ToList(), cancellationToken);
        return items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<bool> IsRecycleBinItemAuthorizedAsync(RecycleBinItem item, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.OriginalPath))
        {
            return false;
        }

        return await _provider.IsAuthorizedPathAsync(item.OriginalPath, cancellationToken);
    }

    [HttpPost("copy")]
    public async Task<ActionResult<Result>> Copy([FromBody] ClipboardOperationRequest? request, CancellationToken cancellationToken)
    {
        if (request == null || request.Items == null || !request.Items.Any() || string.IsNullOrWhiteSpace(request.DestinationPath))
        {
            return BadRequest(Result.Failure("Source items and destination path are required.", ResultErrorCodes.InvalidInput));
        }

        var result = await _provider.CopyAsync(request.Items, request.DestinationPath, request.Resolution, cancellationToken);
        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.Forbidden => StatusCode(403, result),
                ResultErrorCodes.Conflict => Conflict(result),
                _ => BadRequest(result)
            };
        }

        return Ok(result);
    }

    [HttpPost("move")]
    public async Task<ActionResult<Result>> Move([FromBody] ClipboardOperationRequest? request, CancellationToken cancellationToken)
    {
        if (request == null || request.Items == null || !request.Items.Any() || string.IsNullOrWhiteSpace(request.DestinationPath))
        {
            return BadRequest(Result.Failure("Source items and destination path are required.", ResultErrorCodes.InvalidInput));
        }

        var result = await _provider.MoveAsync(request.Items, request.DestinationPath, request.Resolution, cancellationToken);
        if (!result.IsSuccess)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.Forbidden => StatusCode(403, result),
                ResultErrorCodes.Conflict => Conflict(result),
                _ => BadRequest(result)
            };
        }

        return Ok(result);
    }

    [HttpGet("download")]
    public async Task<IActionResult> Download([FromQuery] string path, [FromQuery] bool inline = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return BadRequest("Path is required.");
        }

        var result = await _provider.GetFileStreamAsync(path, cancellationToken);
        if (!result.IsSuccess || result.Value == null)
        {
            return result.ErrorCode switch
            {
                ResultErrorCodes.Forbidden => StatusCode(403, result.ErrorMessage ?? "Access denied."),
                ResultErrorCodes.Error => StatusCode(500, result.ErrorMessage ?? "An error occurred while accessing the file."),
                _ => NotFound(result.ErrorMessage ?? "File not found.")
            };
        }

        var stream = result.Value;
        var fileName = Path.GetFileName(path);

        if (!ContentTypeProvider.TryGetContentType(fileName, out var contentType))
        {
            contentType = "application/octet-stream";
        }

        if (Response != null)
        {
            Response.Headers["X-Content-Type-Options"] = "nosniff";
        }

        // Strict allow-list for inline responses to prevent XSS / script execution.
        if (inline)
        {
            var isSafeInlineImage = contentType is
                "image/jpeg" or
                "image/png" or
                "image/gif" or
                "image/webp" or
                "image/bmp";

            if (!isSafeInlineImage)
            {
                contentType = "text/plain";
            }

            return File(stream, contentType, enableRangeProcessing: true);
        }

        return File(stream, contentType, fileName, enableRangeProcessing: true);
    }

    [HttpGet("search")]
    public async Task<ActionResult<PagedResult<FileSystemItem>>> Search(
        [FromQuery] string path,
        [FromQuery] string q,
        [FromQuery] bool showHidden = false,
        [FromQuery] bool recurse = true,
        [FromQuery] int? skip = null,
        [FromQuery] int? take = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return BadRequest("Path is required.");
        }

        if (string.IsNullOrWhiteSpace(q))
        {
            return BadRequest("Search query is required.");
        }

        try
        {
            var items = await _provider.SearchAsync(path, q, showHidden, recurse, skip, take, cancellationToken);
            return Ok(items);
        }
        catch (UnauthorizedAccessException)
        {
            return StatusCode(403, "Access to the requested path is denied.");
        }
        catch (DirectoryNotFoundException)
        {
            return NotFound("The specified directory does not exist.");
        }
        catch (OperationCanceledException)
        {
            return StatusCode(499, "Search operation was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching directories for path: {Path} and query: {Query}", path, q);
            return StatusCode(500, "An unexpected error occurred.");
        }
    }

    [HttpPost("compress")]
    public async Task<ActionResult<Result>> Compress([FromBody] CompressRequest? request, CancellationToken cancellationToken = default)
    {
        if (request?.SourcePaths == null || !request.SourcePaths.Any() || string.IsNullOrWhiteSpace(request.DestinationZipPath))
        {
            return BadRequest(Result.Failure("Source paths and destination zip path are required.", ResultErrorCodes.InvalidInput));
        }

        try
        {
            if (!await _provider.IsAuthorizedPathAsync(request.DestinationZipPath, cancellationToken))
            {
                return StatusCode(403, Result.Failure("Destination path is not authorized.", ResultErrorCodes.Forbidden));
            }

            foreach (var sp in request.SourcePaths)
            {
                if (!await _provider.IsAuthorizedPathAsync(sp, cancellationToken))
                {
                    return StatusCode(403, Result.Failure($"Source path '{sp}' is not authorized.", ResultErrorCodes.Forbidden));
                }
            }

            await _archiveService.CreateZipAsync(request.SourcePaths, request.DestinationZipPath, cancellationToken);
            return Ok(Result.Success());
        }
        catch (ArchiveConflictException ex)
        {
            return Conflict(Result.Failure(ex.Message, ResultErrorCodes.Conflict));
        }
        catch (OperationCanceledException)
        {
            return StatusCode(499, Result.Failure("Compression was cancelled."));
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "I/O error compressing files.");
            return BadRequest(Result.Failure(ex.Message, ResultErrorCodes.Error));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error compressing files.");
            return StatusCode(500, Result.Failure("Failed to compress files.", ResultErrorCodes.Error));
        }
    }

    [HttpPost("extract")]
    public async Task<ActionResult<Result>> Extract([FromBody] ExtractRequest? request, CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.ZipPath) || string.IsNullOrWhiteSpace(request.DestinationFolderPath))
        {
            return BadRequest(Result.Failure("Zip path and destination folder path are required.", ResultErrorCodes.InvalidInput));
        }

        try
        {
            if (!await _provider.IsAuthorizedPathAsync(request.ZipPath, cancellationToken))
            {
                return StatusCode(403, Result.Failure("Zip path is not authorized.", ResultErrorCodes.Forbidden));
            }

            if (!await _provider.IsAuthorizedPathAsync(request.DestinationFolderPath, cancellationToken))
            {
                return StatusCode(403, Result.Failure("Destination folder path is not authorized.", ResultErrorCodes.Forbidden));
            }

            await _archiveService.ExtractZipAsync(request.ZipPath, request.DestinationFolderPath, request.Resolution, cancellationToken);
            return Ok(Result.Success());
        }
        catch (ArchiveConflictException ex)
        {
            return Conflict(Result.Failure(ex.Message, ResultErrorCodes.Conflict));
        }
        catch (FileNotFoundException)
        {
            return NotFound(Result.Failure("ZIP file not found.", ResultErrorCodes.NotFound));
        }
        catch (OperationCanceledException)
        {
            return StatusCode(499, Result.Failure("Extraction was cancelled."));
        }
        catch (InvalidDataException ex)
        {
            _logger.LogWarning(ex, "Invalid ZIP file format.");
            return BadRequest(Result.Failure("The specified file is not a valid ZIP archive.", ResultErrorCodes.InvalidInput));
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "ZIP extraction rejected due to safety limits.");
            return BadRequest(Result.Failure(ex.Message, ResultErrorCodes.InvalidInput));
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "I/O error extracting zip file.");
            return BadRequest(Result.Failure(ex.Message, ResultErrorCodes.Error));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error extracting zip file.");
            return StatusCode(500, Result.Failure("Failed to extract zip file.", ResultErrorCodes.Error));
        }
    }
}
