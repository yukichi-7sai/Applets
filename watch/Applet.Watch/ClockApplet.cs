using System.Threading.Channels;
using System.Windows.Threading;
using AppDock.SDK;
using Microsoft.Win32;

namespace Applets.Watch;

internal sealed class ClockApplet(Dispatcher dispatcher, long processStartedAt) : IAppDockExtension
{
    private IExtensionContext? context;
    private ClockWindow? clock;
    private ClockWindow? date;
    private IDisposable? settingsSubscription;
    private IDisposable? languageSubscription;
    private readonly Lazy<uint> hostProcessId = new(NativeWindow.ParentProcessId);
    private readonly NativeColorDialog colorDialog = new();
    private readonly Channel<(bool DateOnly, nint Owner)> colorSelections = Channel.CreateUnbounded<(bool, nint)>(new() { SingleReader = true });
    private Task? colorSelectionTask;
    private int colorSelectionPending;
    public async Task ActivateAsync(IExtensionContext services, CancellationToken cancellationToken)
    {
        await using var diagnostics = new StartupDiagnostics(services.Log, processStartedAt);
        diagnostics.Mark("activate.received");
        try {
            context = services;
            services.Commands.Register(ClockFonts.ChooseCommand, services.Localization.Text("commands.choose-font.title"), async token => {
                var family = await dispatcher.InvokeAsync(() => clock?.ChooseFont());
                token.ThrowIfCancellationRequested();
                if (family is not null) {
                    await services.Settings.SetAsync("fontFamily", family, token);
                    await ApplyAsync(token);
                }
            });
            services.Commands.Register("at365.watch.choose-clock-color", services.Localization.Text("commands.choose-clock-color.title"), token => OpenColorSelectionAsync(false, services.Localization, token));
            services.Commands.Register("at365.watch.choose-date-color", services.Localization.Text("commands.choose-date-color.title"), token => OpenColorSelectionAsync(true, services.Localization, token));
            diagnostics.Mark("ui.dispatch");
            await dispatcher.InvokeAsync(() => {
                diagnostics.Mark("settings.read");
                var options = ClockOptions.Read(services.Settings);
                diagnostics.Mark("clock.create");
                clock = new ClockWindow(services.Localization);
                diagnostics.Mark("date.create");
                date = new ClockWindow(services.Localization, dateOnly: true);
                clock.Apply(options, stage => diagnostics.Mark("clock." + stage));
                date.Apply(options, stage => diagnostics.Mark("date." + stage));
            });
            await PublishMonitorsAsync(cancellationToken, diagnostics);
            diagnostics.Mark("events.subscribe");
            settingsSubscription = services.Settings.OnChanged(ApplyAsync);
            languageSubscription = services.Localization.OnChanged(async token => {
                await dispatcher.InvokeAsync(() => { clock?.RefreshLanguage(); date?.RefreshLanguage(); });
                await PublishMonitorsAsync(token);
            });
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            colorSelectionTask = RunColorSelectionsAsync(services, cancellationToken);
            diagnostics.Mark("activate.ready");
        } catch {
            diagnostics.Mark("activate.failed");
            throw;
        }

    }
    private Task OpenColorSelectionAsync(bool dateOnly, ILocalizationService localization, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref colorSelectionPending, 1) != 0)
            throw new InvalidOperationException(localization.Text("error.colorOpen"));
        var owner = NativeWindow.ForegroundWindowOf(hostProcessId.Value);
        if (!colorSelections.Writer.TryWrite((dateOnly, owner))) {
            Interlocked.Exchange(ref colorSelectionPending, 0);
            throw new InvalidOperationException(localization.Text("error.stopping"));
        }
        return Task.CompletedTask;
    }
    private async Task RunColorSelectionsAsync(IExtensionContext services, CancellationToken token)
    {
        // The command requests a local dialog. The user can confirm it during the Applet's lifetime.
        try {
            await foreach (var (dateOnly, owner) in colorSelections.Reader.ReadAllAsync(token)) {
                try {
                    var color = await dispatcher.InvokeAsync(() => {
                        var window = dateOnly ? date : clock;
                        if (window is null || (owner != 0 && NativeWindow.ForegroundWindowOf(hostProcessId.Value) != owner)) return null;
                        return colorDialog.Show(owner, window.TextColor);
                    }, DispatcherPriority.Normal, token);
                    token.ThrowIfCancellationRequested();
                    if (color is null) continue;
                    await services.Settings.SetAsync(dateOnly ? "dateTextColor" : "clockTextColor", color, token);
                    await ApplyAsync(token);
                } catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested) {
                    Console.Error.WriteLine(services.Localization.Text("error.colorSelection", new Dictionary<string, object?> { ["error"] = error.GetType().Name }));
                } finally {
                    Interlocked.Exchange(ref colorSelectionPending, 0);
                }
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            // Applet shutdown cancels an outstanding selection without saving it.
        }
    }
    private async Task ApplyAsync(CancellationToken token)
    {
        if (context is null) return;
        var options = ClockOptions.Read(context.Settings);
        await dispatcher.InvokeAsync(() => { clock?.Apply(options); date?.Apply(options); });
    }
    private async Task PublishMonitorsAsync(CancellationToken token, StartupDiagnostics? diagnostics = null)
    {
        if (context is null) return;
        diagnostics?.Mark("monitors.dispatch");
        var options = await dispatcher.InvokeAsync(() => {
            diagnostics?.Mark("monitors.enumerate");
            return ClockWindow.MonitorOptions(context.Localization);
        });
        diagnostics?.Mark("monitor.options");
        await context.Settings.SetOptionsAsync("monitor", options, token);
        diagnostics?.Mark("dateMonitor.options");
        await context.Settings.SetOptionsAsync("dateMonitor", options, token);
    }
    private async void DisplayChanged(object? sender, EventArgs e)
    {
        try { await PublishMonitorsAsync(CancellationToken.None); await ApplyAsync(CancellationToken.None); }
        catch (Exception error) { Console.Error.WriteLine(error); }
    }
    public async Task DeactivateAsync(CancellationToken cancellationToken)
    {
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        settingsSubscription?.Dispose();
        languageSubscription?.Dispose();
        context = null;
        colorSelections.Writer.TryComplete();
        await dispatcher.InvokeAsync(() => {
            colorDialog.Close();
            clock?.Close(); date?.Close(); clock = null; date = null;
        });
        if (colorSelectionTask is not null) await colorSelectionTask;
    }
}
