using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TvLauncher.Config;

/// <summary>What Back does inside an app.</summary>
public enum BackMode
{
    /// <summary>Back through the view's own history; home once there is none left.</summary>
    History,

    /// <summary>The page handles Back itself (YouTube's TV interface, which offers "Exit YouTube?").</summary>
    Page,
}

/// <summary>
/// One version of an app: a web page shown in its own view inside the launcher's window, or a Windows program
/// (<see cref="Program"/>, with no Url). Id and Name are the app's (views, logs and bridge messages go by them);
/// Icon is the version's own, else the app's.
/// </summary>
public sealed record AppEntry(
    string Id,
    string Name,
    string? Icon,
    string Url,
    string? UserAgent,
    string BrowserArgs,
    double? BoostGain,
    BackMode Back,
    bool DirectPauseFallback,
    bool ArrowNav,
    bool PhoneMic,
    bool HidePlayReady,
    string? PauseButton,
    string VersionId,
    string VersionName,
    string ProfileId,
    string? ExitWhenEmpty = null,
    string? HideElements = null,
    string? NextButton = null,
    bool PlayerEscape = false,
    string? FocusAfterPlayer = null,
    string? FocusRing = null,
    string? BackPage = null,
    string? BackPageMark = null,
    string? PlayerLayer = null,
    string? FocusFirst = null,
    string? PlayerExpand = null,
    string? PlayerBack = null,
    string? PlayerControls = null,
    string? BackEscape = null,
    string? Program = null,
    KeyChord? PauseKey = null)
{
    /// <summary>A program app starts a Windows program instead of showing a web page.</summary>
    public bool IsProgram => Program is not null;
}

/// <summary>An app the family picks on the home row, with one or more versions; the first is the default.</summary>
public sealed record AppDefinition(string Id, string Name, string? Icon, IReadOnlyList<AppEntry> Versions)
{
    public AppEntry Default => Versions[0];

    public AppEntry? Version(string versionId) => Versions.FirstOrDefault(v => v.VersionId == versionId);
}

public sealed record WeatherLocation(string? Name, double Latitude, double Longitude);

/// <summary>The listener the phone remote connects to. Off unless launcher.json turns it on.</summary>
public sealed record PhoneRemoteSettings(bool Enabled, int Port);

/// <summary>
/// What the verbose log records. Off unless launcher.json turns it on; every part reads false while <c>On</c> is false,
/// so a part flag alone never starts anything.
/// </summary>
public sealed record VerboseSettings(
    bool On, bool Keys, bool Pointer, bool Messages, bool Pages, bool Video, bool Display, bool Front, bool Screen,
    bool Chromium, int ChromiumLevel, bool Trace, bool TraceOnQuietKey, int QuietSeconds, bool Mark, int KeepDays, int MaxMegabytes)
{
    public static VerboseSettings Off { get; } = new(false, false, false, false, false, false, false, false, false,
        false, 0, false, false, 60, false, 7, 2000);
}

public sealed class LauncherConfig
{
    private const double MinBoostGain = 1;
    private const double MaxBoostGain = 8;
    private const int DefaultPhoneRemotePort = 47800;
    private const int MinPhoneRemotePort = 1024;
    private const int MaxPhoneRemotePort = 65535;
    private const int MaxChromiumLevel = 2;
    private const int MinKeepDays = 1;
    private const int MaxKeepDays = 90;
    private const int MinMegabytes = 50;
    private const int MaxMegabytes = 100000;
    private const int MinQuietSeconds = 10;
    private const int MaxQuietSeconds = 3600;
    private const double MinMotionTime = 0.5;
    private const double MaxMotionTime = 4;

