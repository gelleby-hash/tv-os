using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TvLauncher.Apps;

/// <summary>
/// Reads what <see cref="PageScripts.VerboseReport"/> posts from an app page. Video events, ticks and the DRM asked
/// go to the verbose log as video lines, visibility, fullscreen and focus as page lines, each through the view's own
/// limit. The hardware DRM flag and the last tick are kept whether or not anything is logged. Only numbers, flags
/// and a few known words are written; the page's own text appears only as a key system or robustness string, cut
/// and cleaned. Never throws.
/// </summary>
internal sealed class PageReport
{
    public const int MessageMax = 4096;
    private const string HardwareKeySystem = "com.microsoft.playready.recommendation.3000";

    private static readonly HashSet<string> VideoEvents =
        ["play", "pause", "playing", "waiting", "stalled", "error", "resize", "emptied", "ended", "found"];

    private static readonly Regex Unsafe = new(@"[^A-Za-z0-9._\-]", RegexOptions.Compiled);

    private static readonly TimeSpan PlayingWithin = TimeSpan.FromSeconds(2);

    private readonly ViewVerbose? _verbose;
    private readonly Func<DateTime> _now;
    private readonly Func<string>? _sound;
    private readonly object _gate = new();
    private string? _lastTick;
    private DateTime? _lastPlayingTick;
    private bool _askedHardwareDrm;

    /// <param name="sound">Reads the playback device's sound level for each tick (the launcher passes
    /// SoundMeter.Read); asked only while video lines are logged.</param>
    public PageReport(ViewVerbose? verbose, Func<DateTime>? now = null, Func<string>? sound = null)
    {
        _verbose = verbose;
        _now = now ?? (() => DateTime.UtcNow);
        _sound = sound;
    }

    /// <summary>True once the page asked for PlayReady SL3000 or a Widevine robustness of HW_SECURE_*.</summary>
    public bool AskedHardwareDrm
    {
        get { lock (_gate) return _askedHardwareDrm; }
    }

    /// <summary>The last tick's line text; null before any.</summary>
    public string? LastVideoTick
    {
        get { lock (_gate) return _lastTick; }
    }

    /// <summary>A tick arrived within the last 2 s with paused false.</summary>
    public bool VideoPlaying
    {
        get
        {
            lock (_gate)
                return _lastPlayingTick is { } at && _now() - at <= PlayingWithin;
        }
    }

    /// <summary>True when <paramref name="json"/> was one of the script's messages (read or not), so the caller leaves it alone.</summary>
    public bool Handle(string json)
    {
        if (!json.Contains("\"tvVerbose\"", StringComparison.Ordinal))
            return false;
        try
        {
            if (json.Length > MessageMax)
                return true;
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("tvVerbose", out var m) || m.ValueKind != JsonValueKind.Object)
                return true;
            if (!m.TryGetProperty("kind", out var kindElement) || kindElement.ValueKind != JsonValueKind.String)
                return true;
            switch (kindElement.GetString())
            {
                case "video":
                    OnVideo(m);
                    break;
                case "videoTick":
                    OnTick(m);
                    break;
                case "drm":
                    OnDrm(m);
                    break;
                case "visibility":
                    _verbose?.Page("visibility " + (Flag(m, "hidden") == "true" ? "hidden" : "visible"));
                    break;
                case "fullscreen":
                    _verbose?.Page("fullscreen " + (Flag(m, "on") == "true" ? "on" : "off"));
                    break;
                case "focus":
                    _verbose?.Page("focus " + (Flag(m, "focused") == "true" ? "gained" : "lost"));
                    break;
            }
        }
        catch (Exception)
        {
            // A report that cannot be read is not worth a line.
        }
        return true;
    }

    private void OnVideo(JsonElement m)
    {
        var name = m.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        if (name is null || !VideoEvents.Contains(name) || _verbose is not { WantsVideo: true })
            return;
        var text = $"{(name == "found" ? "found playing" : name)} #{Num(m, "index")} {Num(m, "w")}x{Num(m, "h")} at {Num(m, "time")} s";
        if (name == "error" && Num(m, "code") != "-")
            text += " code " + Num(m, "code");
        _verbose.Video(text);
    }

    private void OnTick(JsonElement m)
    {
        var paused = Flag(m, "paused");
        var text = $"tick #{Num(m, "index")} at {Num(m, "time")} s, paused {paused}, ready {Num(m, "ready")}, " +
                   $"{Num(m, "w")}x{Num(m, "h")}, shown {Num(m, "shown")}, dropped {Num(m, "dropped")}, rate {Num(m, "rate")}, focus {Flag(m, "focus")}";
        if (Ranges(m) is { } buffered)
            text += ", buffered " + buffered;
        // A video that says it plays while its clock stands still and the sound level stays at 0 points at Windows'
        // sound output rather than the page.
        if (_sound is not null && _verbose is { WantsVideo: true })
            text += ", sound " + _sound();
        lock (_gate)
        {
            _lastTick = text;
            if (paused == "false")
                _lastPlayingTick = _now();
        }
        _verbose?.Video(text);
    }

    private void OnDrm(JsonElement m)
    {
        var keySystem = m.TryGetProperty("keySystem", out var k) && k.ValueKind == JsonValueKind.String ? Clean(k.GetString()) : "-";
        var robustness = new List<string>();
        if (m.TryGetProperty("robustness", out var r) && r.ValueKind == JsonValueKind.Array)
            foreach (var item in r.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && robustness.Count < 8)
                    robustness.Add(Clean(item.GetString()));
        var hardware = keySystem.StartsWith(HardwareKeySystem, StringComparison.OrdinalIgnoreCase)
            || (keySystem.StartsWith("com.widevine", StringComparison.OrdinalIgnoreCase)
                && robustness.Any(x => x.StartsWith("HW_SECURE", StringComparison.Ordinal)));
        if (hardware)
            lock (_gate)
                _askedHardwareDrm = true;
        _verbose?.Video($"drm {keySystem} robustness {(robustness.Count == 0 ? "-" : string.Join(',', robustness))}");
    }

    // The page's own words: cut and stripped to letters, digits and . _ -.
    private static string Clean(string? text)
    {
        text ??= "";
        return Unsafe.Replace(text.Length > 80 ? text[..80] : text, "?");
    }

    private static string Num(JsonElement m, string name) =>
        m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
            ? d.ToString("0.###", CultureInfo.InvariantCulture)
            : "-";

    // The video's buffered ranges as "start-end start-end", "none" for an empty list, null when absent or not a list.
    // Only pairs of two numbers are kept, at most 8.
    private static string? Ranges(JsonElement m)
    {
        if (!m.TryGetProperty("buffered", out var b) || b.ValueKind != JsonValueKind.Array)
            return null;
        var ranges = new List<string>();
        foreach (var r in b.EnumerateArray())
        {
            if (ranges.Count == 8)
                break;
            if (r.ValueKind != JsonValueKind.Array || r.GetArrayLength() != 2
                || r[0].ValueKind != JsonValueKind.Number || r[1].ValueKind != JsonValueKind.Number)
                continue;
            ranges.Add(r[0].GetDouble().ToString("0.###", CultureInfo.InvariantCulture) + "-"
                       + r[1].GetDouble().ToString("0.###", CultureInfo.InvariantCulture));
        }
        return ranges.Count == 0 ? (b.GetArrayLength() == 0 ? "none" : null) : string.Join(' ', ranges);
    }

    private static string Flag(JsonElement m, string name) =>
        m.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? (v.ValueKind == JsonValueKind.True ? "true" : "false")
            : "-";
}
