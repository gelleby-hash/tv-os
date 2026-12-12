using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using TvLauncher.Config;

namespace TvLauncher.Apps;

/// <summary>
/// An app's web page in its own WebView2, stacked in the launcher's window above the home screen. Each app has
/// its own environment: its own profile and sign-in, browser flags and browser processes, so one app's crash
/// takes down neither the home screen nor the other app. Used on the UI thread only.
/// </summary>
public sealed class WebAppView : IAppView
{
    /// <summary>The longest a WebView2 start may take. Opening an app holds the switcher meanwhile, Home included.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);

    /// <summary>The page's end of the phone's sound (<see cref="PageScripts.PhoneMic"/>): the stream YouTube has ends.</summary>
    internal const string PhoneMicEndMessage = """{"tvMic":"end"}""";

    // Arms PageScripts.PhoneMic for YouTube's next audio request; "true" only when the script is in the page.
    private const string ArmPhoneMic = "window[Symbol.for('tvMic.arm')]?.()";

    private static readonly string DataFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TvLauncher");

    private readonly AppEntry _entry;
    private readonly Panel _host;
    private readonly Action<string> _log;
    private readonly ViewVerbose? _verbose;
    private readonly PageReport? _report;
    private readonly Grid _root;
    private readonly WebView2 _webView;
    private readonly TextBlock _failure;
    private readonly SemaphoreSlim _boostGate = new(1, 1);
    private CoreWebView2? _core;
    // Kept for its BrowserProcessExited, which EndAsync waits for.
    private CoreWebView2Environment? _environment;
    private string? _boostScriptId;
    private bool _dropped;
    // Counts navigations started and pages loaded, so a failure that waits can tell nothing new happened.
    private int _navigations;