    /// <summary>Where the log goes when the config does not say, or cannot be read.</summary>
    public const string DefaultLogPath = @"%LOCALAPPDATA%\TvLauncher\launcher.log";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Names only: a number would silently pick whichever kind has that position in the enum.
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    // The default encoder escapes <, >, &, ' and non-ASCII, so no name can end the script element.
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public IReadOnlyList<AppDefinition> Apps { get; }
    /// <summary>The Home keys: a press of any of them goes home. launcher.json gives a number or a list of numbers.</summary>
    public IReadOnlyList<int> HomeKeyVks { get; }
    /// <summary>Keys the hook keeps from Windows while the launcher is in front (the remote's Search and menu buttons).</summary>
    public IReadOnlyList<int> SwallowKeyVks { get; }
    public int BackKeyVk { get; }
    /// <summary>The key that opens the item menu in the app in front (the remote's 3-lines button).</summary>
    public int MenuKeyVk { get; }
    public bool RequireHdr { get; }
    public WeatherLocation? Location { get; }
    public PhoneRemoteSettings PhoneRemote { get; }
    public VerboseSettings Verbose { get; }
    public string Locale { get; }
    public string Unit { get; }
    public string Clock { get; }
    public int BackgroundRotateSeconds { get; }
    /// <summary>How long the home screen's animations take: 1 is the normal, snappy speed, 2 twice as long.</summary>
    public double MotionTime { get; }
    /// <summary>Whether the launcher keeps the mouse pointer on a small spot of its own in the screen's corner (the mini PC).</summary>
    public bool ParkPointer { get; }
    /// <summary>
    /// Whether the launcher keeps asking for the front after it starts, until it has held it (<c>FrontAtStart</c> in
    /// Apps): the box at a boot. Off, it asks once, so a PC someone works at keeps the window they move to.
    /// </summary>
    public bool FrontAtStart { get; }
    /// <summary>
    /// Whether the launcher, for as long as it runs, asks for the front back once another window has had it for a few
    /// seconds (<c>FrontKeeper</c> in Apps): the mini PC, where nothing else should be in front.
    /// </summary>
    public bool KeepFront { get; }
    /// <summary>
    /// Part of the raw input name of the remote's dongle (the Rii i25's is <c>VID_1997&amp;PID_2433</c>), whose air
    /// mouse is kept on the parked spot and whose clicks count as OK and Back; null for none. Only with <see cref="ParkPointer"/>.
    /// </summary>
    public string? AirMouseDevice { get; }
    /// <summary>The key that frees the remote's air mouse in an emergency, and parks it again (the Rii's Search).</summary>
    public int PointerKeyVk { get; }
    /// <summary>Whether Alt+F4 may close the launcher. Off unless set: the family must not close the TV's home screen by accident.</summary>
    public bool AllowClose { get; }
    public IReadOnlyList<string> SpotlightFolders { get; }
    public string LogPath { get; }

    private LauncherConfig(Raw raw, IReadOnlyList<int> homeKeys, IReadOnlyList<int> swallowKeys, IReadOnlyList<AppDefinition> apps, WeatherLocation? location, PhoneRemoteSettings phoneRemote, VerboseSettings verbose)
    {
        Apps = apps;
        HomeKeyVks = homeKeys;
        SwallowKeyVks = swallowKeys;
        BackKeyVk = raw.BackKeyVk;
        MenuKeyVk = raw.MenuKeyVk;
        RequireHdr = raw.RequireHdr;
        Location = location;
        PhoneRemote = phoneRemote;
        Verbose = verbose;
        Locale = raw.Locale;
        Unit = raw.Unit;
        Clock = raw.Clock;
        BackgroundRotateSeconds = raw.BackgroundRotateSeconds;
        MotionTime = raw.MotionTime;
        AllowClose = raw.AllowClose;
        ParkPointer = raw.ParkPointer;
        FrontAtStart = raw.FrontAtStart;
        KeepFront = raw.KeepFront;
        AirMouseDevice = string.IsNullOrWhiteSpace(raw.AirMouseDevice) ? null : raw.AirMouseDevice.Trim();
        PointerKeyVk = raw.PointerKeyVk;
        SpotlightFolders = raw.SpotlightFolders!.Select(f => Environment.ExpandEnvironmentVariables(f!)).ToList();
        LogPath = Environment.ExpandEnvironmentVariables(raw.LogPath);
    }

