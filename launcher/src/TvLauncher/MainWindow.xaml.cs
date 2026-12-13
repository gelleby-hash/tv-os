using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using TvLauncher.Apps;
using TvLauncher.Backgrounds;
using TvLauncher.Bridge;
using TvLauncher.Config;
using TvLauncher.Diagnostics;
using TvLauncher.Input;
using TvLauncher.Remote;
using TvLauncher.SystemActions;
using TvLauncher.Weather;

namespace TvLauncher;

/// <summary>
/// The full-screen launcher window: the home page in WebView2, the app views stacked above it, the Home key,
/// and the Spotlight photos. Topmost whenever it is shown; only the desktop button and a program app (Plex HTPC) hide it,
/// and Home brings it back.
/// </summary>
public partial class MainWindow : Window
{
    private const string HomeHost = "tvhome.test";
    private const string PhotosHost = "photos.test";
    // Under --dev only, app n (0-based in Apps) opens remote debugging port 9300 + n for measuring.
    private const int DevPortBase = 9300;
    private static readonly TimeSpan PhotoRefreshEvery = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FocusCheckEvery = TimeSpan.FromMilliseconds(250);

    private static readonly string DataFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TvLauncher");
    private static readonly string PhotosFolder = Path.Combine(DataFolder, "photos");

    private readonly LauncherConfig _config;
    private readonly TimingLog _timing;
    private MetNorwayClient? _metNorway;
    private string? _lastBackupStatus;
    private readonly bool _dev;
    private readonly Stopwatch _sinceStart = Stopwatch.StartNew();

    /// <summary>How many key-downs after the start the log records, with which window had the keyboard (KeyboardHook.ReportKeys).</summary>
    private const int KeysToReport = 10;
    private readonly bool _allowClose;
    private readonly Win32WindowSystem _windows;
    private WebView2? _webView;
    private LauncherState _state = new(BoostOn: true);
    // The home row as the family arranged it: the host's single source of truth, saved in state.json on every change.
    private AppLayout _layout;
    private AppSwitcher? _switcher;
    private ProgramApps? _programs;
    private HostBridge? _bridge;
    private LocationCoordinator? _location;
    private KeyboardHook? _hook;
    private PointerPark? _park;
    private AirMouse? _airMouse;
    private RawMouseInput? _rawMouse;
    private RemoteServer? _remote;
    private PhoneMicSession? _mic;
    private IKeyPresser? _presser;
    private DispatcherTimer? _photoTimer;
    private DispatcherTimer? _focusTimer;
    private DispatcherTimer? _keepTimer;
    private ForegroundProbe? _probe;
    private VerboseLog? _verbose;
    private int? _chromiumLevel; // Chromium's log level for new views, set at the start (MoveLastChromiumLogs)
    private MouseWatch? _mouseWatch;
    private RepeatFolder? _keyFolder;
    private DispatcherTimer? _keyFlushTimer;
    private DispatcherTimer? _cleanupTimer;
    private DisplayProbe? _displayProbe;
    private ScreenWatch? _screenWatch;
    private TraceRecorder? _trace;
    private readonly BlackSpellSave _blackSave = new();
    private NetworkWatcher? _network;
    private WindowsNetworkSource? _networkSource;
    private IReadOnlyList<string>? _photoUrls;
    private bool _pageReady;
    private bool _exiting;
    private bool _recovering;
    private readonly RetryBudget _webViewRecovery = new(RetryBudget.WebViewRecoveryTries, RetryBudget.WebViewRecoveryWindow);

    /// <summary>Exit code when WebView2 could not be recovered in-process; the task's watchdog restarts the launcher.</summary>
    private const int ExitWebViewLost = 3;

    public MainWindow(LauncherConfig config, TimingLog timing, bool dev, bool keyTest)
    {
        InitializeComponent();
        _config = config;
        _layout = AppLayout.Resolve(config.Apps, null);
        _timing = timing;
        _dev = dev;
        _windows = new Win32WindowSystem(Log);
        // The family must never close the home screen by accident (Alt+F4), so only --dev, the key test (closed when
        // done) or a config with AllowClose (the owner's own PC) allow it.
        _allowClose = dev || keyTest || config.AllowClose;
        Closing += OnClosing;
        Closed += (_, _) => Stop();

        if (keyTest)
        {
            ShowMessage("Press a key on the remote");
            // A window hook sees the raw codes in the messages before WPF turns them into its own Key values.
            SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(KeyTestHook);
        }
        else
        {
            // Started by something other than the viewer (the deploy's scheduled task over SSH), the window opened
            // behind the taskbar until clicked (owner, 2026-11-02; reproduced on the dev PC: started from a background
            // shell, another window kept the foreground). Show() alone never asks for the front; Home's Activate does.
            Loaded += async (_, _) =>
            {
                if (_config.Verbose.On)
                    _verbose = VerboseLog.Open(Path.Combine(DataFolder, "verbose"), _timing);
                MoveLastChromiumLogs();
                StartVerboseCleanup();
                StartVerboseTrace();
                StartVerboseScreen();
                WatchTheFront();
                // Off the UI thread: Media Foundation's list of decoders is read from the registry.
                _ = Task.Run(() => Log(DolbyDecoder.LogLine(DolbyDecoder.Count)));
                KeepAskingForFront();
                KeepTheFront();
                await StartAsync();
                _park?.Park();
            };
        }
    }

