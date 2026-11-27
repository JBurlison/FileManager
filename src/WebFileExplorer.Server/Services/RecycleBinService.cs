using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging.Abstractions;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using WebFileExplorer.Shared.Models;

namespace WebFileExplorer.Server.Services;

public interface IRecycleBinService
{
    bool IsSupported { get; }
    IEnumerable<RecycleBinItem> GetDeletedItems();
    bool RestoreItem(string id);
    bool DeleteItem(string id);
    bool EmptyBin();
    bool MoveToRecycleBin(string path);
}

public interface IWindowsShellService : IRecycleBinService
{
}

public class RecycleBinService : IRecycleBinService
{
    private readonly IWindowsShellService _shellService;

    public RecycleBinService(IWindowsShellService shellService)
    {
        _shellService = shellService;
    }

    public bool IsSupported => _shellService.IsSupported;
    public IEnumerable<RecycleBinItem> GetDeletedItems() => _shellService.GetDeletedItems();
    public bool RestoreItem(string id) => _shellService.RestoreItem(id);
    public bool DeleteItem(string id) => _shellService.DeleteItem(id);
    public bool EmptyBin() => _shellService.EmptyBin();
    public bool MoveToRecycleBin(string path) => _shellService.MoveToRecycleBin(path);
}

public class WindowsShellService : IWindowsShellService
{
    private const int SsfBitBucket = 10;
    private const uint FoDelete = 3;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoErrorUi = 0x0400;
    private const uint SherbNoConfirmation = 1;
    private const uint SherbNoProgressUi = 2;
    private const uint SherbNoSound = 4;

    private readonly ILogger<WindowsShellService> _logger;

    public WindowsShellService()
        : this(NullLogger<WindowsShellService>.Instance)
    {
    }

    public WindowsShellService(ILogger<WindowsShellService> logger)
    {
        _logger = logger;
    }

