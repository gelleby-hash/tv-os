using System.Globalization;
using TvLauncher.Config;

namespace TvLauncher.Apps;

/// <summary>Where a restart of one app stands (<see cref="AppSwitcher.RestartAppAsync"/>).</summary>
public enum RestartState { Restarting, Restarted, Forced, Failed, NotRunning, Busy }

/// <summary>
/// Decides which app view is in front when the viewer picks a tile or presses Home. Each app is a view in the
/// launcher's window, made on first pick and kept loaded while hidden, so picking it again returns to the
/// same spot. A view is also closed on demand (<see cref="CloseAppAsync"/>, when the Apps panel hides the app or
/// changes its version). Leaving an app pauses it through its own player; coming back never presses a key or plays.
/// </summary>
/// <param name="createView">Makes an app's view; called once per app, and again only if the view's browser process ended.</param>
/// <param name="log">Receives the pause outcomes and failures so the host can write them to its log; may be called from a thread-pool thread.</param>
/// <param name="pauseTimeout">How long to wait for the app being left to pause (default <see cref="DefaultPauseTimeout"/>).</param>
/// <param name="chosen">The version of an app to make a view with (read when a view is made; an open view keeps its own); the app's first version when absent.</param>
/// <param name="openProgram">Opens a program app (an entry with <c>Program</c>), after the app in front was left; it makes no view.</param>
/// <param name="cancelProgramOpen">Cancels a program app's open still waiting for its window; called by every pick and Home before they wait their turn.</param>
public sealed class AppSwitcher(
    LauncherConfig config,
    Func<AppEntry, Task<IAppView>> createView,
    Action showHome,
    Action hideHome,
    Action<string>? log = null,
    TimeProvider? time = null,
    TimeSpan? pauseTimeout = null,
    Func<string, AppEntry>? chosen = null,
    Func<AppEntry, Task>? openProgram = null,
    Action? cancelProgramOpen = null)
{
    /// <summary>The longest Home or another app waits for the app being left to pause.</summary>
    public static readonly TimeSpan DefaultPauseTimeout = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _pauseTimeout = pauseTimeout ?? DefaultPauseTimeout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, IAppView> _views = new();
    // The entry each view was made with. Back and the pause use it, not what `chosen` says now: a view that was
    // made as one version is left, and paused, as that version until it is closed.
    private readonly Dictionary<string, AppEntry> _entries = new();
    // Each pick and Home takes the next number before waiting its turn: the latest request wins, so a pick overtaken
    // while it waited does nothing (a second OK on a program app, then Home, during the wait for its window).
    private long _requests;
    // Apps whose view was closed by a restart and whose browser has not ended yet; locked, since the wait runs
    // without the gate and its end may come on a thread-pool thread.
    private readonly HashSet<string> _restarting = new();

    /// <summary>Raised as a restart goes (the app's id and its state), and with <see cref="RestartState.Busy"/> when a
    /// restart or a pick is refused because the app is still restarting. May be raised on a thread-pool thread.</summary>
    public event Action<string, RestartState>? RestartChanged;

    /// <summary>Whether the app's restart is waiting for its browser to end.</summary>
    public bool IsRestarting(string appId)
    {
        lock (_restarting)
            return _restarting.Contains(appId);
    }

    /// <summary>The app currently in front, or null on the home screen (or the desktop and VLC, which are not apps).</summary>
    public string? CurrentAppId { get; private set; }

    /// <summary>The app views made so far, one per app, whether in front or hidden.</summary>
    public IReadOnlyCollection<IAppView> Views => _views.Values.ToList();

    public async Task OpenAsync(string appId)
    {
        var entry = Find(appId);
        var request = Interlocked.Increment(ref _requests);
        // A program open waiting for its window holds the turn; it is cancelled so this request gets it.
        cancelProgramOpen?.Invoke();
        await _gate.WaitAsync();
        try
        {
            if (Interlocked.Read(ref _requests) != request)
            {
                log?.Invoke($"open {appId}: dropped, a later pick or Home came first");
                return;
            }
            if (CurrentAppId == appId)
                return;
            if (IsRestarting(appId))
            {
                RefuseRestarting(appId);
                return;
            }
            await LeaveAsync();
            // A program app (Plex HTPC) has no view: the launcher steps aside for it, so no app is in front here.
            if (entry.IsProgram && openProgram is not null)
            {
                await openProgram(entry);
                return;
            }
            var view = await ViewForAsync(entry);
            hideHome();
            view.Show();
            CurrentAppId = appId;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Takes the app's view out for good, so the next pick makes a new one (after its version changed, or the app
    /// was hidden). An app in front goes home first, pausing as usual. Nothing if the app has no view.
    /// </summary>
    public async Task CloseAppAsync(string appId)
    {
        await _gate.WaitAsync();
        try
        {
            if (CurrentAppId == appId)
                await LeaveAndShowHomeAsync();
            if (!_views.TryGetValue(appId, out var view))
                return;
            view.Close();
            _views.Remove(appId);
            _entries.Remove(appId);
            log?.Invoke($"view {appId}: closed");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Restarts one app from the Apps panel (2026-12-12): its view is closed, an app in front going home first, and
    /// the app's browser is waited for, ended by force after <see cref="BrowserEnd.ForceAfter"/>, so the next pick
    /// starts it afresh in the same profile. The wait holds no turn: Home and other apps work meanwhile, while a pick
    /// or a second restart of this app is refused as <see cref="RestartState.Busy"/>. Never throws.
    /// </summary>
    public async Task RestartAppAsync(string appId)
    {
        IAppView? view;
        try
        {
            await _gate.WaitAsync();
            try
            {
                if (IsRestarting(appId))
                {
                    RefuseRestarting(appId);
                    return;
                }
                if (!_views.TryGetValue(appId, out view))
                {
                    RestartChanged?.Invoke(appId, RestartState.NotRunning);
                    return;
                }
                if (CurrentAppId == appId)
                    await LeaveAndShowHomeAsync();
                _views.Remove(appId);
                _entries.Remove(appId);
                lock (_restarting)
                    _restarting.Add(appId);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"restart {appId}: failed: {ex.Message}");
            RestartChanged?.Invoke(appId, RestartState.Failed);
            return;
        }

        RestartState state;
        try
        {
            RestartChanged?.Invoke(appId, RestartState.Restarting);
            log?.Invoke($"restart {appId}: closed");
            var end = await view.EndAsync();
            (state, var line) = end.Kind switch
            {
                ViewEndKind.Exited => (RestartState.Restarted,
                    $"browser exited after {end.Took.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s"),
                ViewEndKind.Forced => (RestartState.Forced,
                    $"browser still running after {BrowserEnd.ForceAfter.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s, ended by force"),
                ViewEndKind.Hung => (RestartState.Forced, "browser did not answer, ended by force"),
                _ => (RestartState.Failed, $"failed: {end.Error}"),
            };
            log?.Invoke($"restart {appId}: {line}");
        }
        catch (Exception ex)
        {
            log?.Invoke($"restart {appId}: failed: {ex.Message}");
            state = RestartState.Failed;
        }
        finally
        {
            lock (_restarting)
                _restarting.Remove(appId);
        }
        RestartChanged?.Invoke(appId, state);
    }

    // A pick or a second restart of an app still restarting.
    private void RefuseRestarting(string appId)
    {
        log?.Invoke($"restart {appId}: refused, still restarting");
        RestartChanged?.Invoke(appId, RestartState.Busy);
    }

    /// <summary>Always goes home, after any request already under way; a pick still waiting its turn is dropped.</summary>
    public async Task GoHomeAsync()
    {
        Interlocked.Increment(ref _requests);
        cancelProgramOpen?.Invoke();
        await _gate.WaitAsync();
        try
        {
            await LeaveAndShowHomeAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Gives the app in front the keyboard again, after its page lost it. Disney+ sometimes drops the keyboard
    /// focus during its first load (seen 2026-10-30: no window focused, the remote's arrows and OK dead until a
    /// mouse click). Nothing on the home screen, while a switch is under way (it focuses the app it shows), or
    /// when the view has no page to focus.
    /// </summary>
    public void RestoreFocus()
    {
        if (_gate.CurrentCount == 0 || CurrentAppId is not { } id || !_views.TryGetValue(id, out var view))
            return;
        if (view.IsAlive && !view.LoadFailed)
            view.RestoreFocus();
    }

    /// <summary>
    /// The remote's Back key, pressed while an app is in front. A <see cref="BackMode.History"/> app goes back
    /// through its history, and home once it has none. A <see cref="BackMode.Page"/> app gets Escape and handles
    /// Back itself, however far back it is: only Home, or the page asking to close, leaves it. An app with a
    /// <c>BackPage</c> (Netflix's "Who's watching?", owner 2026-11-21) opens it once no history is left, and leaves
    /// while it shows (<c>BackPageMark</c>). In an app with <c>PlayerBack</c>, Back with its player open presses that
    /// player button (Plex's Close Player); while what <c>BackEscape</c> names shows (Plex's open list), Back presses
    /// Escape instead. Nothing on the home screen.
    /// </summary>
    public async Task BackAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (CurrentAppId is not { } id)
                return;
            var view = _views[id];
            var entry = _entries[id];
            if (entry.Back == BackMode.Page)
                await PressEscapeAsync(view);
            else if (entry.PlayerEscape && await InPlayerAsync(view))
                await PressEscapeAsync(view);
            else if (entry.BackEscape is { } open && await ShowsAsync(view, open))
                await PressEscapeAsync(view);
            else if (entry.PlayerBack is { } close && await PressPlayerButtonAsync(view, close))
            {
                // Pressed in the player (Plex's Close Player): the page stays where it is.
            }
            else if (entry.BackPageMark is { } mark && await ShowsAsync(view, mark))
                await LeaveAndShowHomeAsync();
            else if (view.CanGoBack)
                view.GoBack();
            else if (entry.BackPage is { } page)
                view.OpenInPlace(page);
            else
                await LeaveAndShowHomeAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Whether the app in front presses its own next-episode button for the remote's next key (<c>NextButton</c>).</summary>
    public bool AppTakesNextKey => CurrentAppId is { } id && _entries[id].NextButton is not null;

    /// <summary>
    /// The remote's next key, pressed while an app with <c>NextButton</c> is in front: its player's button for the next
    /// episode (Prime Video, 2026-11-15). Nothing on the home screen, outside the player, or in another app.
    /// </summary>
    public async Task NextAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (CurrentAppId is not { } id || _entries[id].NextButton is not { } label)
                return;
            await _views[id].PressPlayerButtonAsync(label).WaitAsync(_pauseTimeout, _time);
        }
        catch (TimeoutException)
        {
            log?.Invoke("next: timed out");
        }
        finally
        {
            _gate.Release();
        }
    }

    // Whether a player layer is open, capped like a key press: a hung page answers no, and Back goes on as before.
    // A page that does not answer in time does not show it: Back then goes on as without a BackPageMark.
    private async Task<bool> ShowsAsync(IAppView view, string selector)
    {
        try
        {
            return await view.ShowsAsync(selector).WaitAsync(_pauseTimeout, _time);
        }
        catch (TimeoutException)
        {
            log?.Invoke($"back {view.Id}: the page check timed out");
            return false;
        }
    }

    // Presses the player's button for Back (PlayerBack), capped like a key press: false with no player open, or when the
    // page does not answer in time, and Back goes on as before.
    private async Task<bool> PressPlayerButtonAsync(IAppView view, string label)
    {
        try
        {
            return await view.PressPlayerButtonAsync(label).WaitAsync(_pauseTimeout, _time);
        }
        catch (TimeoutException)
        {
            log?.Invoke($"back {view.Id}: the player button timed out");
            return false;
        }
    }

    private async Task<bool> InPlayerAsync(IAppView view)
    {
        try
        {
            return await view.InPlayerAsync().WaitAsync(_pauseTimeout, _time);
        }
        catch (TimeoutException)
        {
            log?.Invoke($"back {view.Id}: the player check timed out");
            return false;
        }
    }

    /// <summary>The remote's 3-lines key, pressed while an app is in front: the item menu in its page. Nothing on the home screen.</summary>
    public async Task MenuAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (CurrentAppId is { } id)
                await _views[id].OpenItemMenuAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    // Capped like the pause in LeaveAsync: a key press never returns on a hung page, and this runs inside the
    // lock that Home needs.
    private async Task PressEscapeAsync(IAppView view)
    {
        try
        {
            await view.PressKeyAsync(AppKey.Escape).WaitAsync(_pauseTimeout, _time);
        }
        catch (TimeoutException)
        {
            log?.Invoke($"back {view.Id}: timed out");
        }
    }

    private async Task LeaveAndShowHomeAsync()
    {
        await LeaveAsync();
        showHome();
    }

    // Pauses the app in front through its player, then hides it. A failed or hung pause is logged and never
    // stops Home from showing or the next app from opening.
    private async Task LeaveAsync()
    {
        if (CurrentAppId is not { } id)
            return;
        var view = _views[id];
        CurrentAppId = null;
        // Not disposed: the abandoned pause may still check its token after this method has returned.
        var abandon = new CancellationTokenSource();
        var app = _entries[id];
        var pause = PlayerPause.PauseAsync(view, app.DirectPauseFallback, _time, cancellationToken: abandon.Token, pauseButton: app.PauseButton);
        try
        {
            // WaitAsync caps the whole pause, including a first read or key press that never returns (a hung page).
            var outcome = await pause.WaitAsync(_pauseTimeout, _time);
            log?.Invoke($"pause {id}: {outcome}");
        }
        catch (TimeoutException) when (!pause.IsCompleted)
        {
            log?.Invoke($"pause {id}: timed out");
            // The pause is told to send nothing more (a late, stale "playing" must not press Space, a toggle) and
            // is not waited for. How it ends is logged, so a later failure is never an unobserved exception.
            abandon.Cancel();
            _ = pause.ContinueWith(
                t => log?.Invoke(t.Status switch
                {
                    TaskStatus.Faulted => $"pause {id} failed after timing out: {t.Exception!.InnerException?.Message}",
                    TaskStatus.Canceled => $"pause {id}: stopped after timing out",
                    _ => $"pause {id}: {t.Result} after timing out",
                }),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            log?.Invoke($"pause {id} failed: {ex.Message}");
        }

        try
        {
            view.Hide();
        }
        catch (Exception ex)
        {
            // For example a WebView2 controller whose browser process died. Home or the next app still shows.
            log?.Invoke($"hide {id} failed: {ex.Message}");
        }
    }

    // The app's view, reused once made. A view whose browser process ended is replaced; one whose page
    // did not load is loaded again.
    private async Task<IAppView> ViewForAsync(AppEntry entry)
    {
        if (_views.TryGetValue(entry.Id, out var view))
        {
            if (view.IsAlive)
            {
                if (view.LoadFailed)
                    view.Reload();
                return view;
            }
            log?.Invoke($"view {entry.Id} ended: making a new one");
            _views.Remove(entry.Id);
            _entries.Remove(entry.Id);
        }

        view = await createView(entry);
        view.CloseRequested += () => _ = CloseAsync(view);
        _views[entry.Id] = view;
        _entries[entry.Id] = entry;
        return view;
    }

    // The page asked to close (YouTube's "Exit YouTube?" answered yes, Channel 4's TV app emptying its page): home, if
    // that page is in front. The page is then gone for good, so its view is closed and the next open loads the app
    // afresh in the same profile; a kept view showed Channel 4's dark page again (owner, 2026-11-02).
    // Raised from a view's event handler, so a failure is logged, never thrown.
    private async Task CloseAsync(IAppView view)
    {
        try
        {
            await _gate.WaitAsync();
            try
            {
                if (CurrentAppId is { } id && ReferenceEquals(_views[id], view))
                {
                    await LeaveAndShowHomeAsync();
                    _views.Remove(id);
                    _entries.Remove(id);
                    view.Close();
                    log?.Invoke($"view {id}: closed after its page asked to close");
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"closing {view.Id} failed: {ex.Message}");
        }
    }

    private AppEntry Find(string appId) =>
        config.Apps.Any(a => a.Id == appId)
            ? chosen?.Invoke(appId) ?? config.Apps.First(a => a.Id == appId).Default
            : throw new ArgumentException($"No app with Id '{appId}' in the configuration.", nameof(appId));
}
