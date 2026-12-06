namespace at365.Frame;

internal static class ImageCatalog
{
    internal static bool IsImagePath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp";

    public static List<string> Scan(string root, bool includeSubfolders,
        Func<string, IEnumerable<string>>? files = null,
        Func<string, IEnumerable<string>>? directories = null,
        CancellationToken cancellation = default, HashSet<string>? visitedDirectories = null)
    {
        files ??= path => Directory.EnumerateFiles(path);
        directories ??= path => Directory.EnumerateDirectories(path, "*", new EnumerationOptions
        {
            RecurseSubdirectories = false, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        });
        var result = new List<string>();
        visitedDirectories ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!visitedDirectories.Add(Path.GetFullPath(directory))) continue;
            try
            {
                foreach (var file in files(directory))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (IsImagePath(file))
                        result.Add(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppLog.Error(AppletText.Text("native.listImages", ("path", directory)), ex); }
            if (!includeSubfolders) continue;
            try
            {
                foreach (var child in directories(directory))
                {
                    cancellation.ThrowIfCancellationRequested();
                    pending.Push(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppLog.Error(AppletText.Text("native.listSubfolders", ("path", directory)), ex); }
        }
        return result;
    }
}