    private async Task StartAsync()
    {
        // The Home key first: if WebView2 cannot start, Home must still bring this window back.
        try
        {
            _state = LauncherState.Load(LauncherState.DefaultPath, Log);
            _layout = AppLayout.Resolve(_config.Apps, _state.Apps);
            // The saved list may name apps no longer in launcher.json; keeping only the resolved choices drops them on the next save.
            _state = _state with { Apps = _layout.Choices };
            // A program app's open and exit can finish off the UI thread. The exit only queues Home: it must not wait for
            // this thread, and Home itself logs any failure.
            _programs = new ProgramApps(
                new ProgramHost(_windows, Log),
                stepAside: () => Dispatcher.Invoke(StepAsideForProgram),
                comeBack: () => Dispatcher.InvokeAsync(GoHome),
                Log);
            _switcher = new AppSwitcher(_config, CreateViewAsync, ShowHome, HideHome, Log, chosen: id => _layout.Chosen(id),
                openProgram: _programs.OpenAsync, cancelProgramOpen: _programs.CancelOpen);
            _bridge = new HostBridge(_switcher, new PowerActions(this, _timing, _dev), _timing);
            _bridge.PageReady += OnPageReady;
            _bridge.BoostToggled += OnBoostToggled;
            _bridge.AppMoveRequested += (id, to) => OnAppsRequest(id, _layout.Move(id, to), closeView: false);
            _bridge.AppShowRequested += (id, on) => OnAppsRequest(id, _layout.Show(id, on), closeView: !on);
            _bridge.AppVersionRequested += OnAppVersionRequested;
            _switcher.RestartChanged += (id, state) => Dispatcher.InvokeAsync(() => PostRestart(id, state));
            _park = _config.ParkPointer ? new PointerPark(this, PointerLog) : null;
            if (_park is not null && _config.AirMouseDevice is { } airMouse)
            {
                _airMouse = new AirMouse(airMouse, new SendInputKeyPresser(Log), _config.BackKeyVk, _park.Hold);
                try
                {
                    _rawMouse = new RawMouseInput(HwndSource.FromHwnd(new WindowInteropHelper(this).Handle), _airMouse.OnReport);
                    PointerLog($"air mouse: watching {airMouse}");
                }
                catch (Exception ex)
                {
                    PointerLog("air mouse: not watched: " + ex.Message);
                }
            }
            _hook = new KeyboardHook(_config.HomeKeyVks, _config.BackKeyVk, _config.MenuKeyVk, _config.PointerKeyVk, _config.SwallowKeyVks);
            _hook.HomePressed += OnHomePressed;
            _hook.BackPressed += OnBackPressed;
            _hook.MenuPressed += OnMenuPressed;
            _hook.NextPressed += OnNextPressed;
            _hook.PointerKeyPressed += OnPointerKeyPressed;
            _hook.KeyReported += (vk, injected) => Log(
                $"key: VK {vk}{(injected ? " injected" : "")} {_sinceStart.Elapsed.TotalSeconds:0.0} s after the start; "
                + _windows.Keyboard(new WindowInteropHelper(this).Handle));
            _hook.ReportKeys(KeysToReport);
            StartVerboseKeys();
            StartVerboseQuietKey();
            StartVerbosePointer();
            // Hidden by the desktop button (PowerActions.ShowDesktop): the desktop and VLC keep the extra keys. Hidden for a
            // program app (StepAsideForProgram): the hook's ProgramInFront keeps them from Windows instead.
            IsVisibleChanged += (_, e) =>
            {
                _hook.LauncherInFront = (bool)e.NewValue;
                if (_airMouse is not null)
                    _airMouse.LauncherInFront = (bool)e.NewValue;
                if (!(bool)e.NewValue)
                    _park?.Hide();
            };
            var location = _location = new LocationCoordinator(
                new WindowsLocation(),
                _config.Location is { } place ? Coordinates.Rounded(place.Latitude, place.Longitude) : null,
                WindowsRegion.Code(),
                () => _state,
                SaveState,
                Post,
                Log);
            _bridge.PlacePicked += place => RunLocation(() => location.PickAsync(place));
            _bridge.WeatherOffChosen += () => RunLocation(() => location.ChooseOffAsync());
            _bridge.WindowsLocationChosen += () => RunLocation(() => location.ChooseWindowsAsync());
            _bridge.TurnOnRequested += OnTurnOnRequested;
            _metNorway = new MetNorwayClient(
                new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate },
                Path.Combine(DataFolder, "metno-cache.json"),
                TimeProvider.System);
            _bridge.BackupRequested += place => _ = AnswerBackupAsync(place);
        }
        catch (Exception ex)
        {
            Log("start failed: " + ex);
            ShowMessage("The home screen could not start.\n" + ex.Message);
            return;
        }

        StartRemote();
        await StartWebViewAsync();

