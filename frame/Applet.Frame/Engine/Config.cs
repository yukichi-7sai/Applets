using System.Text.Json;
using System.Text.Json.Serialization;

namespace at365.Frame
{
    public enum StretchMode
    {
        Fill,    // 画面いっぱい（現在の動作）
        Fit,     // 黒帯ありで収まるように
        Stretch, // アスペクト比無視で引き伸ばし
        Center,   // 中央に等倍表示
        Tile,   // タイル表示 (TileCount枚数で画面を埋める)
    }

    public enum TileDirection { Auto, Rows, Columns }

    public class MonitorConfig
    {
        public string? Folder { get; set; }
        public List<string> Folders { get; set; } = new();
        public bool IncludeSubfolders { get; set; } = true;
        // The watcher and render worker share this generation for the lifetime of these settings.
        private long sourceRevision;
        internal long SourceRevision => Interlocked.Read(ref sourceRevision);
        internal void MarkSourcesChanged() => Interlocked.Increment(ref sourceRevision);

        public IEnumerable<string> SourceFolders() => Folders.Append(Folder ?? "")
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        public StretchMode? Mode { get; set; } = StretchMode.Fit;
        public int TileCount { get; set; } = 4;
        public TileDirection TileDirection { get; set; } = TileDirection.Auto;
        public float TileMargin { get; set; } = 10;
        public int PaddingLeft { get; set; } = 0;
        public int PaddingRight { get; set; } = 0;
        public int PaddingTop { get; set; } = 0;
        public int PaddingBottom { get; set; } = 0;
    }

    public class HistoryConfig
    {
        public int Limit { get; set; } = 30;
        public int ThumbnailWidth { get; set; } = 480;
        public int ThumbnailHeight { get; set; } = 360;
        public int MaxFileNameLength { get; set; } = 30;
    }

    public class Config
    {
        public int IntervalSeconds { get; set; } = 60;
        public HistoryConfig History { get; set; } = new HistoryConfig();
        public List<MonitorConfig> Monitors { get; set; } = new();

        internal static Config Parse(string text)
        {
            var options = new JsonSerializerOptions
            {
                AllowTrailingCommas = true,
                ReadCommentHandling = JsonCommentHandling.Skip
            };
            options.Converters.Add(new JsonStringEnumConverter());
            var config = JsonSerializer.Deserialize<Config>(text, options)
                ?? throw new InvalidDataException(AppletText.Text("native.settingsNull"));
            config.Validate();
            return config;
        }

        public void Validate(IEnumerable<Rectangle>? monitorBounds = null)
        {
            static void Range(int value, int minimum, int maximum, string name)
            {
                if (value < minimum || value > maximum)
                    throw new InvalidDataException(AppletText.Text("native.range", ("name", name), ("minimum", minimum), ("maximum", maximum)));
            }

            Range(IntervalSeconds, 1, int.MaxValue / 1000, nameof(IntervalSeconds));
            if (History == null || Monitors == null)
                throw new InvalidDataException(AppletText.Text("native.historyMonitorsNull"));
            if (Monitors.Count > 64) throw new InvalidDataException(AppletText.Text("native.monitorLimit"));
            Range(History.Limit, 0, 1000, "History.Limit");
            Range(History.ThumbnailWidth, 1, 2048, "History.ThumbnailWidth");
            Range(History.ThumbnailHeight, 1, 2048, "History.ThumbnailHeight");
            Range(History.MaxFileNameLength, 1, 1024, "History.MaxFileNameLength");

            var bounds = monitorBounds?.ToArray();
            for (int i = 0; i < Monitors.Count; i++)
            {
                var monitor = Monitors[i];
                if (monitor == null)
                    throw new InvalidDataException(AppletText.Text("native.monitorNull", ("index", i)));
                if (monitor.Folders == null || monitor.Folders.Count > 64 || monitor.Folders.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidDataException(AppletText.Text("native.invalidFolders", ("index", i)));
                _ = monitor.SourceFolders().ToArray();
                if (monitor.Mode is { } mode && !Enum.IsDefined(mode))
                    throw new InvalidDataException(AppletText.Text("native.invalidMode", ("index", i)));
                Range(monitor.TileCount, 1, 64, $"Monitors[{i}].TileCount");
                if (!Enum.IsDefined(monitor.TileDirection))
                    throw new InvalidDataException(AppletText.Text("native.invalidTileDirection", ("index", i)));
                if (!float.IsFinite(monitor.TileMargin) || monitor.TileMargin < 0 || monitor.TileMargin > 4096)
                    throw new InvalidDataException(AppletText.Text("native.invalidTileMargin", ("index", i)));
                Range(monitor.PaddingLeft, 0, 65535, $"Monitors[{i}].PaddingLeft");
                Range(monitor.PaddingRight, 0, 65535, $"Monitors[{i}].PaddingRight");
                Range(monitor.PaddingTop, 0, 65535, $"Monitors[{i}].PaddingTop");
                Range(monitor.PaddingBottom, 0, 65535, $"Monitors[{i}].PaddingBottom");
                if (bounds != null && i < bounds.Length &&
                    (monitor.PaddingLeft + monitor.PaddingRight >= bounds[i].Width ||
                     monitor.PaddingTop + monitor.PaddingBottom >= bounds[i].Height))
                    throw new InvalidDataException(AppletText.Text("native.invalidPadding", ("index", i)));
            }
        }

    }
}