    public bool IsSupported
    {
        get
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600))
            {
                return false;
            }

            try
            {
                return Type.GetTypeFromProgID("Shell.Application") != null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to probe Shell.Application COM availability.");
                return false;
            }
        }
    }

    public IEnumerable<RecycleBinItem> GetDeletedItems()
    {
        var results = new List<RecycleBinItem>();
        if (!OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600))
        {
            return results;
        }

        object? shellObj = null;
        object? folderObj = null;
        object? itemsObj = null;

        try
        {
            Type? shellAppType = Type.GetTypeFromProgID("Shell.Application");
            if (shellAppType == null)
            {
                return results;
            }

            shellObj = Activator.CreateInstance(shellAppType);
            if (shellObj == null)
            {
                return results;
            }

            dynamic shell = shellObj;
            folderObj = shell.NameSpace(SsfBitBucket);
            if (folderObj == null)
            {
                return results;
            }

            dynamic folder = folderObj;
            itemsObj = folder.Items();
            if (itemsObj == null)
            {
                return results;
            }

            foreach (dynamic item in (dynamic)itemsObj)
            {
                try
                {
                    string name = item.Name ?? string.Empty;
                    string id = item.Path ?? string.Empty;
                    string orig = folder.GetDetailsOf(item, 1) ?? string.Empty;
                    string? dateStr = folder.GetDetailsOf(item, 2);

                    long size = 0;
                    try
                    {
                        size = (long)item.Size;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Could not read size for recycle bin item {ItemName}.", name);
                    }

                    DateTimeOffset delDate = DateTimeOffset.Now;
                    if (!string.IsNullOrEmpty(dateStr) && DateTimeOffset.TryParse(dateStr, out var parsedDate))
                    {
                        delDate = parsedDate;
                    }

                    results.Add(new RecycleBinItem(name, orig, delDate, id, size));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Skipping unreadable Recycle Bin item.");
                }
                finally
                {
                    ReleaseComObjectSafe(item);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enumerate Recycle Bin items.");
        }
        finally
        {
            ReleaseComObjectSafe(itemsObj);
            ReleaseComObjectSafe(folderObj);
            ReleaseComObjectSafe(shellObj);
        }

        return results;
    }

    public bool RestoreItem(string id)
    {
        return InvokeItemVerb(id, "Restore");
    }

    public bool DeleteItem(string id)
    {
        return InvokeItemVerb(id, "Delete");
    }

    private bool InvokeItemVerb(string id, string targetVerb)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600) || string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        object? shellObj = null;
        object? folderObj = null;
        object? itemsObj = null;

        try
        {
            Type? shellAppType = Type.GetTypeFromProgID("Shell.Application");
            if (shellAppType == null)
            {
                return false;
            }

            shellObj = Activator.CreateInstance(shellAppType);
            if (shellObj == null)
            {
                return false;
            }

            dynamic shell = shellObj;
            folderObj = shell.NameSpace(SsfBitBucket);
            if (folderObj == null)
            {
                return false;
            }

            dynamic folder = folderObj;
            itemsObj = folder.Items();
            if (itemsObj == null)
            {
                return false;
            }

            foreach (dynamic item in (dynamic)itemsObj)
            {
                try
                {
                    string itemPath = item.Path ?? string.Empty;
                    if (!string.Equals(itemPath, id, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    object? verbsObj = item.Verbs();
                    try
                    {
                        if (verbsObj == null)
                        {
                            return false;
                        }

                        foreach (dynamic verb in (dynamic)verbsObj)
                        {
                            try
                            {
                                string verbName = (verb.Name ?? string.Empty).Replace("&", string.Empty);
                                if (verbName.Equals(targetVerb, StringComparison.OrdinalIgnoreCase))
                                {
                                    verb.DoIt();
                                    return true;
                                }
                            }
                            finally
                            {
                                ReleaseComObjectSafe(verb);
                            }
                        }
                    }
                    finally
                    {
                        ReleaseComObjectSafe(verbsObj);
                    }

                    _logger.LogWarning("Recycle Bin verb {Verb} was not found for item {Id}.", targetVerb, id);
                    return false;
                }
                finally
                {
                    ReleaseComObjectSafe(item);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to invoke Recycle Bin verb {Verb} for item {Id}.", targetVerb, id);
        }
        finally
        {
            ReleaseComObjectSafe(itemsObj);
            ReleaseComObjectSafe(folderObj);
            ReleaseComObjectSafe(shellObj);
        }

        return false;
    }

    public bool EmptyBin()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600))
        {
            return false;
        }

        return EmptyBinWindows();
    }

    [SupportedOSPlatform("windows5.1.2600")]
    private bool EmptyBinWindows()
    {
        try
        {
            uint flags = SherbNoConfirmation | SherbNoProgressUi | SherbNoSound;
            int res = PInvoke.SHEmptyRecycleBin(new HWND(IntPtr.Zero), (string?)null, flags);
            if (res != 0)
            {
                _logger.LogWarning("SHEmptyRecycleBin returned HRESULT {HResult}.", res);
            }
            return res == 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to empty Recycle Bin.");
            return false;
        }
    }

    public bool MoveToRecycleBin(string path)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600) || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return MoveToRecycleBinWindows(path);
    }

    [SupportedOSPlatform("windows5.1.2600")]
    private bool MoveToRecycleBinWindows(string path)
    {
        try
        {
            if (path.Contains('\0') || (!File.Exists(path) && !Directory.Exists(path)))
            {
                return false;
            }

            var fo = new SHFILEOPSTRUCTW
            {
                wFunc = FoDelete,
                fFlags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi)
            };

            unsafe
            {
                fixed (char* pFrom = path + '\0' + '\0')
                {
                    fo.pFrom = (PCZZWSTR)pFrom;
                    int result = PInvoke.SHFileOperation(ref fo);
                    if (result != 0)
                    {
                        _logger.LogWarning("SHFileOperation failed for {Path} with code {Code}.", path, result);
                    }
                    return result == 0;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move {Path} to Recycle Bin.", path);
            return false;
        }
    }

    private static void ReleaseComObjectSafe(object? comObject)
    {
        if (comObject != null && OperatingSystem.IsWindows() && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.ReleaseComObject(comObject);
            }
            catch
            {
                // Ignore COM cleanup errors.
            }
        }
    }
}
