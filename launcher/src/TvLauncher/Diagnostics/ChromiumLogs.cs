using System.IO;

namespace TvLauncher.Diagnostics;

/// <summary>Chromium's own log for the app views: the switch that turns it on, and keeping each start's file.</summary>
public static class ChromiumLogs
{
    /// <summary><paramref name="browserArgs"/> with Chromium's logging at <paramref name="level"/>; unchanged when the level is null.</summary>
    public static string WithLogging(string browserArgs, int? level)
    {
        if (level is not { } v)
            return browserArgs;
        var flags = $"--enable-logging --v={v}";
        return browserArgs.Length == 0 ? flags : browserArgs + " " + flags;
    }

    /// <summary>
    /// Before any view starts: each profile's <c>chrome_debug.log</c> (Chromium overwrites it at each start) moves to
    /// <c>verbose\chromium\&lt;app id&gt;\chrome-yyyyMMdd-HHmmss.log</c>, named by the file's last write time. A file written at
    /// or after <paramref name="startedUtc"/> belongs to this start and stays. A file it cannot move is skipped.
    /// Returns how many were moved.
    /// </summary>
    public static int MoveLast(string localAppData, string verboseFolder, DateTime startedUtc)
    {
        var moved = 0;
        try
        {
            foreach (var live in VerboseCleanup.ChromiumLiveLogs(localAppData))
            {
                try
                {
                    var file = new FileInfo(live);
                    if (!file.Exists || file.LastWriteTimeUtc >= startedUtc)
                        continue;
                    var profile = Path.GetFileName(file.Directory!.Name == "EBWebView" ? file.Directory.Parent!.FullName : file.Directory.FullName);
                    var id = profile.StartsWith("WebView2-", StringComparison.Ordinal) ? profile["WebView2-".Length..] : profile;
                    var folder = Path.Combine(verboseFolder, "chromium", id);
                    Directory.CreateDirectory(folder);
                    var stamp = file.LastWriteTime.ToString("yyyyMMdd-HHmmss");
                    var target = Path.Combine(folder, $"chrome-{stamp}.log");
                    for (var n = 1; File.Exists(target); n++)
                        target = Path.Combine(folder, $"chrome-{stamp}-{n}.log");
                    File.Move(live, target);
                    moved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return moved;
    }
}