    public static LauncherConfig Load(string path)
    {
        Raw raw;
        try
        {
            raw = JsonSerializer.Deserialize<Raw>(File.ReadAllText(path), ReadOptions)
                  ?? throw new InvalidDataException($"{path} is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path} is not valid: {ex.Message}", ex);
        }

        if (raw.Apps is null || raw.Apps.Count == 0)
            throw new InvalidDataException($"{path}: the Apps field must list at least one app.");
        if (raw.Apps.Any(a => a is null))
            throw new InvalidDataException($"{path}: an entry in Apps is null; every entry must be an app object.");
        if (raw.Apps.Any(a => string.IsNullOrWhiteSpace(a!.Id)))
            throw new InvalidDataException($"{path}: every entry in Apps needs an Id.");
        if (raw.Apps.Select(a => a!.Id).Distinct().Count() != raw.Apps.Count)
            throw new InvalidDataException($"{path}: the Id values in Apps must be unique.");
        var apps = raw.Apps.Select(a => ReadApp(path, a!)).ToList();
        if (raw.MotionTime is not (>= MinMotionTime and <= MaxMotionTime))
            throw new InvalidDataException($"{path}: the MotionTime field must be a number from {MinMotionTime} to {MaxMotionTime} (1 is the normal speed, 2 makes every animation take twice as long), or left out.");
        if (raw.SpotlightFolders is null || raw.SpotlightFolders.Any(f => f is null))
            throw new InvalidDataException($"{path}: the SpotlightFolders field must be a list of folder paths (it may be empty, not null).");

        return new LauncherConfig(raw, ReadHomeKeys(path, raw.HomeKeyVk), ReadSwallowKeys(path, raw.SwallowKeyVks), apps, ReadLocation(path, raw.Location), ReadPhoneRemote(path, raw.PhoneRemote), ReadVerbose(path, raw.Verbose));
    }

