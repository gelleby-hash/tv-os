using System.Text.RegularExpressions;
using TvLauncher.Diagnostics;

namespace TvLauncher.Apps;

/// <summary>
/// What one app view writes to the verbose log. Each line reaches the sink tagged "page " or "messages ", so the
/// owner of the sink can keep the two kinds apart; all lines share one <see cref="RateLimit"/>, and when lines were
/// refused the next one is preceded by "N lines dropped". Never throws.
/// </summary>
internal sealed class ViewVerbose
{
    public const int ConsoleMax = 300;

    private static readonly Regex Address = new(@"https?://\S+", RegexOptions.Compiled);

    private readonly Action<string> _sink;
    private readonly Func<DateTime> _now;
    private readonly RateLimit _limit = new();
    private readonly object _gate = new();

    private ViewVerbose(Action<string> sink, Func<DateTime> now)
    {
        _sink = sink;
        _now = now;
    }

    /// <summary>Null when there is no sink: the view then adds no handlers and no DevTools subscriptions.</summary>
    public static ViewVerbose? Create(Action<string>? sink, Func<DateTime>? now = null) =>
        sink is null ? null : new ViewVerbose(sink, now ?? (() => DateTime.UtcNow));

    public static string NavigationStarted(string uri) => "navigation started " + LogRedact.Address(uri);

    public static string NavigationFinished(bool success, string status, int http) =>
        $"navigation finished: success {success}, {status}, HTTP {http}";

    /// <summary>A console text with its web addresses cut to scheme, host and path, then cut to <see cref="ConsoleMax"/>.</summary>
    public static string ConsoleText(string? text)
    {
        var clean = Address.Replace(text ?? "", m => LogRedact.Address(m.Value));
        return clean.Length > ConsoleMax ? clean[..ConsoleMax] + "..." : clean;
    }

    public void Page(string text) => Emit("page ", text);

    /// <summary>A message to or from the page; <paramref name="direction"/> is "in" or "out".</summary>
    public void Message(string direction, string json) => Emit("messages ", direction + " " + LogRedact.Message(json));

    private void Emit(string tag, string text)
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
            _sink(tag + text);
        }
        catch (Exception)
        {
            // The verbose log must never hurt the view.
        }
    }
}
