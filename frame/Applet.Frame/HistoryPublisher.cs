using System.Text.Json;
using AppDock.SDK;
using at365.Frame;

namespace Applets.Frame;

/// <summary>Publishes path metadata only. History pixels are owned by the local JavaScript page.</summary>
internal sealed class HistoryPublisher(Form dispatcher, IStorageService storage)
{
    internal const string PageId = "history";
    internal const string SnapshotKey = "history-snapshot";
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    // Fixed sequence ranges keep a new entry or eviction from reshuffling older blocks.
    private const int EntriesPerBlock = 64;
    private sealed record PublishedBlock(HistoryManager.Entry[] Entries, string[] Keys);
    private Dictionary<(int Monitor, long Range), PublishedBlock> publishedBlocks = [];
    private readonly Dictionary<string, string[]> generationKeys = [];
    private readonly HashSet<string> storedKeys = [];
    private string? publishedGeneration;
    private long publishedRevision = -1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task PublishAsync(CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        await gate.WaitAsync(linked.Token);
        try {
            var snapshot = await dispatcher.InvokeAsync(() => new {
                revision = HistoryManager.Instance.Revision,
                monitorCount = HistoryManager.Instance.MonitorCount,
                entries = HistoryManager.Instance.Snapshot()
            }, linked.Token);
            if (snapshot.revision == publishedRevision) { await ReleaseRetiredAsync(linked.Token); return; }
            var generation = Guid.NewGuid().ToString("N");
            var blocks = new Dictionary<(int Monitor, long Range), PublishedBlock>();
            var monitors = new List<object>();
            var entriesByMonitor = snapshot.entries.ToLookup(entry => entry.Monitor);
            for (var monitor = 0; monitor < snapshot.monitorCount; monitor++) {
                var entries = entriesByMonitor[monitor];
                var chunks = new List<string>();
                foreach (var group in entries.GroupBy(entry => entry.Sequence / EntriesPerBlock)) {
                    var blockId = (monitor, group.Key);
                    var blockEntries = group.ToArray();
                    if (!publishedBlocks.TryGetValue(blockId, out var block) || !block.Entries.SequenceEqual(blockEntries))
                        block = await WriteBlockAsync(blockEntries, linked.Token);
                    blocks.Add(blockId, block);
                    chunks.AddRange(block.Keys);
                }
                monitors.Add(new { count = entries.Count(), chunks });
            }
            // Keep a possibly committed index readable even if its acknowledgement is lost.
            generationKeys.Add(generation, blocks.Values.SelectMany(block => block.Keys).ToArray());
            await storage.SetAsync("history", new { schemaVersion = 1, revision = snapshot.revision, generation, monitors }, StorageScope.Memory, linked.Token);
            publishedBlocks = blocks;
            publishedGeneration = generation;
            publishedRevision = snapshot.revision;
            await ReleaseRetiredAsync(linked.Token);
        } finally { gate.Release(); }
    }
    public void Stop() => lifetime.Cancel();

    private async Task<PublishedBlock> WriteBlockAsync(HistoryManager.Entry[] entries, CancellationToken token)
    {
        var keys = new List<string>();
        var offset = 0;
        while (offset < entries.Length) {
            var paths = new List<string>();
            var bytes = 2;
            while (offset < entries.Length) {
                var path = entries[offset].Path;
                var length = JsonSerializer.SerializeToUtf8Bytes(path, Json).Length + 1;
                if (paths.Count > 0 && bytes + length > 240 * 1024) break;
                paths.Add(path);
                offset++;
                bytes += length;
            }
            var key = $"history-{Guid.NewGuid():N}";
            keys.Add(key);
            storedKeys.Add(key);
            await storage.SetAsync(key, paths, StorageScope.Memory, token);
        }
        return new(entries, keys.ToArray());
    }

    private async Task ReleaseRetiredAsync(CancellationToken token)
    {
        if (publishedGeneration is null ||
            (generationKeys.Count == 1 && storedKeys.Count == generationKeys[publishedGeneration].Length)) return;
        var pinned = new HashSet<string>(StringComparer.Ordinal) { publishedGeneration };
        var lease = await storage.GetAsync<JsonElement?>(SnapshotKey, StorageScope.Memory, token);
        if (lease is { ValueKind: JsonValueKind.Object } value
            && value.TryGetProperty("generations", out var generations)
            && generations.ValueKind == JsonValueKind.Array) {
            foreach (var generation in generations.EnumerateArray())
                if (generation.ValueKind == JsonValueKind.String
                    && Guid.TryParseExact(generation.GetString(), "N", out var id))
                    pinned.Add(id.ToString("N"));
        }
        foreach (var generation in generationKeys.Keys.Where(generation => !pinned.Contains(generation)).ToArray())
            generationKeys.Remove(generation);
        var liveKeys = generationKeys.Values.SelectMany(keys => keys).ToHashSet(StringComparer.Ordinal);
        foreach (var key in storedKeys.Except(liveKeys).ToArray()) {
            await storage.SetAsync<object?>(key, null, StorageScope.Memory, token);
            storedKeys.Remove(key);
        }
    }
}