        _photoTimer = new DispatcherTimer { Interval = PhotoRefreshEvery };
        _photoTimer.Tick += async (_, _) => await RefreshPhotosAsync();
        _photoTimer.Start();
        // An app's page can drop the keyboard focus (AppSwitcher.RestoreFocus); the remote has no mouse to give it back.
        _focusTimer = new DispatcherTimer { Interval = FocusCheckEvery };
        _focusTimer.Tick += (_, _) => CheckFocus();
        _focusTimer.Start();
        await RefreshPhotosAsync();
    }

    // Creates the WebView2 environment and control and opens the home page. Also used to recover after
    // the WebView2 browser process ended, which leaves the old control closed for good.
    private async Task<bool> StartWebViewAsync()
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataFolder, "WebView2"));
            var webView = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
            _webView = webView;
            Root.Children.Insert(0, webView);
            await webView.EnsureCoreWebView2Async(environment);
            var core = webView.CoreWebView2;

            PageSettings.For(_dev).ApplyTo(core.Settings);
            core.SetVirtualHostNameToFolderMapping(HomeHost, Path.Combine(AppContext.BaseDirectory, "web"), CoreWebView2HostResourceAccessKind.Deny);
            Directory.CreateDirectory(PhotosFolder);
            // Allow: the home page reads the photos' pixels to shade the glass by how bright each photo is, which needs
            // CORS access. Only the home view has this mapping (the apps run in their own environments).
            core.SetVirtualHostNameToFolderMapping(PhotosHost, PhotosFolder, CoreWebView2HostResourceAccessKind.Allow);

            // The home page is the only page this window ever shows.
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => e.Cancel = !IsHomePage(e.Uri);
            core.NavigationCompleted += (_, _) => webView.Focus();
            core.ProcessFailed += OnProcessFailed;
            core.WebMessageReceived += OnWebMessage;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(_config.ToPageConfigScript(_layout));

            core.Navigate($"https://{HomeHost}/index.html");
            Message.Visibility = Visibility.Collapsed;
            // Recreated while an app is in front: it stays out of the app's way until Home.
            webView.Visibility = _switcher?.CurrentAppId is null ? Visibility.Visible : Visibility.Collapsed;
            return true;
        }
        catch (Exception ex)
        {
            // Most likely the WebView2 runtime is missing or broken. Say so on the screen instead of showing black.
            Log("WebView2 start failed: " + ex);
            ShowMessage("The home screen could not start.\n" + ex.Message);
            return false;
        }
    }

    // The hook was created on the UI thread, so it raises this on the UI thread through the dispatcher.
    // The log line uses the time the hook saw the press, so the Home timings include the wait for this thread.
    private void OnHomePressed(object? sender, HomePressedEventArgs e)
    {
        _timing.MarkHomeKey(e.Timestamp);
        GoHome();
    }

    // Raised only while an app is in front (the hook swallows Back then); on the home screen the page gets Back itself.
    private async void OnBackPressed(object? sender, EventArgs e)
    {
        try
        {
            await _switcher!.BackAsync();
        }
        catch (Exception ex)
        {
            Log("Back failed: " + ex.Message);
        }
    }

    // Raised only while an app is in front, like Back.
    private async void OnMenuPressed(object? sender, EventArgs e)
    {
        try
        {
            await _switcher!.MenuAsync();
        }
        catch (Exception ex)
        {
            Log("Menu failed: " + ex.Message);
        }
    }

    // Raised only while an app that presses its own next-episode button is in front (Prime Video).
    private async void OnNextPressed(object? sender, EventArgs e)
    {
        try
        {
            await _switcher!.NextAsync();
        }
        catch (Exception ex)
        {
            Log("Next failed: " + ex.Message);
        }
    }

    private async void GoHome()
    {
        try
        {
            // First, while the program app may still be in front: its pause key, and a waiting open cancelled, which
            // also lets AppSwitcher's lock go. The hook's flag goes first, so a failure here cannot leave it set.
            // SendInput only queues the key, which goes to whichever window is in front when it is handled, so the
            // launcher waits a moment before it takes the front: else the key could land in the launcher and the film
            // play on behind it.
            if (_hook is not null)
                _hook.ProgramInFront = false;
            if (_programs?.BeforeHome() == true)
                await Task.Delay(150);
            await _switcher!.GoHomeAsync();
        }
        catch (Exception ex)
        {
            Log("Home failed: " + ex.Message);
            ShowHome();
        }
    }

    // The phone remote's listener, started after the hook so a phone's Home or Back always finds the hook
    // in place. Without it (port in use, say) the launcher carries on with the Rii alone.
    private void StartRemote()
    {
        if (!_config.PhoneRemote.Enabled)
            return;
        var remote = new RemoteServer(_config.PhoneRemote.Port, Log);
        var mic = new PhoneMicSession(
            () => _switcher?.CurrentAppId,
            id => _switcher?.Views.FirstOrDefault(v => v.Id == id),
            MicAllowed,
            remote.SendAsync,
            TimeProvider.System,
            Log);
        // Every phone's microphone button follows: greyed while a session runs.
        mic.Changed += () => SendState(null);
        // The server raises these on its own threads and its DisposeAsync waits for those, so the work is
        // queued to this thread (InvokeAsync), never waited on (Invoke would deadlock a dispose from here).
        remote.MessageReceived += (connection, message) =>
        {
            switch (message)
            {
                case PressMessage press:
                    Dispatcher.InvokeAsync(() => OnRemotePress(press.Key));
                    break;
                case MicStartMessage:
                    Dispatcher.InvokeAsync(() => mic.StartAsync(connection));
                    break;
                case MicStopMessage:
                    Dispatcher.InvokeAsync(() => mic.StopAsync(connection));
                    break;
                case MarkMessage:
                    Dispatcher.InvokeAsync(() => OnRemoteMark(connection));
                    break;
            }
        };
        remote.AudioReceived += (connection, pcm) => Dispatcher.InvokeAsync(() => mic.Audio(connection, pcm));
        remote.Connected += connection => Dispatcher.InvokeAsync(() => SendState(connection));
        remote.Disconnected += connection => Dispatcher.InvokeAsync(() => mic.OnDisconnected(connection));
        try
        {
            remote.Start();
        }
        catch (Exception ex)
        {
            Log($"remote: could not listen on port {_config.PhoneRemote.Port}: {ex.Message}");
            _ = remote.DisposeAsync().AsTask();
            return;
        }
        _presser = new SendInputKeyPresser(Log);
        _mic = mic;
        _remote = remote;
        Log($"remote: listening on port {remote.Port}");
    }

    // The Windows key the Rii sends, so the hook, Back and Home and the app in front treat it as the Rii's.
    private void OnRemotePress(RemoteKey key)
    {
        try
        {
            _presser?.Press(RemoteKeys.VirtualKey(key, _config));
        }
        catch (Exception ex)
        {
            Log($"remote: pressing {key} failed: {ex.Message}");
        }
    }

    // The phone's Mark button: noted in both logs, a thumbnail, the trace when Trace is on; the phone is told what
    // became of the trace. A phone that asks while Mark is off (an old state) is ignored.
    private async void OnRemoteMark(RemoteConnection connection)
    {
        try
        {
            if (!_config.Verbose.Mark || _remote is not { } remote)
                return;
            Log("mark: from phone");
            _verbose?.Write("mark", "from phone");
            var result = await SaveTraceAsync(TraceReason.Mark);
            var trace = result.StartsWith("failed", StringComparison.Ordinal) ? "failed" : result;
            await remote.SendAsync(connection, RemoteProtocol.Marked(trace));
        }
        catch (Exception ex)
        {
            Log("remote: mark failed: " + ex.Message);
        }
    }

    private bool MicAllowed(string appId) => _config.Apps.Any(a => a.Id == appId) && _layout.Chosen(appId).PhoneMic;

    // A voice search ends when its app is no longer in front; then every phone hears what is.
    private void OnAppChanged()
    {
        if (_hook is not null)
            _hook.AppTakesNext = _switcher?.AppTakesNextKey ?? false;
        _mic?.OnAppChanged();
        SendState(null);
    }

    // Tells one phone, or every phone when null, which app is in front and whether its mic button works: only
    // in an app with PhoneMic, and only while no voice search runs (one at a time).
    private async void SendState(RemoteConnection? to)
    {
        if (_remote is not { } remote)
            return;
        try
        {
            var id = _switcher?.CurrentAppId;
            var mic = id is not null && MicAllowed(id) && _mic is { IsIdle: true };
            var state = RemoteProtocol.State(id, mic, _config.Verbose.Mark);
            await (to is null ? remote.BroadcastAsync(state) : remote.SendAsync(to, state));
        }
        catch (Exception ex)
        {
            Log("remote: sending the state failed: " + ex.Message);
        }
    }

    // Each app's view, made on its first pick, above the home page in this window.
    private async Task<IAppView> CreateViewAsync(AppEntry entry)
    {
        var gain = entry.BoostGain is { } boost && _state.BoostOn ? boost : 1;
        var index = _config.Apps.ToList().FindIndex(a => a.Id == entry.Id);
        if (_chromiumLevel is { } level)
            entry = entry with { BrowserArgs = ChromiumLogs.WithLogging(entry.BrowserArgs, level) };
        var view = await WebAppView.CreateAsync(entry, Root, _dev, DevPortBase + index, gain, Log, AppVerbose(entry.Id), _config.Verbose.Pages, _config.Verbose.Messages, _config.Verbose.Video, _config.Verbose.Screen);
        view.PhoneMicStopped += () => _mic?.OnPageStopped();
        return view;
    }

    // Called by AppSwitcher once the app in front is hidden. The window may be hidden (desktop button)
    // or minimised (Windows+D on a keyboard).
    private void ShowHome()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(ShowHome);
            return;
        }

        if (_hook is not null)
            _hook.AppInFront = false;
        Topmost = true;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Maximized;
        _windows.Activate(new WindowInteropHelper(this).Handle);
        Activate();
        // Not over the message that says the home page could not start.
        if (_webView is not null && Message.Visibility != Visibility.Visible)
            _webView.Visibility = Visibility.Visible;
        _webView?.Focus();
        Post(new { type = "home" });
        // Back from Windows' settings (Home): read Windows again and tell the page how the turn on went.
        if (_location is { TurnOnPending: true } location)
            RunLocation(location.FinishTurnOnAsync);
        OnAppChanged();
        // Home ends an emergency use of the remote's air mouse.
        if (_airMouse is { Free: true })
        {
            _airMouse.Free = false;
            PointerLog("air mouse: parked again (Home)");
        }
        _park?.Park();
    }

    // Called by AppSwitcher before it shows an app: a WebView2 is a window of its own, so the home page is
    // collapsed rather than left under the app.
    private void HideHome()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(HideHome);
            return;
        }

        if (_hook is not null)
            _hook.AppInFront = true;
        if (_webView is not null)
            _webView.Visibility = Visibility.Collapsed;
        // AppSwitcher.OpenAsync names the app in front only after this returns, in the same run on this
        // thread, so the state goes once that run is done.
        Dispatcher.InvokeAsync(OnAppChanged);
        // Not while the remote's air mouse is free: it is pointing at something.
        if (_airMouse is not { Free: true })
            _park?.Park();
    }

    // Called by ProgramApps once the program app's window is in front: the launcher steps aside as the desktop button does
    // (PowerActions.ShowDesktop), so the program has the screen and the remote's keys. Home or the program's exit can land
    // between ProgramApps deciding this and this run on the UI thread; the launcher then stays.
    private void StepAsideForProgram()
    {
        if (_programs?.Aside is null)
            return;
        // Before hiding: hidden, the hook passes the extra keys unless it knows a program app is in front.
        if (_hook is not null)
            _hook.ProgramInFront = true;
        Topmost = false;
        Hide();
    }

    // The emergency key (the Rii's Search): the remote's air mouse is an ordinary mouse until the key is pressed
    // again, or Home is. Nothing without AirMouseDevice.
    private void OnPointerKeyPressed(object? sender, EventArgs e)
    {
        if (_airMouse is null)
            return;
        _airMouse.Free = !_airMouse.Free;
        PointerLog(_airMouse.Free ? "air mouse: free" : "air mouse: parked again");
        if (!_airMouse.Free)
            _park?.Park();
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsHomePage(e.Source) || _bridge is null)
            return;
        var json = e.WebMessageAsJson;
        HomeMessageLog("in", json);
        await _bridge.HandleAsync(json);
    }

    // Logs every change of the foreground window, and of the screens' mode and HDR state, for ForegroundProbe.WatchFor
    // after the start (what takes the front at a boot, and whether the signal to the TV changes).
    private void WatchTheFront()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // With Verbose.Front or Verbose.Display on, the probe goes on for the whole run, writing only to the verbose log
        // after the watch time; launcher.log gets what it always got.
        var verbose = _verbose;
        var verboseFront = verbose != null && _config.Verbose.Front ? (Action<string>)(text => verbose.Write("front", text)) : null;
        var verboseDisplay = verbose != null && _config.Verbose.Display ? (Action<string>)(text => verbose.Write("display", text)) : null;
        var probe = _probe = new ForegroundProbe(hwnd, () => _sinceStart.Elapsed, Log, verboseFront);
        var display = _displayProbe = new DisplayProbe(HwndSource.FromHwnd(hwnd), () => _sinceStart.Elapsed, Log, verboseDisplay);
        var timer = new DispatcherTimer { Interval = ForegroundProbe.WatchFor - _sinceStart.Elapsed is var left && left > TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            probe.StopLog();
            display.StopLog();
        };
        timer.Start();
    }

    // With Verbose.Chromium on, keeps the log of the last start before any view starts and overwrites it, and turns
    // the log on only once the launcher holds a console without a window for the browser processes to attach to.
    private void MoveLastChromiumLogs()
    {
        if (!_config.Verbose.Chromium)
            return;
        _chromiumLevel = ChromiumLogs.LevelToUse(true, _config.Verbose.ChromiumLevel, () =>
        {
            var ready = ChromiumLogs.ConsoleWithoutWindow(out var detail);
            _timing.Mark(ready ? $"chromium logs: on, {detail}" : $"chromium logs: off, {detail}");
            return ready;
        });
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var moved = ChromiumLogs.MoveLast(localAppData, Path.Combine(DataFolder, "verbose"), DateTime.UtcNow);
            _timing.Mark($"chromium logs: kept {moved} from the last start");
        }
        catch (Exception ex)
        {
            _timing.Mark("chromium logs: failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    // Deletes verbose output past KeepDays and over the size cap, and the same for the saved Windows traces (their own
    // fixed cap, in the administrators' folder), at the start and every hour, off the UI thread.
    // Runs with Verbose off too, since the output of an earlier run stays. A failure is logged and the next run tries again.
    private void StartVerboseCleanup()
    {
        var settings = _config.Verbose ?? VerboseSettings.Off;
        var folder = Path.Combine(DataFolder, "verbose");
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        void RunOnce() => _ = Task.Run(() =>
        {
            try
            {
                var (files, bytes) = VerboseCleanup.RunWithTraces(folder, VerboseCleanup.ChromiumLiveLogs(localAppData),
                    TraceRecorder.OutputFolder, settings.KeepDays, settings.MaxMegabytes * 1024L * 1024L, VerboseCleanup.TracesMaxBytes, DateTime.UtcNow, _verbose?.FilePath);
                if (files > 0)
                    _timing.Mark($"verbose cleanup: deleted {files} files, {bytes / (1024 * 1024)} MB");
            }
            catch (Exception ex)
            {
                _timing.Mark("verbose cleanup: failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        });
        RunOnce();
        _cleanupTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _cleanupTimer.Tick += (_, _) => RunOnce();
        _cleanupTimer.Start();
    }

    // Asks for the front at the start and, while Windows refuses (during the sign-in at a boot), again every
    // FrontAtStart.AskEvery. One line in the log says how it went.
    private void KeepAskingForFront()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Turned off (a PC someone works at): one request, so the window they move to keeps the keyboard.
        if (!_config.FrontAtStart)
        {
            if (_windows.TryActivate(hwnd) is { } problem)
                Log("front: asked once at the start; " + problem);
            return;
        }
        var front = new FrontAtStart();
        string? firstProblem = null, lastProblem = null;
        var timer = new DispatcherTimer { Interval = FrontAtStart.AskEvery };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Tick();

        void Tick()
        {
            switch (front.Next(_windows.InFront(hwnd), IsVisible))
            {
                case FrontStep.Ask:
                    lastProblem = _windows.TryActivate(hwnd);
                    firstProblem ??= lastProblem;
                    return;
                case FrontStep.Wait:
                    return;
                case FrontStep.Held:
                    Log($"front: in front {front.FirstInFrontAfter?.TotalSeconds:0.0} s after the start, {front.Asks} ask(s)"
                        + (firstProblem is null ? "" : $"; first refusal: {firstProblem}"));
                    break;
                case FrontStep.GiveUp:
                    Log($"front: not in front {front.Elapsed.TotalSeconds:0} s after the start, {front.Asks} ask(s); last: {lastProblem}");
                    break;
                case FrontStep.SteppedAside:
                    Log($"front: stepped aside {front.Elapsed.TotalSeconds:0.0} s after the start, {front.Asks} ask(s)");
                    break;
            }
            timer.Stop();
        }
    }

    // With KeepFront (the box): for as long as the launcher runs, asks for the front back once another window has had
    // it for FrontKeeper.LostFor. While the launcher has stepped aside for a program app (Plex HTPC) it keeps the front
    // for the program instead, so a stray window does not keep the remote's keys: any window of the program's process
    // counts as in front (a dialog of its own, a recreated window), and each ask brings forward the program's main
    // window as it is at that moment. Not while the launcher has stepped aside otherwise (hidden by the desktop button
    // or Windows' location settings, or minimised), and not while Windows shows its permission prompt or lock screen.
    private void KeepTheFront()
    {
        if (!_config.KeepFront)
            return;
        var hwnd = new WindowInteropHelper(this).Handle;
        var keeper = new FrontKeeper();
        var forProgramApp = false;
        var forProgram = "";
        var noWindowLogged = false;
        var eagerAsks = (int)(FrontKeeper.EagerFor / FrontKeeper.CheckEvery);
        string? lastProblem = null;
        _keepTimer = new DispatcherTimer { Interval = FrontKeeper.CheckEvery };
        _keepTimer.Tick += (_, _) =>
        {
            // Read once a tick: Home or the program's exit can clear it on another thread meanwhile.
            var aside = _programs?.Aside;
            if ((aside is not null) != forProgramApp)
            {
                // A loss for the launcher is never carried over to the program, or the other way.
                forProgramApp = aside is not null;
                keeper = new FrontKeeper();
                lastProblem = null;
                noWindowLogged = false;
                forProgram = aside is not null ? $" for {aside.Id}" : "";
            }
            var inFront = forProgramApp ? _programs?.ProgramInFront() == true : _windows.InFront(hwnd);
            var shown = forProgramApp || (IsVisible && WindowState != WindowState.Minimized);
            switch (keeper.Next(inFront, shown, _windows.OnInputDesktop()))
            {
                case KeepStep.Ask:
                    if (keeper.Asks == 1)
                        Log($"front: lost for {FrontKeeper.LostFor.TotalSeconds:0} s, asking for it back{forProgram}; {_windows.Keyboard(hwnd)}");
                    var target = forProgramApp ? _programs?.CurrentWindow() ?? IntPtr.Zero : hwnd;
                    if (target != IntPtr.Zero)
                    {
                        lastProblem = _windows.TryActivate(target);
                    }
                    else
                    {
                        // The program has no window to bring forward just now (between windows, or exiting).
                        lastProblem = "no window to bring forward";
                        if (!noWindowLogged)
                            Log($"front: no window{forProgram} to bring forward, ask skipped");
                        noWindowLogged = true;
                    }
                    if (keeper.Asks == eagerAsks)
                        Log($"front: still lost after {keeper.Asks} ask(s), now asking every {FrontKeeper.SlowEvery.TotalSeconds:0} s{forProgram}; {_windows.Keyboard(hwnd)}; last: {lastProblem ?? "no refusal"}");
                    break;
                case KeepStep.Back:
                    Log($"front: back{forProgram} after {keeper.LostTime.TotalSeconds:0.0} s, {keeper.Asks} ask(s)");
                    noWindowLogged = false;
                    // The keyboard goes where Home would put it: the app in front, else the home page. A program app's
                    // window keeps its own.
                    if (forProgramApp)
                        break;
                    if (_switcher?.CurrentAppId is null)
                        _webView?.Focus();
                    else
                        _switcher.RestoreFocus();
                    break;
            }
        };
        _keepTimer.Start();
    }

    // Only while this window is the active one: it never takes the keyboard from another program.
    private void CheckFocus()
    {
        if (!IsActive || _switcher?.CurrentAppId is not { } id || !_windows.KeyboardFocusLost())
            return;
        Log($"focus: no window had the keyboard, given back to {id}");
        _switcher.RestoreFocus();
    }

    private void OnPageReady()
    {
        _pageReady = true;
        _webView?.Focus();
        PostBoost();
        PostApps();
        PostPhotos();
        PostNetwork();
        if (_location is { } location)
            RunLocation(location.RefreshAsync);
    }

    // Keeps _state in step with what the coordinator changed, then writes it. A failed save is logged by Save.
    private void SaveState(LauncherState next)
    {
        _state = next;
        _state.Save(LauncherState.DefaultPath, Log);
    }

    // The "Turn on Windows location" button: open Windows' location settings and step aside as the desktop button
    // does; the viewer comes back with Home (ShowHome finishes the turn on). If Settings cannot be started the
    // launcher stays in front and finishes at once, so the page still hears that location is off.
    private void OnTurnOnRequested()
    {
        if (_location is not { } location)
            return;
        location.BeginTurnOn();
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:privacy-location") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("location: could not open settings: " + ex.GetType().Name);
            RunLocation(location.FinishTurnOnAsync);
            return;
        }
        Topmost = false;
        Hide();
    }

    // The coordinator's calls come from WebView2 events, where an exception would end the launcher.
    private async void RunLocation(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log("location failed: " + ex.GetType().Name);
        }
    }

    // The boost button: flip and remember the choice, tell the page, then change the apps already open.
    // Apps made later start from the saved state in CreateViewAsync. A failed save is logged by Save and
    // the toggle still holds for this session.
    private async void OnBoostToggled()
    {
        try
        {
            _state = _state with { BoostOn = !_state.BoostOn };
            _state.Save(LauncherState.DefaultPath, Log);
            PostBoost();
            foreach (var view in _switcher!.Views)
            {
                if (_layout.Chosen(view.Id) is not { BoostGain: { } boost })
                    continue;
                try
                {
                    await view.SetBoostGainAsync(_state.BoostOn ? boost : 1);
                }
                catch (Exception ex)
                {
                    Log($"view {view.Id}: changing the boost failed: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Log("Boost toggle failed: " + ex.Message);
        }
    }

    private void PostBoost() => Post(new { type = "boost", on = _state.BoostOn });

    // The page redraws its home row and the boost label from this, after every request, refused or not.
    private void PostApps()
    {
        var page = JsonSerializer.SerializeToElement(_layout.ToPage());
        Post(new { type = "apps", apps = page.GetProperty("apps"), boostApps = page.GetProperty("boostApps") });
    }

    // How an app's restart from the Apps panel stands; raised by the switcher, perhaps on a thread-pool thread.
    private void PostRestart(string id, RestartState state) =>
        Post(new { type = "appRestart", id, state = state.ToString().ToLowerInvariant() });

    // A version already chosen changes nothing, so its view is left open.
    private void OnAppVersionRequested(string id, string version)
    {
        var next = _layout.ChooseVersion(id, version);
        OnAppsRequest(id, next, closeView: next is not null && next.Chosen(id).VersionId != _layout.Chosen(id).VersionId);
    }

    // One request from the Apps screen: next is the layout it asks for, or null when it was refused (the last shown app
    // cannot be hidden) or the id or version is unknown. A hidden app or one switched to another version loses its view
    // (paused first, as when leaving) and the new version's view is made the next time the tile is opened. The page is
    // always told the truth afterwards, so a refused request redraws it as it was. Hiding an app or changing its version
    // while it restarts is refused, as a pick is: its view is already closed and its browser not yet ended.
    private async void OnAppsRequest(string id, AppLayout? next, bool closeView)
    {
        try
        {
            try
            {
                if (closeView && _switcher!.IsRestarting(id))
                {
                    Log($"restart {id}: refused, still restarting");
                    PostRestart(id, RestartState.Busy);
                }
                else if (next is not null)
                {
                    _layout = next;
                    SaveState(_state with { Apps = next.Choices });
                    if (closeView)
                        await _switcher!.CloseAppAsync(id);
                }
            }
            catch (Exception ex)
            {
                Log($"Apps change for {id} failed: {ex.Message}");
            }
            PostApps();
        }
        catch (Exception ex)
        {
            Log($"Telling the page about the apps failed: {ex.Message}");
        }
    }

    private async Task RefreshPhotosAsync()
    {
        try
        {
            var folders = _config.SpotlightFolders;
            var names = await Task.Run(() => SpotlightLibrary.Refresh(folders, PhotosFolder));
            _photoUrls = names.Select(n => $"https://{PhotosHost}/{Uri.EscapeDataString(n)}").ToList();
            _timing.Mark($"photos {_photoUrls.Count}");
            PostPhotos();
        }
        catch (Exception ex)
        {
            Log("Spotlight refresh failed: " + ex.Message);
        }
    }

    // Sent once the page is listening and the photo list is known, whichever comes last, and after each refresh.
    private void PostPhotos()
    {
        if (_pageReady && _photoUrls is not null)
            Post(new { type = "backgrounds", urls = _photoUrls });
    }

    // Windows raises its change on a thread-pool thread; the page is posted to from the window's thread.
    private void PostNetwork()
    {
        _network ??= new NetworkWatcher(_networkSource = new WindowsNetworkSource(),
            message => Dispatcher.InvokeAsync(() => Post(message)), _timing);
        _network.PostCurrent();
    }

    // The fetch runs off the window's thread and the reply is posted from it. The log names the outcome, never the place,
    // and only when it differs from the last one: during an outage the page asks every couple of minutes.
    private async Task AnswerBackupAsync(Coordinates place)
    {
        try
        {
            var result = await Task.Run(() => _metNorway!.GetAsync(place, CancellationToken.None));
            if (result.Status != _lastBackupStatus)
                _timing.Mark("weather backup: met norway " + result.Status);
            _lastBackupStatus = result.Status;
            if (result.Ok && result.RawJson is not null)
            {
                using var raw = JsonDocument.Parse(result.RawJson);
                var reply = new { type = "weatherBackup", ok = true, raw = raw.RootElement.Clone(), fetchedAt = result.FetchedAtMs };
                await Dispatcher.InvokeAsync(() => Post(reply));
            }
            else
            {
                await Dispatcher.InvokeAsync(() => Post(new { type = "weatherBackup", ok = false, status = result.Status }));
            }
        }
        catch (Exception ex)
        {
            _timing.Mark("weather backup: failed: " + ex.Message);
        }
    }

    private void Post(object message)
    {
        try
        {
            var json = JsonSerializer.Serialize(message);
            HomeMessageLog("out", json);
            _webView?.CoreWebView2?.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            Log("Posting to the page failed: " + ex.Message);
        }
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Log($"WebView2 process failed: {e.ProcessFailedKind} {e.Reason}");
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            _pageReady = false;
            _webView?.CoreWebView2?.Reload();
        }
        else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            // The control is closed for good. Rebuild it after this event handler has returned.
            _pageReady = false;
            Dispatcher.InvokeAsync(RecoverWebViewAsync);
        }
    }

    // Recreates WebView2 in this process, up to 3 times in 5 minutes. After that the launcher exits with a
    // non-zero code and the scheduled task's watchdog starts a fresh one within a minute. The Home key hook
    // lives outside WebView2 and keeps working throughout.
    private async Task RecoverWebViewAsync()
    {
        if (_recovering)
            return;   // a recovery is already under way, and it starts from scratch anyway
        _recovering = true;
        try
        {
            await RecoverWebViewLoopAsync();
        }
        finally
        {
            _recovering = false;
        }
    }

    private async Task RecoverWebViewLoopAsync()
    {
        while (true)
        {
            if (!_webViewRecovery.TryUse())
            {
                Log($"WebView2 browser process ended again: {RetryBudget.WebViewRecoveryTries} tries in "
                    + $"{RetryBudget.WebViewRecoveryWindow.TotalMinutes:0} minutes used, exiting so the task starts a new launcher");
                _exiting = true;
                Application.Current.Shutdown(ExitWebViewLost);
                return;
            }
            Log($"WebView2 browser process ended: recreating it (try {_webViewRecovery.Used} of {RetryBudget.WebViewRecoveryTries})");
            DropWebView();
            if (await StartWebViewAsync())
            {
                Log("WebView2 recreated");
                return;
            }
        }
    }

    private void DropWebView()
    {
        if (_webView is not { } old)
            return;
        _webView = null;
        Root.Children.Remove(old);
        try
        {
            old.Dispose();
        }
        catch (Exception ex)
        {
            Log("Disposing the old WebView2 failed: " + ex.Message);
        }
    }

    private IntPtr KeyTestHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        var (text, stop) = KeyTestMessages.Describe(msg, wParam, lParam);
        if (text is null)
            return IntPtr.Zero;
        ShowMessage(text);
        _timing.Mark("keytest " + text.Replace('\n', ' '));
        handled = stop;
        // A handled WM_APPCOMMAND returns TRUE, so it is not passed on to the shell.
        return msg == KeyTestMessages.WM_APPCOMMAND && stop ? new IntPtr(1) : IntPtr.Zero;
    }

    private void ShowMessage(string text)
    {
        Message.Text = text;
        Message.Visibility = Visibility.Visible;
        if (_webView is not null)
            _webView.Visibility = Visibility.Collapsed;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose && !_exiting)
        {
            e.Cancel = true;
            Log("close ignored (start with --dev, or set AllowClose in launcher.json, to allow it)");
        }
    }

    private void Stop()
    {
        _timing.Mark("stop");
        _photoTimer?.Stop();
        _focusTimer?.Stop();
        _keepTimer?.Stop();
        _cleanupTimer?.Stop();
        _keyFlushTimer?.Stop();
        _mouseWatch?.Dispose();
        _screenWatch?.Dispose();
        _probe?.Dispose();
        _displayProbe?.Dispose();
        _network?.Dispose();
        _networkSource?.Dispose();
        // The phone remote goes before the hook: a press already queued to this thread then finds no presser,
        // rather than reaching the shell with no hook (the Rii's Home is Browser Home, which opens a browser).
        _presser = null;
        // Not waited for: the listener frees its port before DisposeAsync first waits, and waiting here, on the
        // thread its handlers queue work to, could hang the close. The connections end with the process.
        _ = _remote?.DisposeAsync().AsTask();
        _hook?.Dispose();
        _rawMouse?.Dispose();
        _webView?.Dispose();
        StopVerbose();
    }

    // Last in Stop, so every part's closing line still reaches the verbose log: the recording cancelled (waited for only
    // until Windows has the request, at most 2 s; the answer is not waited for), a held key's count, then the log closed.
    private void StopVerbose()
    {
        try
        {
            if (_trace is { } trace && _config.Verbose.Trace)
                trace.CancelAsync().Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Log("trace: cancel at the close failed: " + ex.GetType().Name);
        }
        if (_keyFolder?.End() is { } run)
            _verbose?.Write("keys", run);
        _verbose?.Dispose();
    }

    private static bool IsHomePage(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host == HomeHost;

    // A pointer park or air mouse line: the normal log as always, and the verbose log's pointer part when it is on.
    private void PointerLog(string message)
    {
        Log(message);
        if (_config.Verbose.Pointer)
            _verbose?.Write("pointer", message);
    }

    private void StartVerboseKeys()
    {
        if (_hook is not { } hook || _verbose is not { } verbose || !_config.Verbose.Keys)
            return;
        var folder = _keyFolder = new RepeatFolder();
        var handle = new WindowInteropHelper(this).Handle;
        hook.KeyEvent += (vk, down, injected, swallowed) =>
        {
            try
            {
                var key = LogRedact.KeyName(vk) + (down ? " down" : " up") + (injected ? ", injected" : "") + (swallowed ? ", kept from the app" : "");
                var line = folder.Add(key, DateTime.UtcNow);
                if (folder.Finished is { } run)
                    verbose.Write("keys", run);
                if (line is not null)
                    verbose.Write("keys", $"{line}; {_switcher?.CurrentAppId ?? "home"}; {_windows.Keyboard(handle)}");
            }
            catch (Exception ex)
            {
                Log("verbose: keys line failed: " + ex.GetType().Name);
            }
        };
        // A held key's count is written within about a second of its last repeat.
        _keyFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _keyFlushTimer.Tick += (_, _) =>
        {
            if (folder.Flush(DateTime.UtcNow) is { } run)
                verbose.Write("keys", run);
        };
        _keyFlushTimer.Start();
        hook.ReportAll = true;
    }

    private void StartVerbosePointer()
    {
        if (_verbose is not { } verbose || !_config.Verbose.Pointer)
            return;
        try
        {
            var watch = _mouseWatch = new MouseWatch();
            watch.Line += line => verbose.Write("pointer", line);
        }
        catch (Exception ex)
        {
            Log("verbose: pointer part stopped: " + ex.Message);
        }
    }

    // The sink an app view writes its verbose lines to: part "page <id>" or "messages <id>", each only when its setting
    // is on. Null (no verbose work in the view at all) when neither is.
    private Action<string>? AppVerbose(string id)
    {
        var verbose = _verbose;
        var settings = _config.Verbose;
        if (verbose is null || !(settings.Pages || settings.Messages || settings.Video))
            return null;
        return line =>
        {
            var space = line.IndexOf(' ');
            var kind = line[..space];
            if (kind == "page" ? settings.Pages : kind == "messages" ? settings.Messages : kind == "video" && settings.Video)
                verbose.Write(kind + " " + id, line[(space + 1)..]);
        };
    }

    // Copies the composed picture of the launcher's screen twice a second, off this thread, and logs black spells.
    private void StartVerboseScreen()
    {
        if (_verbose is not { } verbose || !_config.Verbose.Screen)
            return;
        try
        {
            var watch = new ScreenWatch(new DuplicationCopier(), new WindowInteropHelper(this).Handle, ScreenFrontNow,
                text => verbose.Write("screen", text), Log, Path.Combine(DataFolder, "verbose", "screens"));
            if (_trace is not null && _config.Verbose.Trace)
                watch.Changed += change => Dispatcher.InvokeAsync(() => OnBlackChange(change));
            watch.Start();
            _screenWatch = watch;
        }
        catch (Exception ex)
        {
            Log("verbose: screen part not started: " + ex.Message);
        }
    }

    // The Windows trace: the elevated task keeps it in memory from now, and a black spell, a quiet key or a mark saves it.
    // Made whenever verbose logging is on, so a quiet key or a mark still logs its line with Trace off (TraceRecorder.AtStart).
    private void StartVerboseTrace()
    {
        var verbose = _verbose;
        (_trace, _) = TraceRecorder.AtStart(new SchtasksTraceTasks(), Path.Combine(DataFolder, "verbose", "traces"),
            TraceRecorder.OutputFolder, verbose is not null, _config.Verbose.Trace, text =>
            {
                Log("trace: " + text);
                verbose?.Write("trace", text);
            });
    }

    // Saves the trace for a trigger, with a thumbnail of the screen now from the screen part when it runs. Never waits
    // on this thread: the save runs on its own and gives "saved", "busy", "limit", "off" or "failed: why".
    private Task<string> SaveTraceAsync(TraceReason reason, string? why = null)
    {
        var name = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + TraceTriggers.Name(reason) + ".jpg";
        // A mark keeps its thumbnail even with Trace off; the other triggers only run with it on.
        if (_trace is not { } trace)
        {
            if (reason == TraceReason.Mark)
                _screenWatch?.SaveThumbnail(Path.Combine(DataFolder, "verbose", "screens", name));
            return Task.FromResult("off");
        }
        var thumbnail = _screenWatch?.SaveThumbnail(Path.Combine(DataFolder, "verbose", "screens", name)) == true
            ? "thumbnail " + name
            : "no thumbnail (screen part off)";
        return trace.SaveAsync(reason, why is null ? thumbnail : why + "; " + thumbnail);
    }

    // A black spell's trace is saved once it has lasted BlackSpellSave.After, so its onset is in the trace, and only
    // while the app in front plays a video: black with the sound going on is the fault, a loading page is not.
    private async Task OnBlackChange(BlackChange change)
    {
        try
        {
            if (_blackSave.Changed(change, DateTime.UtcNow) is not { } due)
                return;
            await Task.Delay(due.Wait);
            var id = _switcher?.CurrentAppId;
            var playing = id is not null && _switcher!.Views.OfType<WebAppView>().FirstOrDefault(v => v.Id == id) is { VideoPlaying: true };
            switch (_blackSave.Due(due.Spell, playing))
            {
                case BlackDue.Save:
                    await SaveTraceAsync(TraceReason.Black);
                    break;
                case BlackDue.NoVideo:
                    _verbose?.Write("trace", $"black spell not saved: no video playing in {id ?? "home"}");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log("trace: black spell save failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    // The first key-down after QuietSeconds without a key, while the app in front plays a video, saves the trace: a key
    // often brings the picture back, and the trace still holds the minute before it. The start counts as the last key.
    private void StartVerboseQuietKey()
    {
        if (_hook is not { } hook || _trace is null || !_config.Verbose.TraceOnQuietKey)
            return;
        var settings = _config.Verbose;
        if (TraceTriggers.QuietKeyProblem(settings.TraceOnQuietKey, settings.Video, settings.Pages, settings.Screen) is { } problem)
            _verbose?.Write("trace", problem);
        var quietSeconds = _config.Verbose.QuietSeconds;
        var lastKey = DateTime.UtcNow;
        hook.KeyEvent += (vk, down, injected, swallowed) =>
        {
            if (!down)
                return;
            try
            {
                var at = DateTime.UtcNow;
                var id = _switcher?.CurrentAppId;
                var playing = id is not null && _switcher!.Views.OfType<WebAppView>().FirstOrDefault(v => v.Id == id) is { VideoPlaying: true };
                var quiet = TraceTriggers.IsQuietKey(at, lastKey, playing, quietSeconds);
                var since = at - lastKey;
                lastKey = at;
                if (quiet)
                    _ = SaveTraceAsync(TraceReason.QuietKey, $"{since.TotalSeconds:0} s without a key, {id} playing");
            }
            catch (Exception ex)
            {
                Log("trace: quiet key check failed: " + ex.GetType().Name);
            }
        };
        hook.ReportAll = true;
    }

    // Called on the screen watch's thread at a change: what is in front, read on this thread, waited for up to 1 s.
    private ScreenFront ScreenFrontNow() => Dispatcher.Invoke(() =>
    {
        var id = _switcher?.CurrentAppId;
        var view = id is null ? null : _switcher!.Views.OfType<WebAppView>().FirstOrDefault(v => v.Id == id);
        return new ScreenFront(id ?? "home", view?.LastVideoTick, view?.AskedHardwareDrm ?? false);
    }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(1)) ?? new ScreenFront("unknown", null, false);

    // Messages between the host and the home page, with the page's coordinates and addresses cut as for any app.
    private void HomeMessageLog(string direction, string json)
    {
        if (_verbose is { } verbose && _config.Verbose.Messages)
            verbose.Write("messages home", direction + " " + LogRedact.Message(json));
    }

    private void Log(string message) => _timing.Mark("log " + message);
}