    // A single key code or a list of them, each a virtual-key code from 1 to 255.
    private static IReadOnlyList<int> ReadHomeKeys(string path, JsonElement? value)
    {
        InvalidDataException Problem(string what) => new($"{path}: the HomeKeyVk field {what}");
        const string Expected = "must be a key code from 1 to 255, or a list of them, such as 172 or [172, 36].";
        if (value is not { } element || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            throw Problem("is missing. It " + Expected);

        var items = element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().ToList() : [element];
        if (items.Count == 0)
            throw Problem("is an empty list. It " + Expected);
        var keys = new List<int>();
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var vk) || vk is < 1 or > 255)
                throw Problem($"has the value {item.GetRawText()}. It " + Expected);
            keys.Add(vk);
        }
        return keys;
    }

    // A list of virtual-key codes, each from 1 to 255; missing or empty means none.
    private static IReadOnlyList<int> ReadSwallowKeys(string path, JsonElement? value)
    {
        const string Expected = "must be a list of key codes from 1 to 255, such as [170, 93], or left out.";
        if (value is not { } element || element.ValueKind == JsonValueKind.Undefined)
            return [];
        if (element.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{path}: the SwallowKeyVks field has the value {element.GetRawText()}. It " + Expected);
        var keys = new List<int>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var vk) || vk is < 1 or > 255)
                throw new InvalidDataException($"{path}: the SwallowKeyVks field has the value {item.GetRawText()}. It " + Expected);
            keys.Add(vk);
        }
        return keys;
    }

    // An app with a Url is a single version; an app with Versions lists them, each a complete entry.
    private static AppDefinition ReadApp(string path, RawApp a)
    {
        string Problem(string what) => $"{path}: app '{a.Id}': {what}";
        if (a.Program is not null)
        {
            if (a.Versions is not null)
                throw new InvalidDataException(Problem("has both a Program field and a Versions field. A program app has one version."));
            return new AppDefinition(a.Id!, a.Name ?? a.Id!, a.Icon, [ReadProgram(path, a)]);
        }
        if (a.Versions is null)
            return new AppDefinition(a.Id!, a.Name ?? a.Id!, a.Icon, [ReadEntry(path, a, a, "default", a.Name ?? a.Id!, a.Id!, $"app '{a.Id}': ")]);

        if (a.Url is not null)
            throw new InvalidDataException(Problem("has both a Url field and a Versions field. Give the Url to each version in Versions, or drop Versions."));
        if (a.Versions.Count == 0)
            throw new InvalidDataException(Problem("the Versions field is empty; list at least one version."));
        if (a.Versions.Any(v => v is null))
            throw new InvalidDataException(Problem("an entry in the Versions field is null; every entry must be a version object."));
        if (a.Versions.Any(v => string.IsNullOrWhiteSpace(v!.Id)))
            throw new InvalidDataException(Problem("every entry in the Versions field needs an Id."));
        if (a.Versions.Select(v => v!.Id).Distinct().Count() != a.Versions.Count)
            throw new InvalidDataException(Problem("the Id values in the Versions field must be unique."));
        if (a.Versions.Any(v => v!.Program is not null))
            throw new InvalidDataException(Problem("a version cannot have a Program field. Only an app can."));
        // Each version has its own profile folder, so its own sign-in (measured 2026-11-02: Channel 4's TV app as a Google TV device, client=googletv, refused a sign-in made as a Freeview device, 401 on api.channel4.com/online/v2/auth/token).
        var versions = a.Versions
            .Select(v => ReadEntry(path, a, v!, v!.Id!, v.Name ?? v.Id!, $"{a.Id}-{v.Id}", $"app '{a.Id}': version '{v.Id}': "))
            .ToList();
        return new AppDefinition(a.Id!, a.Name ?? a.Id!, a.Icon, versions);
    }

    // A program app: a full path to an .exe, an optional pause key, and none of the web app's fields.
    private static AppEntry ReadProgram(string path, RawApp a)
    {
        string Problem(string what) => $"{path}: app '{a.Id}': {what}";
        if (a.Url is not null)
            throw new InvalidDataException(Problem("has both a Url field and a Program field. A program app has no Url."));
        var webFields = new (string Field, bool Given)[]
        {
            ("UserAgent", a.UserAgent is not null), ("BrowserArgs", a.BrowserArgs is not null), ("BoostGain", a.BoostGain is not null),
            ("Back", a.Back is not null), ("DirectPauseFallback", a.DirectPauseFallback is not null), ("ArrowNav", a.ArrowNav is not null),
            ("PhoneMic", a.PhoneMic is not null), ("HidePlayReady", a.HidePlayReady is not null), ("PauseButton", a.PauseButton is not null),
            ("ExitWhenEmpty", a.ExitWhenEmpty is not null), ("HideElements", a.HideElements is not null), ("NextButton", a.NextButton is not null),
            ("PlayerEscape", a.PlayerEscape is not null), ("FocusAfterPlayer", a.FocusAfterPlayer is not null), ("FocusRing", a.FocusRing is not null),
            ("BackPage", a.BackPage is not null), ("BackPageMark", a.BackPageMark is not null), ("PlayerLayer", a.PlayerLayer is not null),
            ("FocusFirst", a.FocusFirst is not null), ("PlayerExpand", a.PlayerExpand is not null), ("PlayerBack", a.PlayerBack is not null),
            ("PlayerControls", a.PlayerControls is not null), ("BackEscape", a.BackEscape is not null),
        };
        foreach (var (field, given) in webFields)
            if (given)
                throw new InvalidDataException(Problem($"the {field} field is for web apps; a program app has only Id, Name, Icon, Program and PauseKey."));
        var program = a.Program!.Trim();
        if (!Path.IsPathFullyQualified(program) || !program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Problem($"the Program field must be a full path to an .exe file, such as C:\\Program Files\\Plex\\Plex HTPC\\Plex HTPC.exe, not '{a.Program}'."));
        KeyChord? pauseKey = null;
        if (a.PauseKey is not null)
            pauseKey = KeyChord.Parse(a.PauseKey)
                ?? throw new InvalidDataException(Problem($"the PauseKey field must be Ctrl, Alt or Shift (each at most once) joined with + to a letter, a digit or Space, such as Ctrl+P, not '{a.PauseKey}'."));
        return new AppEntry(a.Id!, a.Name ?? a.Id!, a.Icon, "", null, "", null, BackMode.History, false, false, false, false, null,
            "default", a.Name ?? a.Id!, a.Id!, Program: program, PauseKey: pauseKey);
    }

    // The fields of one version, or of a single-version app. The prefix leads every message.
    private static AppEntry ReadEntry(string path, RawApp app, RawApp a, string versionId, string versionName, string profileId, string where)
    {
        string Problem(string what) => $"{path}: {where}{what}";
        if (a.PauseKey is not null)
            throw new InvalidDataException(Problem("the PauseKey field is for program apps (those with a Program field), not web apps."));
        if (string.IsNullOrWhiteSpace(a.Url))
            throw new InvalidDataException(Problem(a.Kind is not null || a.Target is not null
                ? "the Url field is missing. This launcher.json is from the launcher that opened separate windows; "
                  + "replace its Apps section with the one in the repo's launcher.json."
                : "the Url field (the web address the app opens) is missing or blank."));
        if (!Uri.TryCreate(a.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException(Problem($"the Url field must be a full https address, such as https://www.youtube.com/tv, not '{a.Url}'."));
        if (a.BoostGain is { } gain && gain is not (>= MinBoostGain and <= MaxBoostGain))
            throw new InvalidDataException(Problem($"the BoostGain field must be a number from {MinBoostGain} to {MaxBoostGain}, or left out for no boost."));
        // The selector goes into a style rule as it is, so nothing in it may end the rule or the style.
        foreach (var (field, selector) in new[] { ("HideElements", a.HideElements), ("FocusRing", a.FocusRing), ("BackPageMark", a.BackPageMark) })
            if (selector is not null && selector.IndexOfAny(['{', '}', '<']) >= 0)
                throw new InvalidDataException(Problem($"the {field} field must be a CSS selector only, without {{, }} or <."));
        if (!string.IsNullOrWhiteSpace(a.BackPage) && !(Uri.TryCreate(a.BackPage.Trim(), UriKind.Absolute, out var back)
            && (back.Scheme == Uri.UriSchemeHttps || back.Scheme == Uri.UriSchemeHttp)))
            throw new InvalidDataException(Problem($"the BackPage field must be a full web address, such as https://www.netflix.com/ProfilesGate, not '{a.BackPage}'."));
        return new AppEntry(
            app.Id!,
            app.Name ?? app.Id!,
            a.Icon ?? app.Icon,
            a.Url,
            string.IsNullOrWhiteSpace(a.UserAgent) ? null : a.UserAgent,
            a.BrowserArgs ?? "",
            a.BoostGain,
            a.Back ?? BackMode.History,
            a.DirectPauseFallback ?? false,
            a.ArrowNav ?? false,
            a.PhoneMic ?? false,
            a.HidePlayReady ?? false,
            string.IsNullOrWhiteSpace(a.PauseButton) ? null : a.PauseButton.Trim(),
            versionId,
            versionName,
            profileId,
            string.IsNullOrWhiteSpace(a.ExitWhenEmpty) ? null : a.ExitWhenEmpty.Trim(),
            string.IsNullOrWhiteSpace(a.HideElements) ? null : a.HideElements.Trim(),
            string.IsNullOrWhiteSpace(a.NextButton) ? null : a.NextButton.Trim(),
            a.PlayerEscape ?? false,
            string.IsNullOrWhiteSpace(a.FocusAfterPlayer) ? null : a.FocusAfterPlayer.Trim(),
            string.IsNullOrWhiteSpace(a.FocusRing) ? null : a.FocusRing.Trim(),
            string.IsNullOrWhiteSpace(a.BackPage) ? null : a.BackPage.Trim(),
            string.IsNullOrWhiteSpace(a.BackPageMark) ? null : a.BackPageMark.Trim(),
            string.IsNullOrWhiteSpace(a.PlayerLayer) ? null : a.PlayerLayer.Trim(),
            string.IsNullOrWhiteSpace(a.FocusFirst) ? null : a.FocusFirst.Trim(),
            string.IsNullOrWhiteSpace(a.PlayerExpand) ? null : a.PlayerExpand.Trim(),
            string.IsNullOrWhiteSpace(a.PlayerBack) ? null : a.PlayerBack.Trim(),
            string.IsNullOrWhiteSpace(a.PlayerControls) ? null : a.PlayerControls.Trim(),
            string.IsNullOrWhiteSpace(a.BackEscape) ? null : a.BackEscape.Trim());
    }

    // Missing means no configured place: the viewer's choice or Windows location decides (LocationResolver).
    private static WeatherLocation? ReadLocation(string path, RawLocation? loc)
    {
        if (loc is null) return null;
        if (loc.Latitude is not { } lat || lat is < -90 or > 90)
            throw new InvalidDataException($"{path}: Location.Latitude must be a number from -90 to 90.");
        if (loc.Longitude is not { } lon || lon is < -180 or > 180)
            throw new InvalidDataException($"{path}: Location.Longitude must be a number from -180 to 180.");
        return new WeatherLocation(string.IsNullOrWhiteSpace(loc.Name) ? null : loc.Name.Trim(), lat, lon);
    }

    // Missing means off. The port is checked even when the remote is off, so a typo shows up before it is turned on.
    private static PhoneRemoteSettings ReadPhoneRemote(string path, RawPhoneRemote? phone)
    {
        var port = phone?.Port ?? DefaultPhoneRemotePort;
        if (port is < MinPhoneRemotePort or > MaxPhoneRemotePort)
            throw new InvalidDataException($"{path}: the PhoneRemote.Port field must be a port number from {MinPhoneRemotePort} to {MaxPhoneRemotePort}, or left out for {DefaultPhoneRemotePort}.");
        return new PhoneRemoteSettings(phone?.Enabled ?? false, port);
    }

    // Missing means off. The numbers are checked even when it is off, so a typo shows up before it is turned on.
    // A part is on when Verbose is on and the part is not set to false.
    private static VerboseSettings ReadVerbose(string path, RawVerbose? raw)
    {
        var chromiumLevel = raw?.ChromiumLevel ?? 0;
        if (chromiumLevel is < 0 or > MaxChromiumLevel)
            throw new InvalidDataException($"{path}: the Verbose.ChromiumLevel field must be 0, 1 or 2, or left out for 0.");
        var keepDays = raw?.KeepDays ?? 7;
        if (keepDays is < MinKeepDays or > MaxKeepDays)
            throw new InvalidDataException($"{path}: the Verbose.KeepDays field must be a number of days from {MinKeepDays} to {MaxKeepDays}, or left out for 7.");
        var megabytes = raw?.MaxMegabytes ?? 2000;
        if (megabytes is < MinMegabytes or > MaxMegabytes)
            throw new InvalidDataException($"{path}: the Verbose.MaxMegabytes field must be a number from {MinMegabytes} to {MaxMegabytes}, or left out for 2000.");
        var quiet = raw?.QuietSeconds ?? 60;
        if (quiet is < MinQuietSeconds or > MaxQuietSeconds)
            throw new InvalidDataException($"{path}: the Verbose.QuietSeconds field must be a number of seconds from {MinQuietSeconds} to {MaxQuietSeconds}, or left out for 60.");

        var on = raw?.On ?? false;
        bool Part(bool? flag) => on && (flag ?? true);
        return new VerboseSettings(on, Part(raw?.Keys), Part(raw?.Pointer), Part(raw?.Messages), Part(raw?.Pages),
            Part(raw?.Video), Part(raw?.Display), Part(raw?.Front), Part(raw?.Screen), Part(raw?.Chromium), chromiumLevel,
            Part(raw?.Trace), Part(raw?.TraceOnQuietKey), quiet, Part(raw?.Mark), keepDays, megabytes);
    }

    // The page reads this as window.TV_HOME_CONFIG, in the shape the vendored custom-tv web app expects.
    // The apps and boostApps are the layout's, so the first paint already has the home row as the family arranged it.
    public string ToPageConfigScript(AppLayout layout)
    {
        var fromLayout = JsonSerializer.SerializeToElement(layout.ToPage(), WriteOptions);
        var page = new
        {
            locale = Locale,
            weatherRefreshMinutes = 15,
            weatherBackup = true,
            apps = fromLayout.GetProperty("apps"),
            boostApps = fromLayout.GetProperty("boostApps"),
            defaults = new
            {
                language = Locale,
                unit = Unit,
                clock = Clock,
                scenery = "auto",
                effects = true,
            },
            backgroundRotateSeconds = BackgroundRotateSeconds,
            requireHdr = RequireHdr,
            motionTime = MotionTime,
        };
        return "window.TV_HOME_CONFIG = " + JsonSerializer.Serialize(page, WriteOptions) + ";";
    }

    private sealed class Raw
    {
        public List<RawApp?>? Apps { get; set; }
        // A number or a list of numbers, checked by ReadHomeKeys.
        public JsonElement? HomeKeyVk { get; set; }
        // A list of numbers, checked by ReadSwallowKeys.
        public JsonElement? SwallowKeyVks { get; set; }
        // VK_BROWSER_BACK: what the Rii i25's Back key sends (measured 2026-10-26).
        public int BackKeyVk { get; set; } = 166;
        // VK_APPS: what the Rii i25's 3-lines key sends (measured 2026-10-26).
        public int MenuKeyVk { get; set; } = 93;
        public bool RequireHdr { get; set; } = true;
        public RawLocation? Location { get; set; }
        public RawPhoneRemote? PhoneRemote { get; set; }
        public RawVerbose? Verbose { get; set; }
        public string Locale { get; set; } = "en-GB";
        public string Unit { get; set; } = "C";
        public string Clock { get; set; } = "24";
        public int BackgroundRotateSeconds { get; set; } = 60;
        public double MotionTime { get; set; } = 1;
        public bool AllowClose { get; set; }
        // Off unless set: it moves the pointer, which a PC used with a mouse does not want.
        public bool ParkPointer { get; set; }
        // On unless turned off: at a boot Windows refused the box's first request for the front (2026-11-06 and
        // 2026-11-07). On a PC someone works at it took the keyboard back from Chrome for up to a minute (owner,
        // 2026-11-21), so the dev PC turns it off.
        public bool FrontAtStart { get; set; } = true;
        // Off unless set: it takes the front back from any other window, which a PC someone works at does not want.
        public bool KeepFront { get; set; }
        public string? AirMouseDevice { get; set; }
        // VK_BROWSER_SEARCH: what the Rii i25's Search key sends (measured 2026-10-26 and 2026-11-15).
        public int PointerKeyVk { get; set; } = 170;
        public List<string?>? SpotlightFolders { get; set; } = new();
        public string LogPath { get; set; } = DefaultLogPath;
    }

    // Every field nullable, so a missing one is told apart from a default value.
    private sealed class RawApp
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Icon { get; set; }
        public string? Url { get; set; }
        public string? UserAgent { get; set; }
        public string? BrowserArgs { get; set; }
        public double? BoostGain { get; set; }
        public BackMode? Back { get; set; }
        public bool? DirectPauseFallback { get; set; }
        // The launcher moves focus on the remote's arrows (PageScripts.ArrowNav), for a site built for a mouse.
        public bool? ArrowNav { get; set; }
        // This app takes the phone's microphone as its voice search (YouTube).
        public bool? PhoneMic { get; set; }
        // The page is told PlayReady is missing, so it plays through Widevine (PageScripts.HidePlayReady; Channel 4).
        public bool? HidePlayReady { get; set; }
        // The label of the player's pause button, pressed instead of Space when leaving the app (Channel 4: "Pause").
        public string? PauseButton { get; set; }
        // The id of the page's root element: once it has had content and is empty again, the app has exited and the
        // launcher goes home (PageScripts.ExitWhenEmpty; Channel 4's TV app: "appRoot").
        public string? ExitWhenEmpty { get; set; }
        // A CSS selector: what it matches is never shown (PageScripts.HideElements; Prime Video's cookie notice, which
        // the remote's arrows cannot reach).
        public string? HideElements { get; set; }
        // The label of the player's button for the next episode, pressed for the remote's next key (Prime Video:
        // "Next Episode"). Without it the key reaches the page, as YouTube needs.
        public string? NextButton { get; set; }
        // Back in a player layer over the page presses Escape, which closes it, instead of going back in history
        // (Prime Video: its player has no history entry, so Back left the season picked, 2026-11-15).
        public bool? PlayerEscape { get; set; }
        // A CSS selector: the page button that takes the focus once the player layer closes, with ArrowNav (Prime Video:
        // its Resume button, where Back from the player left the focus on nothing, 2026-11-21).
        public string? FocusAfterPlayer { get; set; }
        // A CSS selector: what it matches gets a white outline (PageScripts.FocusRing; Netflix's focused items, whose own
        // highlight was a faint background, 2026-11-21).
        public string? FocusRing { get; set; }
        // A web address: Back with no history left opens it in place of the page, instead of going home (Netflix's
        // "Who's watching?", 2026-11-21). Back while the page shows BackPageMark (a CSS selector) goes home at once.
        public string? BackPage { get; set; }
        public string? BackPageMark { get; set; }
        // A CSS selector, with ArrowNav: the player round a video filling the screen, where the page does not show it
        // otherwise (Plex's is a layer that is not fixed, at the title page's address, 2026-11-29). Its own keys then
        // reach it, and Up or Down picks its buttons, as in Prime Video's player.
        public string? PlayerLayer { get; set; }
        // A CSS selector, with ArrowNav: the item the first press goes to while nothing has the focus, when the page
        // shows it (Plex's Play on a title page, which took 5 to 7 presses from the top left, 2026-11-29).
        public string? FocusFirst { get; set; }
        // A CSS selector, with ArrowNav: the button that turns the app's small player into its full one, pressed when a
        // video starts soon after the viewer's OK while the player is small (Plex starts new playback in its bar at
        // the bottom while that bar is open, and the bar's Expand Player is for a mouse, 2026-11-29).
        public string? PlayerExpand { get; set; }
        // The label of the player's button Back presses while its player is open (Plex: "Close Player"; Back went back in
        // history and left the film playing, with sound, in Plex's bar at the bottom, 2026-11-29). Elsewhere Back is as before.
        public string? PlayerBack { get; set; }
        // A CSS selector, with ArrowNav: elements outside the player layer that hold the player's buttons. While one
        // shows buttons, Up or Down picks among those and the arrows stay among them (Disney+'s new player keeps its
        // controls beside the element the video is in, and Plex draws the list a setting opens under the page's body:
        // the remote reached neither, 2026-12-02).
        public string? PlayerControls { get; set; }
        // A CSS selector: while the page shows what it matches, Back presses Escape and does nothing else (Plex's open
        // list in its player, which Escape closes; Back closed the whole player with the list open, 2026-12-02).
        public string? BackEscape { get; set; }
        // A program app: the full path of the .exe the tile starts instead of a web page, and optionally the key that
        // pauses it (Plex HTPC, "Ctrl+P").
        public string? Program { get; set; }
        public string? PauseKey { get; set; }
        // The versions of this app, each read with the rules of an app's own fields (a Url and the rest).
        public List<RawApp?>? Versions { get; set; }

        // Fields of the launcher that opened separate windows, read only to recognise its launcher.json.
        public JsonElement? Kind { get; set; }
        public JsonElement? Target { get; set; }
    }

    private sealed class RawPhoneRemote
    {
        public bool? Enabled { get; set; }
        public int? Port { get; set; }
    }

    // Every field nullable, so a missing one is told apart from a value.
    private sealed class RawVerbose
    {
        public bool? On { get; set; }
        public bool? Keys { get; set; }
        public bool? Pointer { get; set; }
        public bool? Messages { get; set; }
        public bool? Pages { get; set; }
        public bool? Video { get; set; }
        public bool? Display { get; set; }
        public bool? Front { get; set; }
        public bool? Screen { get; set; }
        public bool? Chromium { get; set; }
        public int? ChromiumLevel { get; set; }
        public bool? Trace { get; set; }
        public bool? TraceOnQuietKey { get; set; }
        public int? QuietSeconds { get; set; }
        public bool? Mark { get; set; }
        public int? KeepDays { get; set; }
        public int? MaxMegabytes { get; set; }
    }

    private sealed class RawLocation
    {
        public string? Name { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
    }
}
