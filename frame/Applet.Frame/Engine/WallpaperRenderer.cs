using System.Drawing.Imaging;
using Image = System.Drawing.Image;

namespace at365.Frame
{
    public sealed class WallpaperRenderer
    {
        public static WallpaperRenderer Instance => _lazy.Value;
        private static readonly Lazy<WallpaperRenderer> _lazy = new(() => new WallpaperRenderer());

        private Config _config = new(); // Initialize to avoid null reference

        internal WallpaperRenderer() { }
        internal CancellationToken Cancellation { get; set; }

        public void SetConfig(Config config)
        {
            _config = config ?? new Config();
        }

        /// <summary>
        /// Loads an image from the specified path without locking the file.
        /// </summary>
        public static Image? LoadImageWithoutLock(string path)
        {
            return ImageLoader.Load(path);
        }

        /// <summary>
        /// Composes the wallpaper for a specific monitor.
        /// </summary>
        public void ComposeMonitor(
            int monitorIndex,
            string? monitorImage,
            Graphics gMain,
            Rectangle virtualBounds,
            Rectangle[] screens,
            Queue<string> queue,
            Action<int, string> pushHistory)
        {
            var plan = PrepareMonitor(monitorIndex, monitorImage, virtualBounds, screens, queue, null).GetAwaiter().GetResult();
            DrawMonitor(plan, gMain, path => pushHistory(monitorIndex, path));
        }

        internal sealed record MonitorPlan(Rectangle Rect, MonitorConfig Config, string? Primary, List<TileImage>? Tiles);

        internal async Task<MonitorPlan> PrepareMonitor(int monitorIndex, string? primary, Rectangle bounds,
            Rectangle[] screens, Queue<string> queue, AppDock.SDK.ICacheService? cache)
        {
            Cancellation.ThrowIfCancellationRequested();
            var config = GetMonitorConfig(monitorIndex);
            if (monitorIndex < 0 || monitorIndex >= screens.Length || (config.Mode != StretchMode.Tile && primary != null && !File.Exists(primary)))
                return new(Rectangle.Empty, config, primary, null);
            var rect = CalculateDrawRectangle(screens[monitorIndex], bounds, config);
            List<TileImage>? tiles = null;
            if (rect.Width > 0 && rect.Height > 0 && config.Mode == StretchMode.Tile)
                tiles = await TileDimensions.ReadAsync(CollectImagePaths(primary, queue, config.TileCount), cache, Cancellation).ConfigureAwait(false);
            return new(rect, config, primary, tiles);
        }

        internal void DrawMonitor(MonitorPlan plan, Graphics graphics, Action<string> pushHistory)
        {
            var rect = plan.Rect;
            if (rect.Width <= 0 || rect.Height <= 0) return;
            var state = graphics.Save();
            try {
                graphics.SetClip(rect, System.Drawing.Drawing2D.CombineMode.Intersect);
                if (plan.Tiles is { Count: > 0 } tiles) {
                    var history = new List<string>();
                    var changed = new Dictionary<string, TileImage>(StringComparer.Ordinal);
                    var shuffleSeed = Random.Shared.Next();
                    DrawTile(graphics, plan, tiles, history, changed, shuffleSeed);
                    if (changed.Count > 0) {
                        // Only the completed pass contributes pixels and history for this monitor.
                        graphics.FillRectangle(Brushes.Black, rect);
                        history.Clear();
                        var corrected = tiles.Select(tile => changed.GetValueOrDefault(tile.Path, tile)).ToArray();
                        DrawTile(graphics, plan, corrected, history, changed, shuffleSeed);
                    }
                    foreach (var file in history) pushHistory(file);
                } else if (plan.Config.Mode != StretchMode.Tile) {
                    HandleSingleImageMode(plan.Primary, graphics, rect, plan.Config.Mode ?? StretchMode.Fit, pushHistory);
                }
            } finally { graphics.Restore(state); }
        }

        private MonitorConfig GetMonitorConfig(int monitorIndex)
        {
            return (monitorIndex >= 0 && monitorIndex < _config.Monitors.Count)
                ? _config.Monitors[monitorIndex]
                : new MonitorConfig();
        }