    private WebAppView(AppEntry entry, Panel host, Action<string> log, ViewVerbose? verbose, bool report)
    {
        _verbose = verbose;
        _report = report ? new PageReport(verbose, sound: Diagnostics.SoundMeter.Read) : null;
        _entry = entry;
        _host = host;
        _log = log;
        _webView = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
        _failure = new TextBlock
        {
            Text = $"Couldn't open {entry.Name}. Press Home to go back.",
            Visibility = Visibility.Collapsed,
            Foreground = Brushes.White,
            FontSize = 96,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _root = new Grid { Background = Brushes.Black, Children = { _webView, _failure } };
        // Added on screen, above the home screen: the switcher shows it as soon as it has started. A WebView2 is
        // a Win32 window inside WPF, and this does not rely on a hidden one starting.
        host.Children.Add(_root);
    }

    public string Id => _entry.Id;

    public bool IsAlive { get; private set; } = true;

    public bool LoadFailed { get; private set; }

    /// <summary>The page asked for PlayReady SL3000 or a Widevine HW_SECURE robustness (known only while the report script runs).</summary>
    public bool AskedHardwareDrm => _report?.AskedHardwareDrm ?? false;

    /// <summary>The last video tick's line text, or null before any.</summary>
    public string? LastVideoTick => _report?.LastVideoTick;

    /// <summary>A tick arrived within the last 2 s with paused false.</summary>
    public bool VideoPlaying => _report?.VideoPlaying ?? false;

    public bool CanGoBack => IsAlive && _core is { } core && core.CanGoBack;

    public event Action? CloseRequested;

    public event Action? PhoneMicStopped;

    /// <summary>
    /// Adds the app's view to <paramref name="host"/> and opens its page. Throws <see cref="TimeoutException"/> if
    /// WebView2 has not started within <see cref="StartTimeout"/>; on any failure the view is removed again.
    /// </summary>
    /// <param name="devPort">The remote debugging port this app opens under <paramref name="dev"/>; none otherwise.</param>
    /// <param name="verbose">Receives the verbose lines tagged "page ", "messages " or "video "; null means no verbose handlers or DevTools subscriptions at all.</param>
    /// <param name="boostGain">The starting gain of the volume boost, used only when the entry has a <c>BoostGain</c>.</param>
    public static async Task<WebAppView> CreateAsync(AppEntry entry, Panel host, bool dev, int devPort, double boostGain, Action<string> log, Action<string>? verbose = null, bool verbosePages = true, bool verboseMessages = true, bool verboseVideo = false, bool verboseScreen = false)
    {
        var view = new WebAppView(entry, host, log, ViewVerbose.Create(verbose, verbosePages, verboseMessages, video: verboseVideo), verbosePages || verboseVideo || verboseScreen);
        var start = view.StartAsync(dev, devPort, boostGain);
        try
        {
            await start.WaitAsync(StartTimeout);
            log($"view {entry.Id}: started");
            return view;
        }
        catch (TimeoutException) when (!start.IsCompleted)
        {
            // The start is abandoned. The control is disposed below, so it fails if it ever goes on; that is not news.
            _ = start.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            view.Drop();
            throw new TimeoutException($"{entry.Name} did not start within {StartTimeout.TotalSeconds:0} s.");
        }
        catch
        {
            view.Drop();
            throw;
        }
    }

    private async Task StartAsync(bool dev, int devPort, double boostGain)
    {
        var options = new CoreWebView2EnvironmentOptions(BrowserArguments(_entry.BrowserArgs, dev, devPort));
        var environment = await CoreWebView2Environment.CreateAsync(null, UserDataFolder(_entry.ProfileId), options);
        _environment = environment;
        await _webView.EnsureCoreWebView2Async(environment);
        var core = _webView.CoreWebView2;
        _core = core;

        if (_entry.UserAgent is { } userAgent)
            core.Settings.UserAgent = userAgent;
        PageSettings.For(dev).ApplyTo(core.Settings);
        // A page asking for full screen is left to fill this view: the window already fills the screen.
        core.NewWindowRequested += OnNewWindowRequested;
        core.WindowCloseRequested += OnWindowCloseRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.ProcessFailed += OnProcessFailed;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.HideScrollbars);
        if (_entry.HideElements is { } hide)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.HideElements(hide));
        if (_entry.FocusRing is { } ring)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.FocusRing(ring));
        if (_entry.HidePlayReady)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.HidePlayReady);
        // After HidePlayReady, so it reports what the page asked for even when that is then refused.
        if (_report is not null)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.VerboseReport);
        if (_entry.ExitWhenEmpty is { } root)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.ExitWhenEmpty(root));
        if (_entry.ArrowNav)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.ArrowNav(_entry.FocusAfterPlayer, _entry.PlayerLayer, _entry.FocusFirst, _entry.PlayerExpand, _entry.PlayerControls));
        if (_entry.PhoneMic)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.PhoneMic);
        // ArrowNav asks for a real mouse move in a player that shows its controls only for one.
        if (_entry.PhoneMic || _entry.ExitWhenEmpty is not null || _entry.ArrowNav || _report is not null || _verbose is { WantsMessages: true })
            core.WebMessageReceived += OnWebMessageReceived;
        if (_entry.BoostGain is not null)
            _boostScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.Boost(boostGain));

        if (_verbose is { WantsPages: true })
            await SubscribeConsoleAsync(core);

        core.Navigate(_entry.Url);
    }

    public async Task<bool> IsPlayingAsync() => await Core.ExecuteScriptAsync(PageScripts.IsPlaying) == "true";

    // In-process DevTools, no debugging port: the page sees a real key press, as from the remote.
    public async Task PressKeyAsync(AppKey key)
    {
        var core = Core;
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", KeyEvent(key, down: true));
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", KeyEvent(key, down: false));
    }

    public Task PressButtonAsync(string label) => Core.ExecuteScriptAsync(PageScripts.PressButton(label));

    public Task DirectPauseAsync() => Core.ExecuteScriptAsync(PageScripts.DirectPause);

    public async Task<bool> InPlayerAsync() => await Core.ExecuteScriptAsync(PageScripts.InPlayerWith(_entry.PlayerLayer)) == "true";

    // Prime Video draws its controls only for a real mouse move (measured 2026-11-15), so one goes first, and only in
    // its player: on a title page a mouse move opens the hover card of the item under it.
    public async Task<bool> PressPlayerButtonAsync(string label)
    {
        if (!await InPlayerAsync())
            return false;
        var x = Math.Round(_webView.ActualWidth / 2);
        var y = Math.Round(_webView.ActualHeight / 2);
        await MovePointerAsync(x - 1, y);
        await MovePointerAsync(x + 1, y);
        return await Core.ExecuteScriptAsync(PageScripts.PressPlayerButton(label, _entry.PlayerLayer)) == "true";
    }

    // A real mouse move inside the page, through DevTools: the page sees a trusted event, and Windows' pointer stays put.
    private Task MovePointerAsync(double x, double y) =>
        Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseMoved", x, y }));

    // Armed first and the key pressed only once that has returned: the arming and the key take different routes
    // into the page, and YouTube asks for the microphone as soon as it has the key. Without the script (no
    // PhoneMic, or a page that is not YouTube's, such as a sign-in page) nothing is pressed.
    public async Task StartPhoneMicAsync()
    {
        var armed = await Core.ExecuteScriptAsync(ArmPhoneMic);
        if (armed != "true")
            throw new InvalidOperationException($"the {_entry.Name} page's microphone script did not answer (it returned {armed})");
        await PressKeyAsync(AppKey.Microphone);
    }

    public void PostPhoneMicAudio(ReadOnlyMemory<byte> pcm) => PostPhoneMicAudioMessage(pcm.Span);

    public void EndPhoneMic() => PostMessage(PhoneMicEndMessage);

    // The sound itself never goes to the log, only that a chunk went and how big.
    private void PostPhoneMicAudioMessage(ReadOnlySpan<byte> pcm)
    {
        _verbose?.MessageNote($"out mic audio {pcm.Length} bytes");
        Core.PostWebMessageAsJson(PhoneMicAudioMessage(pcm));
    }

    private void PostMessage(string json)
    {
        _verbose?.Message("out", json);
        Core.PostWebMessageAsJson(json);
    }

    public void GoBack() => Core.GoBack();

    // The selector and the address go in as JSON strings, so neither can end the script.
    public async Task<bool> ShowsAsync(string selector) =>
        await Core.ExecuteScriptAsync($"(() => {{ try {{ return !!document.querySelector({JsonSerializer.Serialize(selector)}); }} catch (e) {{ return false; }} }})()") == "true";

    public void OpenInPlace(string url) => _ = Core.ExecuteScriptAsync($"location.replace({JsonSerializer.Serialize(url)})");

    public Task OpenItemMenuAsync() => Core.ExecuteScriptAsync(PageScripts.ItemMenu);

    // After a failed load the view holds the browser's error page for whatever address failed, so it opens the
    // app's own address again rather than reloading that.
    public void Reload()
    {
        if (LoadFailed)
            Core.Navigate(_entry.Url);
        else
            Core.Reload();
    }

    public void Show()
    {
        if (!IsAlive)
        {
            _log($"view {Id}: not shown, its browser process has ended");
            return;
        }
        _root.Visibility = Visibility.Visible;
        _verbose?.Page("view shown");
        if (!LoadFailed)
            _webView.Focus();
    }

    // WPF still counts the control as focused when Windows has lost the focus, so a plain Focus() would change
    // nothing: clearing first makes the control take it again, which hands the keyboard to the page.
    public void RestoreFocus()
    {
        Keyboard.ClearFocus();
        _webView.Focus();
    }

    public void Hide()
    {
        try
        {
            _root.Visibility = Visibility.Collapsed;
            _verbose?.Page("view hidden");
        }
        catch (Exception ex)
        {
            // WebView2 tells its browser process it is hidden; a process that has ended can make that throw.
            _log($"view {Id}: hiding failed: {ex.Message}");
        }
    }

    // Run on the view's dispatcher, as after a browser process failure: the caller may be in the middle of
    // a switch. Safe to call twice (and after the process failure), since Drop does nothing the second time.
    public void Close() => _webView.Dispatcher.InvokeAsync(Drop);

    // The browser process ends by itself once its last view is gone; WebView2 says so on the environment. A browser that
    // already ended (IsAlive false) has nothing to wait for. One that does not answer is ended before the view is removed
    // (BrowserEnd.CloseAsync). Called on the view's dispatcher, like the rest of the view.
    public async Task<ViewEnd> EndAsync()
    {
        var environment = _environment;
        if (!IsAlive || _core is not { } core || environment is null)
        {
            await _webView.Dispatcher.InvokeAsync(Drop);
            return new ViewEnd(ViewEndKind.Exited, TimeSpan.Zero);
        }
        int pid;
        try
        {
            pid = (int)core.BrowserProcessId;
        }
        catch (Exception ex)
        {
            await _webView.Dispatcher.InvokeAsync(Drop);
            return new ViewEnd(ViewEndKind.Failed, TimeSpan.Zero, ex.Message);
        }
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs e) => exited.TrySetResult();
        environment.BrowserProcessExited += OnExited;
        try
        {
            return await BrowserEnd.CloseAsync(BrowserAnswersAsync, () => _webView.Dispatcher.InvokeAsync(Drop).Task,
                exited.Task, () => EndProcessAsync(pid), TimeProvider.System);
        }
        finally
        {
            environment.BrowserProcessExited -= OnExited;
        }
    }

    // Whether the browser's windows inside this view answer: found on the view's dispatcher, asked from a pool thread so
    // the launcher never waits on them. Capped as a whole, since each thread gets BrowserWindows.AnswerWait.
    private async Task<bool> BrowserAnswersAsync()
    {
        var windows = await _webView.Dispatcher.InvokeAsync(() => BrowserWindows.OfOtherProcesses(_webView.Handle));
        return await Task.Run(() => windows.All(BrowserWindows.Answers)).WaitAsync(BrowserWindows.AnswerWait * 2);
    }

    // Ends the browser process and its helpers (renderers, GPU, video). Only a WebView2 browser is ended, in case the id
    // went to another program; one already gone counts as ended.
    private static async Task EndProcessAsync(int pid)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return;
        }
        using (process)
        {
            if (!string.Equals(process.ProcessName, "msedgewebview2", StringComparison.OrdinalIgnoreCase))
                return;
            process.Kill(entireProcessTree: true);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("the browser did not end");
            }
        }
    }

    // The script for pages loaded from now on carries the new gain, and the page already loaded changes at once.
    // One change at a time, so a quick second toggle cannot leave two boost scripts behind.
    public async Task SetBoostGainAsync(double gain)
    {
        await _boostGate.WaitAsync();
        try
        {
            if (_boostScriptId is not { } old)
                return;   // this app has no boost
            var core = Core;
            _boostScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.Boost(gain));
            core.RemoveScriptToExecuteOnDocumentCreated(old);
            await core.ExecuteScriptAsync(PageScripts.SetBoostGain(gain));
        }
        finally
        {
            _boostGate.Release();
        }
    }

    /// <summary>The DevTools <c>Input.dispatchKeyEvent</c> parameters for a press or release, as in the spike.</summary>
    internal static string KeyEvent(AppKey key, bool down)
    {
        var type = down ? "keyDown" : "keyUp";
        return key switch
        {
            AppKey.Space when down => JsonSerializer.Serialize(new { type, key = " ", code = "Space", text = " ", windowsVirtualKeyCode = 32, nativeVirtualKeyCode = 32 }),
            AppKey.Space => JsonSerializer.Serialize(new { type, key = " ", code = "Space", windowsVirtualKeyCode = 32, nativeVirtualKeyCode = 32 }),
            AppKey.Escape => JsonSerializer.Serialize(new { type, key = "Escape", code = "Escape", windowsVirtualKeyCode = 27, nativeVirtualKeyCode = 27 }),
            // YouTube's MICROPHONE key, which opens its voice search (measured in a spike, 2026-10-31).
            AppKey.Microphone => JsonSerializer.Serialize(new { type = down ? "rawKeyDown" : "keyUp", windowsVirtualKeyCode = 12290, nativeVirtualKeyCode = 12290 }),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
        };
    }

    /// <summary>A piece of the phone's sound for the page, base64 in one web message.</summary>
    internal static string PhoneMicAudioMessage(ReadOnlySpan<byte> pcm) =>
        $$"""{"tvMic":"audio","pcm":"{{Convert.ToBase64String(pcm)}}"}""";

    /// <summary>Whether a message from the page is its <c>{"tvMic":"stopped"}</c>. Never throws, whatever the page sent.</summary>
    internal static bool IsPhoneMicStopped(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("tvMic", out var value)
                && value.ValueKind == JsonValueKind.String
                && value.ValueEquals("stopped");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string escaping a lone surrogate (say "\uDC00") throws when compared.
            return false;
        }
    }

    /// <summary>
    /// The place of the page's <c>{"tvPointer":"wake","x":..,"y":..}</c>: the arrows' script asks for a real mouse move
    /// there, in a player that shows its controls only for one (<see cref="PageScripts.ArrowNav"/>). Null for anything
    /// else, and for a place off any screen. Never throws, whatever the page sent.
    /// </summary>
    internal static (double X, double Y)? PointerWake(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("tvPointer", out var kind) || kind.ValueKind != JsonValueKind.String || !kind.ValueEquals("wake")
                || !root.TryGetProperty("x", out var x) || x.ValueKind != JsonValueKind.Number
                || !root.TryGetProperty("y", out var y) || y.ValueKind != JsonValueKind.Number)
                return null;
            var (px, py) = (x.GetDouble(), y.GetDouble());
            return px is >= 0 and <= 10000 && py is >= 0 and <= 10000 ? (px, py) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The page says the app emptied itself, its own exit (<see cref="PageScripts.ExitWhenEmpty"/>).</summary>
    internal static bool IsExitRequested(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("tvExit", out var value)
                && value.ValueKind == JsonValueKind.String
                && value.ValueEquals("empty");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The app's browser flags; a remote debugging port only under --dev, for measuring.</summary>
    internal static string BrowserArguments(string browserArgs, bool dev, int devPort) =>
        dev ? $"{browserArgs} --remote-debugging-port={devPort}".TrimStart() : browserArgs;

    /// <summary>Under <c>%LOCALAPPDATA%\TvLauncher</c>, so deploy's stop pattern <c>*\TvLauncher\WebView2*</c> covers it.</summary>
    internal static string UserDataFolder(string id) => Path.Combine(DataFolder, "WebView2-" + id);

    /// <summary>
    /// Only a navigation the server never answered (HTTP 0: network, DNS, TLS) is a failed load. WebView2 also reports
    /// failure for a page the service rendered itself (4xx, 5xx), a stopped load and a download, none of which should blank the page.
    /// </summary>
    internal static bool ShowsLoadFailure(bool isSuccess, CoreWebView2WebErrorStatus status, int httpStatusCode) =>
        !isSuccess && status != CoreWebView2WebErrorStatus.OperationCanceled && httpStatusCode == 0;

    private CoreWebView2 Core =>
        _core ?? throw new InvalidOperationException($"The {_entry.Name} view has no browser (not started, or its browser process ended).");

    /// <summary>Only http and https: anything else (an app's own scheme, mailto) would be handed to another program.</summary>
    internal static bool IsWebAddress(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp);

    // Pop-ups, such as a sign-in page, open in this view: there is no other window to show them in.
    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (IsWebAddress(e.Uri))
            _core?.Navigate(e.Uri);
        else
            _log($"view {Id}: a new window that is not a web address was ignored");
    }

    // A link to an app's own scheme, such as Prime Video's Download (web+primevideo:), would make WebView2 ask
    // "This site is trying to open ..." and fail the navigation; the launcher then hid the page and the prompt with it,
    // and the hidden prompt kept the keyboard. Cancelled here, the page stays as it was and nothing opens.
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        _navigations++;
        _verbose?.Page(ViewVerbose.NavigationStarted(e.Uri));
        if (IsWebAddress(e.Uri))
            return;
        e.Cancel = true;
        _log($"view {Id}: a link that is not a web address was ignored");
    }

    // For example YouTube's "Exit YouTube?" answered yes.
    private void OnWindowCloseRequested(object? sender, object e)
    {
        _log($"view {Id}: the page asked to close");
        CloseRequested?.Invoke();
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _verbose?.Page(ViewVerbose.NavigationFinished(e.IsSuccess, e.WebErrorStatus.ToString(), e.HttpStatusCode));
        if (e.IsSuccess)
        {
            _navigations++;
            _log($"view {Id}: page loaded");
            if (LoadFailed)
            {
                LoadFailed = false;
                _failure.Visibility = Visibility.Collapsed;
                _webView.Visibility = Visibility.Visible;
                if (_root.IsVisible)
                    _webView.Focus();
            }
            return;
        }
        // Another navigation took over, or the page stopped this one: nothing failed.
        if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
            return;

        _log($"view {Id}: page did not load ({e.WebErrorStatus}, HTTP {e.HttpStatusCode})");
        if (!ShowsLoadFailure(e.IsSuccess, e.WebErrorStatus, e.HttpStatusCode))
            return;
        if (LoadFailureWait(e.WebErrorStatus) is { } wait && wait > TimeSpan.Zero)
        {
            _ = ShowLoadFailureLaterAsync(wait, _navigations);
            return;
        }
        ShowLoadFailure();
    }

    // Shows the failure only if no page started or loaded during the wait (Netflix's own aborted load is followed by
    // the next one within a second).
    private async Task ShowLoadFailureLaterAsync(TimeSpan wait, int navigationsBefore)
    {
        await Task.Delay(wait);
        if (_dropped || _navigations != navigationsBefore)
            return;
        _log($"view {Id}: still not loaded {wait.TotalSeconds:0} s later");
        ShowLoadFailure();
    }

    private void ShowLoadFailure()
    {
        LoadFailed = true;
        // The browser's error page is hidden: a WebView2 is a window of its own, which no WPF text can cover.
        _webView.Visibility = Visibility.Collapsed;
        _failure.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// How long a failed load waits before the failure shows. An aborted connection waits 2 s: Netflix aborts its own
    /// load when a profile is chosen and loads the next page 0.2 to 0.3 s later (the box's log, 2026-11-21), and the
    /// failure screen flashed up in between. Other failures show at once.
    /// </summary>
    internal static TimeSpan LoadFailureWait(CoreWebView2WebErrorStatus status) =>
        status == CoreWebView2WebErrorStatus.ConnectionAborted ? TimeSpan.FromSeconds(2) : TimeSpan.Zero;

    // Any page in this view can post; only the microphone script's "stopped", an emptied page and the arrows' request
    // for a mouse move mean anything here.
    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string json;
        try
        {
            json = e.WebMessageAsJson;
        }
        catch (Exception ex)
        {
            _log($"view {Id}: reading a page message failed: {ex.Message}");
            return;
        }
        // The script's own reports are logged as video and page lines, not as messages.
        if (_report?.Handle(json) == true)
            return;
        _verbose?.Message("in", json);
        if (IsPhoneMicStopped(json))
            PhoneMicStopped?.Invoke();
        else if (IsExitRequested(json))
        {
            _log($"view {Id}: the page emptied itself, its own exit");
            CloseRequested?.Invoke();
        }
        else if (PointerWake(json) is { } at)
            _ = WakeAsync(at.X, at.Y);
    }

    // Two steps: a single first move brought Prime's controls no mouse event (measured 2026-11-15).
    private async Task WakeAsync(double x, double y)
    {
        try
        {
            await MovePointerAsync(x, y - 1);
            await MovePointerAsync(x, y);
        }
        catch (Exception ex)
        {
            _log($"view {Id}: the mouse move for the player failed: {ex.Message}");
        }
    }

    // Console errors and warnings, from the page's own console and from the browser's log (blocked requests and the like).
    private async Task SubscribeConsoleAsync(CoreWebView2 core)
    {
        try
        {
            core.GetDevToolsProtocolEventReceiver("Runtime.consoleAPICalled").DevToolsProtocolEventReceived += OnConsoleApi;
            core.GetDevToolsProtocolEventReceiver("Log.entryAdded").DevToolsProtocolEventReceived += OnLogEntry;
            await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
            await core.CallDevToolsProtocolMethodAsync("Log.enable", "{}");
        }
        catch (Exception ex)
        {
            _log($"view {Id}: console logging could not start: {ex.Message}");
        }
    }

    private void OnConsoleApi(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var type = doc.RootElement.GetProperty("type").GetString();
            if (type is not ("error" or "warning"))
                return;
            var parts = doc.RootElement.TryGetProperty("args", out var args)
                ? args.EnumerateArray().Select(a => a.TryGetProperty("value", out var v) ? v.ToString() : a.TryGetProperty("description", out var d) ? d.GetString() : "").ToArray()
                : [];
            _verbose?.Page($"console {type}: {ViewVerbose.ConsoleText(string.Join(' ', parts))}");
        }
        catch (Exception)
        {
            // A console line that cannot be read is not worth a line of its own.
        }
    }

    private void OnLogEntry(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var entry = doc.RootElement.GetProperty("entry");
            var level = entry.GetProperty("level").GetString();
            if (level is not ("error" or "warning"))
                return;
            var text = entry.TryGetProperty("text", out var t) ? t.GetString() : "";
            _verbose?.Page($"log {level}: {ViewVerbose.ConsoleText(text)}");
        }
        catch (Exception)
        {
            // See OnConsoleApi.
        }
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        _log($"view {Id}: WebView2 process failed: {e.ProcessFailedKind} {e.Reason}");
        _verbose?.Page($"process failed: {e.ProcessFailedKind} {e.Reason}");
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            Reload();
        }
        else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            // The control is closed for good. The switcher makes a new view on the next pick; this one is
            // removed from the window after this event handler has returned.
            IsAlive = false;
            _webView.Dispatcher.InvokeAsync(Drop);
        }
    }

    // Takes the view out of the window for good: no events, no control, nothing left behind.
    private void Drop()
    {
        if (_dropped)
            return;
        _dropped = true;
        IsAlive = false;
        CloseRequested = null;
        PhoneMicStopped = null;
        if (_core is { } core)
        {
            _core = null;
            try
            {
                core.NewWindowRequested -= OnNewWindowRequested;
                core.WindowCloseRequested -= OnWindowCloseRequested;
                core.NavigationStarting -= OnNavigationStarting;
                core.NavigationCompleted -= OnNavigationCompleted;
                core.ProcessFailed -= OnProcessFailed;
                core.WebMessageReceived -= OnWebMessageReceived;
            }
            catch (Exception ex)
            {
                _log($"view {Id}: removing its event handlers failed: {ex.Message}");
            }
        }
        _host.Children.Remove(_root);
        try
        {
            _webView.Dispose();
        }
        catch (Exception ex)
        {
            _log($"view {Id}: disposing its WebView2 failed: {ex.Message}");
        }
        _log($"view {Id}: removed");
    }
}
