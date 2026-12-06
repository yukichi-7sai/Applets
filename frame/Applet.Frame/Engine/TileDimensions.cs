using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppDock.SDK;

namespace at365.Frame;

internal sealed record TileImage(string Path, int Width, int Height, string? Revision = null);
internal static class TileDimensions
{
    private const string Collection = "tile-dimensions";
    internal static readonly System.Diagnostics.Metrics.Meter Meter = new("AppDock.WallpaperSlideshow.Tiles");
    internal static readonly System.Diagnostics.Metrics.Counter<long> Attributes = Meter.CreateCounter<long>("attributes");
    internal static readonly System.Diagnostics.Metrics.Counter<long> Headers = Meter.CreateCounter<long>("dimension-reads");
    internal static readonly System.Diagnostics.Metrics.Counter<long> Pixels = Meter.CreateCounter<long>("pixel-reads");
    private sealed record Candidate(string Path, CacheKey? Identity);
    internal static async Task<List<TileImage>> ReadAsync(List<string> paths, ICacheService? cache, CancellationToken token)
    {
        var candidates = new List<Candidate>();
        foreach (var path in paths.Distinct(StringComparer.Ordinal)) {
            token.ThrowIfCancellationRequested();
            var stamp = cache == null ? null : TileFileStamp.Inspect(path);
            var key = stamp == null ? null : new CacheKey(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path))), stamp);
            candidates.Add(new(path, key));
        }
        var keys = candidates.Where(c => c.Identity != null).Select(c => c.Identity!).ToArray();
        IReadOnlyList<CacheLookup> hits = [];
        if (keys.Length > 0) {
            try {
                var results = (await cache!.GetManyAsync(new(Collection, 1, keys), token).ConfigureAwait(false)).Items;
                if (results.Count == keys.Length) hits = results;
            } catch (Exception) when (!token.IsCancellationRequested) { /* Optional host service. */ }
        }
        var dimensions = new Dictionary<string, TileImage>(StringComparer.Ordinal);
        var writes = new List<CacheWrite>();
        int index = 0;
        foreach (var candidate in candidates) {
            token.ThrowIfCancellationRequested();
            var id = candidate.Identity;
            CacheLookup? lookup = id == null || hits.Count == 0 ? null : hits[index++];
            if (lookup?.Hit == true && lookup.Value.ValueKind == JsonValueKind.Object &&
                Positive(lookup.Value, "width", out var w) && Positive(lookup.Value, "height", out var h)) {
                dimensions[candidate.Path] = new(candidate.Path, w, h, id!.Revision);
                continue;
            }
            var expected = lookup?.Ticket != null ? id?.Revision : null;
            Headers.Add(1);
            var size = ImageLoader.ReadSize(candidate.Path, token, expected, out var stable);
            if (!size.HasValue) continue;
            dimensions[candidate.Path] = new(candidate.Path, size.Value.Width, size.Value.Height, stable ? expected : null);
            if (stable && id != null && lookup?.Ticket is string ticket) {
                var value = JsonSerializer.SerializeToElement(new { width = size.Value.Width, height = size.Value.Height });
                writes.Add(new(id.Key, ticket, value, id.Revision));
            }
        }
        token.ThrowIfCancellationRequested();
        if (writes.Count != 0) {
            try { await cache!.SetManyAsync(new(Collection, 1, writes), token).ConfigureAwait(false); }
            catch (Exception) when (!token.IsCancellationRequested) { /* The dimensions are still usable. */ }
        }
        token.ThrowIfCancellationRequested();
        return paths.Where(dimensions.ContainsKey).Select(path => dimensions[path]).ToList();
    }
    private static bool Positive(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetInt32(out value) && value > 0;
    }
}