        private static Rectangle CalculateDrawRectangle(Rectangle bounds, Rectangle virtualBounds, MonitorConfig config)
        {
            return new Rectangle(
                bounds.Left - virtualBounds.Left + config.PaddingLeft,
                bounds.Top - virtualBounds.Top + config.PaddingTop,
                bounds.Width - config.PaddingLeft - config.PaddingRight,
                bounds.Height - config.PaddingTop - config.PaddingBottom
            );
        }



        private static List<string> CollectImagePaths(string? primaryImage, Queue<string> queue, int tileCount)
        {
            var paths = new List<string>();
            if (primaryImage != null && File.Exists(primaryImage))
            {
                paths.Add(primaryImage);
            }

            while (paths.Count < tileCount && queue.Count > 0)
            {
                var next = queue.Dequeue();
                if (next != null && File.Exists(next))
                {
                    paths.Add(next);
                }
            }

            return paths;
        }


        private void HandleSingleImageMode(
            string? monitorImage,
            Graphics gMain,
            Rectangle drawRect,
            StretchMode mode,
            Action<string> pushHistory)
        {
            if (monitorImage == null) return;

            using var img = ImageLoader.Load(monitorImage, mode == StretchMode.Fit ? drawRect.Size : null);
            if (img == null) return;

            DrawImageWithMode(gMain, img, drawRect, mode);
            pushHistory(monitorImage);
        }

        /// <summary>
        /// Draws an image with the specified stretch mode.
        /// </summary>
        public void DrawImageWithMode(Graphics g, Image img, Rectangle drawRect, StretchMode mode)
        {
            if (drawRect.Width <= 0 || drawRect.Height <= 0) return;
            var state = g.Save();
            try
            {
                g.SetClip(drawRect, System.Drawing.Drawing2D.CombineMode.Intersect);
                switch (mode)
                {
                    case StretchMode.Fill:
                        DrawScaledImage(g, img, drawRect, Math.Max);
                        break;
                    case StretchMode.Fit:
                        DrawScaledImage(g, img, drawRect, Math.Min);
                        break;
                    case StretchMode.Stretch:
                        g.DrawImage(img, drawRect);
                        break;
                    case StretchMode.Center:
                        DrawCenteredImage(g, img, drawRect);
                        break;
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private static void DrawScaledImage(Graphics g, Image img, Rectangle drawRect, Func<float, float, float> scaleFunc)
        {
            float scale = scaleFunc((float)drawRect.Width / img.Width, (float)drawRect.Height / img.Height);
            int w = (int)(img.Width * scale);
            int h = (int)(img.Height * scale);
            int x = drawRect.Left + (drawRect.Width - w) / 2;
            int y = drawRect.Top + (drawRect.Height - h) / 2;
            g.DrawImage(img, new Rectangle(x, y, w, h));
        }

        private static void DrawCenteredImage(Graphics g, Image img, Rectangle drawRect)
        {
            int x = drawRect.Left + (drawRect.Width - img.Width) / 2;
            int y = drawRect.Top + (drawRect.Height - img.Height) / 2;
            g.DrawImage(img, new Rectangle(x, y, img.Width, img.Height));
        }

        private void DrawTile(Graphics graphics, MonitorPlan plan, IReadOnlyList<TileImage> images,
            List<string> history, Dictionary<string, TileImage> changed, int shuffleSeed)
        {
            var placements = TileLayout.Arrange(images, plan.Rect, plan.Config.TileDirection, plan.Config.TileMargin, shuffleSeed);
            foreach (var (tile, target) in placements)
            {
                Cancellation.ThrowIfCancellationRequested();
                if (target.IsEmpty) continue;
                TileDimensions.Pixels.Add(1);
                using var image = ImageLoader.Load(tile.Path, target.Size, tile.Revision != null, out var actual, out var revision);
                if (image == null) continue;
                if (actual.Width != tile.Width || actual.Height != tile.Height || tile.Revision != revision)
                {
                    changed[tile.Path] = new(tile.Path, actual.Width, actual.Height, revision);
                    continue;
                }
                graphics.DrawImage(image, target);
                history.Add(tile.Path);
            }
        }
    }
}
