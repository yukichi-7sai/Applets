namespace at365.Frame;

public sealed class FolderWatcher : IDisposable
{
    private readonly Dictionary<string, FileSystemWatcher?> _watchers;
    private readonly ILookup<string, MonitorConfig> _monitorsByFolder;
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action _onChanged;
    private readonly object _gate = new();
    private bool _disposed;

    public FolderWatcher(IEnumerable<string?> folders, Action onChanged)
        : this([new MonitorConfig { Folders = folders.OfType<string>().ToList() }], onChanged) { }

    internal FolderWatcher(IEnumerable<MonitorConfig> monitors, Action onChanged)
    {
        _onChanged = onChanged;
        _monitorsByFolder = (from monitor in monitors from folder in monitor.SourceFolders() select (folder, monitor))
            .ToLookup(source => source.folder, source => source.monitor, StringComparer.OrdinalIgnoreCase);
        _watchers = _monitorsByFolder.ToDictionary(group => group.Key, _ => (FileSystemWatcher?)null, StringComparer.OrdinalIgnoreCase);
        Refresh();
    }

    public void Refresh()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var folder in _watchers.Keys.ToArray())
            {
                var watcher = _watchers[folder];
                if (watcher != null && !_failed.Contains(folder) && Directory.Exists(folder)) continue;
                watcher?.Dispose();
                _watchers[folder] = null;
                _failed.Remove(folder);
                if (watcher != null) NotifyMonitors(folder);
                if (!Directory.Exists(folder))
                {
                    AppLog.Error(AppletText.Text("native.watchReconnect", ("path", folder)),
                        new DirectoryNotFoundException(AppletText.Text("native.watchUnavailable")));
                    continue;
                }
                try
                {
                    watcher = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = _monitorsByFolder[folder].Any(monitor => monitor.IncludeSubfolders),
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                            NotifyFilters.LastWrite | NotifyFilters.Size
                    };
                    watcher.Changed += OnChanged;
                    watcher.Created += OnChanged;
                    watcher.Deleted += OnChanged;
                    watcher.Renamed += OnChanged;
                    watcher.Error += (_, e) => MarkFailed(folder, e.GetException());
                    _watchers[folder] = watcher;
                    watcher.EnableRaisingEvents = true;
                    NotifyMonitors(folder);
                }
                catch (Exception ex)
                {
                    watcher?.Dispose();
                    _watchers[folder] = null;
                    AppLog.Error(AppletText.Text("native.watchFolder", ("path", folder)), ex);
                }
            }
        }
    }

    internal void MarkFailed(string folder, Exception error)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _failed.Add(folder);
            AppLog.Error(AppletText.Text("native.watchReconnect", ("path", folder)), error);
            NotifyMonitors(folder);
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        var watcher = (FileSystemWatcher)sender;
        var directImage = IsDirectImage(e.Name) || e is RenamedEventArgs rename && IsDirectImage(rename.OldName);
        // A write inside a subfolder can also change the directory entry in its parent.
        if (directImage && e.Name != null && e.ChangeType != WatcherChangeTypes.Deleted &&
            _monitorsByFolder[watcher.Path].Any(monitor => !monitor.IncludeSubfolders) && Directory.Exists(e.FullPath))
            directImage = false;
        lock (_gate)
        {
            if (_disposed || _watchers[watcher.Path] != watcher) return;
            NotifyMonitors(watcher.Path, recursiveOnly: !directImage);
        }
    }

    private static bool IsDirectImage(string? name) =>
        name != null && Path.GetFileName(name) == name && ImageCatalog.IsImagePath(name);

    private void NotifyMonitors(string folder, bool recursiveOnly = false)
    {
        var changed = false;
        foreach (var monitor in _monitorsByFolder[folder])
        {
            if (recursiveOnly && !monitor.IncludeSubfolders) continue;
            monitor.MarkSourcesChanged();
            changed = true;
        }
        if (changed) _onChanged();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var watcher in _watchers.Values) watcher?.Dispose();
            _watchers.Clear();
            _failed.Clear();
        }
    }
}
