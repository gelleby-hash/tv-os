using System.Text.RegularExpressions;
using TvLauncher.Diagnostics;

namespace TvLauncher.Apps;

/// <summary>
/// What one app view writes to the verbose log. Each line reaches the sink tagged "page ", "messages " or "video ", so the
/// owner of the sink can keep the two kinds apart; all lines share one <see cref="RateLimit"/>, and when lines were
/// refused the next one is preceded by "N lines dropped". Never throws.
/// </summary>
internal sealed class ViewVerbose
{
    public const int ConsoleMax = 300;

    private static readonly Regex Address = new(@"https?://\S+", RegexOptions.Compiled);
    private static readonly Regex Query = new(@"[?#][^\s'""]+", RegexOptions.Compiled);

    private readonly Action<string> _sink;
    private readonly bool _pages;
    private readonly bool _messages;
    private readonly bool _video;
    private readonly Func<string, string> _redact;
    private readonly Func<DateTime> _now;
    private readonly RateLimit _limit = new();
    private readonly object _gate = new();

    private ViewVerbose(Action<string> sink, bool pages, bool messages, bool video, Func<DateTime> now, Func<string, string> redact)
    {
        _redact = redact;
        _sink = sink;
        _pages = pages;
        _messages = messages;
        _video = video;
        _now = now;
    }

    /// <summary>Null when there is no sink or neither kind is wanted: the view then adds no handlers and no DevTools subscriptions.</summary>
    public static ViewVerbose? Create(Action<string>? sink, bool pages = true, bool messages = true, Func<DateTime>? now = null, Func<string, string>? redact = null, bool video = false) =>
        sink is null || !(pages || messages || video) ? null : new ViewVerbose(sink, pages, messages, video, now ?? (() => DateTime.UtcNow), redact ?? (json => LogRedact.Message(json)));

    public bool WantsPages => _pages;

    public bool WantsMessages => _messages;

    public bool WantsVideo => _video;

    public static string NavigationStarted(string uri) => "navigation started " + LogRedact.Address(uri);

    public static string NavigationFinished(bool success, string status, int http) =>
        $"navigation finished: success {success}, {status}, HTTP {http}";

    /// <summary>A console text with its web addresses cut to scheme, host and path, then cut to <see cref="ConsoleMax"/>.</summary>
    public static string ConsoleText(string? text)
    {
        var clean = Address.Replace(text ?? "", m => LogRedact.Address(m.Value));
        // Any other scheme (wss:, blob:, data:) and relative addresses: nothing from a ? or # on.
        clean = Query.Replace(clean, "");
        return clean.Length > ConsoleMax ? clean[..ConsoleMax] + "..." : clean;
    }

    public void Page(string text)
    {
        if (_pages)
            Emit("page ", () => text);
    }

    /// <summary>A line about the page's videos or the DRM it asked for.</summary>
    public void Video(string text)
    {
        if (_video)
            Emit("video ", () => text);
    }

    /// <summary>A message to or from the page; <paramref name="direction"/> is "in" or "out".</summary>
    public void Message(string direction, string json)
    {
        if (_messages)
            Emit("messages ", () => direction + " " + _redact(json));
    }

    /// <summary>A message line that is not the message itself (the phone's sound: its kind and size only).</summary>
    public void MessageNote(string text)
    {
        if (_messages)
            Emit("messages ", () => text);
    }

    // The text is built only for a line the limit lets through.
    private void Emit(string tag, Func<string> text)
    {
        try
        {
            string? dropped = null;
            lock (_gate)
            {
                if (!_limit.Allow(_now()))
                    return;
                var count = _limit.TakeDropped();
                if (count > 0)
                    dropped = tag + count + " lines dropped";
            }
            if (dropped is not null)
                _sink(dropped);
            _sink(tag + text());
        }
        catch (Exception)
        {
            // The verbose log must never hurt the view.
        }
    }
}
