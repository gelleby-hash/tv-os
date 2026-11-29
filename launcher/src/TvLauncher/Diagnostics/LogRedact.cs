using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TvLauncher.Diagnostics;

/// <summary>
/// What the verbose log never writes: which letter, digit, punctuation or numeric-pad key was pressed, a
/// web address's query and fragment, and coordinates. Every verbose line passes through these.
/// </summary>
public static class LogRedact
{
    public const string CharacterKey = "character key";
    public const string Hidden = "(hidden)";

    private static readonly Dictionary<int, string> Names = BuildNames();

    private static Dictionary<int, string> BuildNames()
    {
        var names = new Dictionary<int, string>
        {
            [8] = "Backspace", [9] = "Tab", [13] = "Enter", [16] = "Shift", [17] = "Control", [18] = "Alt",
            [27] = "Escape", [32] = "Space", [33] = "PageUp", [34] = "PageDown", [35] = "End", [36] = "Home",
            [37] = "Left", [38] = "Up", [39] = "Right", [40] = "Down", [45] = "Insert", [46] = "Delete",
            [91] = "LeftWindows", [92] = "RightWindows", [93] = "Apps",
            [160] = "LeftShift", [161] = "RightShift", [162] = "LeftControl", [163] = "RightControl",
            [164] = "LeftAlt", [165] = "RightAlt",
            [166] = "BrowserBack", [167] = "BrowserForward", [172] = "BrowserHome",
            [173] = "VolumeMute", [174] = "VolumeDown", [175] = "VolumeUp",
            [176] = "NextTrack", [177] = "PreviousTrack", [178] = "MediaStop", [179] = "PlayPause",
        };
        for (var n = 1; n <= 24; n++)
            names[111 + n] = "F" + n.ToString(CultureInfo.InvariantCulture);
        return names;
    }

    private static bool IsCharacterKey(int vk) =>
        vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x60 and <= 0x6F
            or >= 0xBA and <= 0xC0 or >= 0xDB and <= 0xDF or 0xE2;

    /// <summary>A key's name for the log; keys that type something are only ever "character key".</summary>
    public static string KeyName(int vk)
    {
        if (IsCharacterKey(vk))
            return CharacterKey;
        return Names.TryGetValue(vk, out var name) ? name : "VK " + vk.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Scheme, host and path of a web address; no port, user, query or fragment.</summary>
    public static string Address(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return "(not a web address)";
        return uri.Scheme + "://" + uri.Host + uri.AbsolutePath;
    }

    /// <summary>
    /// A JSON message with the value of any property whose name contains lat, lon, lng or coord (any case)
    /// replaced, at any depth, cut to <paramref name="max"/> characters. Text that is not JSON cannot be
    /// checked, so it is not written at all.
    /// </summary>
    public static string Message(string json, int max = 500)
    {
        string text;
        try
        {
            var node = JsonNode.Parse(json);
            if (node is not null)
                Hide(node);
            text = node?.ToJsonString() ?? "null";
        }
        catch (JsonException)
        {
            return "(not json)";
        }
        return text.Length > max ? text[..max] + "..." : text;
    }

    private static void Hide(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(p => p.Key).ToList())
            {
                if (IsCoordinateName(key))
                    obj[key] = Hidden;
                else if (obj[key] is { } child)
                    Hide(child);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array)
                if (child is not null)
                    Hide(child);
        }
    }

    private static bool IsCoordinateName(string name) =>
        name.Contains("lat", StringComparison.OrdinalIgnoreCase)
        || name.Contains("lon", StringComparison.OrdinalIgnoreCase)
        || name.Contains("lng", StringComparison.OrdinalIgnoreCase)
        || name.Contains("coord", StringComparison.OrdinalIgnoreCase);
}
