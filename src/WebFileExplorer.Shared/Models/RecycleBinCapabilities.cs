namespace WebFileExplorer.Shared.Models;

public record RecycleBinCapabilities(
    bool IsSupported,
    bool AllowEmptyRecycleBin
);
