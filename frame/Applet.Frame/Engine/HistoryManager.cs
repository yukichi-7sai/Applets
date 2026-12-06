namespace at365.Frame;

public sealed class HistoryManager
{
    public static HistoryManager Instance { get; } = new();
    private sealed class MonitorHistory
    {
        public LinkedList<Entry> Entries { get; } = new();
        public long NextSequence { get; set; }
    }
    private MonitorHistory[] history = [];
    private Config? config;
    internal long Revision { get; private set; }
    private HistoryManager() { }
    public void SetConfig(Config value) {
        config = value;
        Revision++;
        foreach (var monitor in history)
            while (monitor.Entries.Count > value.History.Limit) monitor.Entries.RemoveLast();
    }
    public void EnsureInitialized(Screen[] screens) {
        EnsureMonitorCount(screens.Length);
    }
    internal int MonitorCount => history.Length;
    internal void EnsureMonitorCount(int count) {
        if (history.Length == count) return;
        var next = new MonitorHistory[count];
        for (int i = 0; i < next.Length; i++) next[i] = i < history.Length ? history[i] : new();
        history = next;
        Revision++;
    }
    public void Push(int monitor, string path, int limit) {
        if (monitor < 0 || monitor >= history.Length || limit == 0) return;
        var state = history[monitor];
        var list = state.Entries;
        list.AddFirst(new Entry(monitor, path, state.NextSequence++));
        Revision++;
        while (list.Count > Math.Min(limit, config?.History.Limit ?? limit)) list.RemoveLast();
    }
    internal sealed record Entry(int Monitor, string Path, long Sequence);
    internal void Remove(string path) {
        foreach (var monitor in history) for (var node = monitor.Entries.First; node is not null;) {
            var next = node.Next;
            if (string.Equals(node.Value.Path, path, StringComparison.OrdinalIgnoreCase)) { monitor.Entries.Remove(node); Revision++; }
            node = next;
        }
    }
    internal Entry[] Snapshot() => history.SelectMany(monitor => monitor.Entries).ToArray();
}
