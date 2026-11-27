namespace WebFileExplorer.Server.Configuration;

public class ExplorerOptions
{
    public const string SectionName = "Explorer";

    public string[] AuthorizedRoots { get; set; } = [];

    /// <summary>
    /// Controls whether the destructive Empty Recycle Bin endpoint is enabled.
    /// Disabled by default because emptying the Windows Recycle Bin is global across drives.
    /// </summary>
    public bool AllowEmptyRecycleBin { get; set; } = false;

    /// <summary>
    /// Maximum total uncompressed bytes permitted during ZIP extraction to mitigate Zip-Bomb attacks.
    /// Defaults to 2 GiB.
    /// </summary>
    public long MaxExtractSizeBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Maximum number of entries permitted during ZIP extraction to mitigate Zip-Bomb attacks.
    /// Defaults to 10,000 entries.
    /// </summary>
    public int MaxExtractEntries { get; set; } = 10_000;
}
