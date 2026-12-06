namespace at365.Frame;

public sealed class WallpaperController : IDisposable
{
    public static WallpaperController Instance { get; } = new();
    private Config config = new();
    private long revision, queueRevision = -1;
    private readonly QueueManager queues = new(); // Only accessed by the worker.
    private LatestWorker<RenderRequest, RenderedFrame>? worker;
    private DesktopPresenter? presenter;
    internal AppDock.SDK.ICacheService? Cache { get; set; }
    private WallpaperController() { }

    public string DisplayState => presenter?.State ?? AppletText.Text("native.preparingDisplay");
    public event Action? StateChanged;
    internal sealed record RenderRequest(Config Config, Rectangle[] Bounds, long Revision);

    internal void Attach(DispatcherForm form, IDesktopHost? desktopHost)
    {
        void Post(Action action)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            try { form.BeginInvoke(action); }
            catch (InvalidOperationException) when (form.IsDisposed || !form.IsHandleCreated) { }
        }
        presenter = new DesktopPresenter(desktopHost ?? new DesktopHost(Post), DesktopPresenter.ScheduleOnUi,
            error => AppLog.Error(AppletText.Text("native.connectDesktop"), error));
        worker = new LatestWorker<RenderRequest, RenderedFrame>(Build, Post, Publish);
        presenter.StateChanged += () => StateChanged?.Invoke();
        presenter.ConnectionChanged += () => {
            worker.Invalidate();
            if (presenter.CanRender && !presenter.HasImage) UpdateWallpaper(true);
        };
        form.OnDesktopChanged = presenter.DesktopChanged;
    }

    public void Initialize(Config value) { config = value; Invalidate(); }
    public void Invalidate() { revision++; worker?.Invalidate(); }

    public void ResumePresentation()
    {
        if (presenter == null) return;
        var reusedConnection = presenter.Resume(StableScreensProvider.Screens.Select(s => s.Bounds).ToArray());
        // ConnectionChanged requests the first frame on a new, empty connection.
        // A reused connection also needs a replacement if its first render was invalidated.
        if (reusedConnection || presenter.HasImage) UpdateWallpaper(true);
    }

    public void PausePresentation() { Invalidate(); presenter?.Pause(); }
    public void CheckDesktop() => presenter?.CheckHealth();

    public void UpdateWallpaper(bool replace = false)
    {
        if (presenter?.CanRender != true) return;
        var bounds = StableScreensProvider.Screens.Select(s => s.Bounds).ToArray();
        worker?.Request(new RenderRequest(config, bounds, revision), replace);
    }

    public void Next()
    {
        if (presenter == null) return;
        var connected = presenter.CanRender;
        presenter.RetryNow();
        if (connected || presenter.HasImage) UpdateWallpaper(true);
    }

    private Task<RenderedFrame> Build(RenderRequest request, CancellationToken token)
    {
        queues.Cancellation = token;
        if (queueRevision != request.Revision)
        {
            queues.SetConfig(request.Config);
            queues.ReplaceQueues(QueueManager.Prepare(request.Config, request.Bounds.Length, token));
            queueRevision = request.Revision;
        }
        return RenderAsync(request, queues, Cache, token);
    }

    internal static RenderedFrame Render(RenderRequest request, QueueManager queues, CancellationToken token)
        => RenderAsync(request, queues, null, token).GetAwaiter().GetResult();

    internal static async Task<RenderedFrame> RenderAsync(RenderRequest request, QueueManager queues, AppDock.SDK.ICacheService? cache, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.Bounds.Length == 0) throw new InvalidOperationException(AppletText.Text("native.noMonitors"));
        var bounds = request.Bounds.Aggregate(Rectangle.Union);
        _ = checked((long)bounds.Width * bounds.Height * 4);
        var renderer = new WallpaperRenderer { Cancellation = token };
        renderer.SetConfig(request.Config);
        var monitors = new List<WallpaperRenderer.MonitorPlan>();
        for (int i = 0; i < request.Bounds.Length; i++) {
            token.ThrowIfCancellationRequested();
            monitors.Add(await renderer.PrepareMonitor(i, queues.GetNextImage(i), bounds, request.Bounds, queues.GetQueue(i), cache).ConfigureAwait(false));
        }
        token.ThrowIfCancellationRequested();
        var bitmap = new Bitmap(bounds.Width, bounds.Height);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.Black);
            // All file metadata and host requests are complete before opening Graphics.
            var history = new List<(int, string)>();
            for (int i = 0; i < request.Bounds.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                renderer.DrawMonitor(monitors[i], graphics, path => history.Add((i, path)));
            }
            token.ThrowIfCancellationRequested();
            return new RenderedFrame(bitmap, bounds, request.Bounds, history, request.Config.History.Limit);
        }
        catch { bitmap.Dispose(); throw; }
    }

    private void Publish(RenderedFrame result)
    {
        if (presenter?.Present(result) != true) return;
        foreach (var item in result.History)
            HistoryManager.Instance.Push(item.Monitor, item.Path, result.HistoryLimit);
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        worker?.Dispose();
        presenter?.Dispose(); presenter = null;
        worker = null;
        Cache = null;
    }
}
