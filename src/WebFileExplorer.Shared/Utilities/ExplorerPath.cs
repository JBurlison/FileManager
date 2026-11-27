namespace WebFileExplorer.Shared.Utilities;

/// <summary>
/// Cross-platform path helpers that work consistently across Windows servers and Blazor WebAssembly clients.
/// </summary>
public static class ExplorerPath
{
    public static string GetFileName(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        var trimmed = path.TrimEnd('/', '\\');
        if (trimmed.Length == 0)
        {
            return path;
        }

        int lastSlash = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return lastSlash >= 0 ? trimmed.Substring(lastSlash + 1) : trimmed;
    }

    public static string GetDirectoryName(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var normalized = path.TrimEnd('/', '\\');
        int lastSlash = Math.Max(normalized.LastIndexOf('/'), normalized.LastIndexOf('\\'));
        if (lastSlash < 0)
        {
            return string.Empty;
        }

        if (lastSlash == 0)
        {
            return normalized.Length > 1 && normalized[0] == '/' ? "/" : string.Empty;
        }

        if (lastSlash == 2 && normalized.Length >= 3 && normalized[1] == ':')
        {
            return normalized.Substring(0, 3);
        }

        return normalized.Substring(0, lastSlash);
    }

    public static string Combine(string path1, string path2)
    {
        if (string.IsNullOrEmpty(path1))
        {
            return path2;
        }

        if (string.IsNullOrEmpty(path2))
        {
            return path1;
        }

        var p1 = path1.TrimEnd('/', '\\');
        var p2 = path2.TrimStart('/', '\\');
        char sep = (path1.Contains('\\') || (p1.Length == 2 && p1[1] == ':')) ? '\\' : '/';
        return p1 + sep + p2;
    }

    public static string GetFileNameWithoutExtension(string path)
    {
        var fileName = GetFileName(path);
        int lastDot = fileName.LastIndexOf('.');
        return lastDot > 0 ? fileName.Substring(0, lastDot) : fileName;
    }

    public static string GetExtension(string path)
    {
        var fileName = GetFileName(path);
        int lastDot = fileName.LastIndexOf('.');
        return lastDot >= 0 ? fileName.Substring(lastDot) : string.Empty;
    }
}
