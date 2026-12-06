namespace at365.Frame;

internal interface IDesktopHost
{
    IDesktopConnection Connect(Rectangle[] monitors, Action disconnected);
}

internal interface IDesktopConnection : IDisposable
{
    bool IsAlive { get; }
    void Show(Bitmap image, Rectangle bounds);
}

// All methods, scheduled actions and events run on the owning UI thread.
internal sealed class DesktopPresenter(IDesktopHost host,
    Func<int, Action, IDisposable> schedule, Action<Exception> report) : IDisposable
{
    private static readonly int[] RetryDelays = [1000, 2000, 5000, 10000, 30000];
    private IDesktopConnection? connection;
    private IDisposable? retry;
    private Bitmap? image;
    private Rectangle imageBounds;
    private Rectangle[] monitors = [];
    private bool paused = true, disposed;
    private int generation, attempts;
    public bool CanRender => !paused && !disposed && connection != null;
    public bool HasImage => image != null;
    private string state = "native.stopped";
    public string State => AppletText.Text(state);
    public event Action? StateChanged;
    public event Action? ConnectionChanged;

    // Returns true when the existing connection can be reused for these monitors.
    public bool Resume(Rectangle[] bounds)
    {
        if (disposed) return false;
        if (!monitors.SequenceEqual(bounds))
        {
            Disconnect();
            image?.Dispose(); image = null;
            monitors = (Rectangle[])bounds.Clone();
        }
        paused = false;
        if (connection != null) return true;
        RetryNow();
        return false;
    }

    public void RetryNow()
    {
        if (paused || disposed || connection != null) return;
        retry?.Dispose(); retry = null;
        generation++;
        attempts = 0;
        Connect();
    }

    private void Connect()
    {
        if (paused || disposed) return;
        var version = generation;
        SetState(attempts == 0 ? "native.preparingDisplay" : "native.reconnecting");
        try
        {
            connection = host.Connect(monitors, () => {
                if (version == generation && connection != null) Lost();
            });
            if (!connection.IsAlive) throw new InvalidOperationException(AppletText.Text("native.desktopLost"));
            if (image != null) connection.Show(image, imageBounds);
            attempts = 0;
            SetState(image == null ? "native.preparingImage" : "native.displayed");
            ConnectionChanged?.Invoke();
        }
        catch (Exception error)
        {
            DisconnectConnection();
            ScheduleRetry(error);
        }
    }

    private void ScheduleRetry(Exception error)
    {
        if (paused || disposed) return;
        if (attempts >= RetryDelays.Length)
        {
            SetState("native.displayError");
            report(error);
            return;
        }
        SetState("native.reconnecting");
        var version = generation;
        retry = schedule(RetryDelays[attempts++], () => {
            if (disposed || paused || version != generation) return;
            retry?.Dispose(); retry = null;
            Connect();
        });
    }

    private void Lost()
    {
        if (paused || disposed) return;
        Disconnect();
        attempts = 0;
        SetState("native.reconnecting");
        ScheduleRetry(new InvalidOperationException(AppletText.Text("native.desktopDisconnected")));
    }

    public void DesktopChanged()
    {
        if (paused || disposed) return;
        Disconnect();
        RetryNow();
    }

    public void CheckHealth()
    {
        if (connection != null && !connection.IsAlive) Lost();
    }

    public bool Present(RenderedFrame frame)
    {
        if (!CanRender || !monitors.SequenceEqual(frame.Monitors)) return false;
        try
        {
            // Borrow until every surface accepts the image. Failed surfaces are destroyed
            // before the caller disposes its still-owned frame.
            connection!.Show(frame.Image, frame.Bounds);
            var old = image;
            image = frame.TakeBitmap();
            imageBounds = frame.Bounds;
            old?.Dispose();
            SetState("native.displayed");
        }
        catch (Exception error)
        {
            Disconnect();
            attempts = 0;
            ScheduleRetry(error);
            return false;
        }
        AppLog.Info(AppletText.Text("native.wallpaperUpdated"));
        return true;
    }

    public void Pause()
    {
        paused = true;
        Disconnect();
        image?.Dispose(); image = null;
        SetState("native.stopped");
    }

    private void Disconnect()
    {
        generation++;
        retry?.Dispose(); retry = null;
        DisconnectConnection();
        ConnectionChanged?.Invoke();
    }

    private void DisconnectConnection()
    {
        var old = connection;
        connection = null;
        old?.Dispose();
    }

    private void SetState(string next)
    {
        if (state == next) return;
        state = next;
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Pause();
    }

    internal static IDisposable ScheduleOnUi(int milliseconds, Action action)
    {
        var timer = new System.Windows.Forms.Timer { Interval = milliseconds };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
        return timer;
    }
}
