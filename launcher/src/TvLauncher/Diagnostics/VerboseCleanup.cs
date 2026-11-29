using System.IO;

namespace TvLauncher.Diagnostics;

/// <summary>
/// Keeps the verbose output from growing without end: deletes what is older than KeepDays, then the oldest
/// until the folder fits the cap. Runs with Verbose off too, since the output of an earlier run stays.
/// </summary>
public static class VerboseCleanup
{
    /// <summary>The file Chromium keeps writing in a WebView2 profile when logging is on; the one place its name is set.</summary>
    public const string ChromiumLogName = "chrome_debug.log";

    /// <summary>
    /// The saved Windows traces' own cap, 20000 MB whatever <c>MaxMegabytes</c> says: a trace runs to hundreds of MB, and
    /// a cap as small as the verbose folder's could delete a real black spell's trace for later marks (the box has some
    /// 400 GB free). The age rule still applies.
    /// </summary>
    public const long TracesMaxBytes = 20000L * 1024 * 1024;

    /// <summary>
    /// The Chromium log paths for each <c>WebView2-*</c> profile folder under <c>TvLauncher</c> (they may not exist): in the
    /// profile folder and in its <c>EBWebView</c> sub-folder, where WebView2 keeps the user data. Which one Chromium uses
    /// has not been seen on screen, so both are looked at.
    /// </summary>
    public static IReadOnlyList<string> ChromiumLiveLogs(string localAppData)
    {
        try
        {
            return Directory.GetDirectories(Path.Combine(localAppData, "TvLauncher"), "WebView2-*")
                .SelectMany(profile => new[] { Path.Combine(profile, ChromiumLogName), Path.Combine(profile, "EBWebView", ChromiumLogName) })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// <see cref="Run"/> on the verbose folder, then on <paramref name="tracesFolder"/>, where the elevated task saves
    /// the Windows traces outside it, with the same age rule and its own cap, <paramref name="tracesMaxBytes"/> (the
    /// launcher passes <see cref="TracesMaxBytes"/>). The counts are added up. Only the
    /// traces folder's own files: its <c>tmp</c> folder holds wpr's working files while it records.
    /// </summary>
    public static (int Files, long Bytes) RunWithTraces(string folder, IEnumerable<string> extraFiles, string tracesFolder,
        int keepDays, long maxBytes, long tracesMaxBytes, DateTime nowUtc, string? keep)
    {
        var (files, bytes) = Run(folder, extraFiles, keepDays, maxBytes, nowUtc, keep);
        var (traces, traceBytes) = Run(tracesFolder, [], keepDays, tracesMaxBytes, nowUtc, null, SearchOption.TopDirectoryOnly);
        return (files + traces, bytes + traceBytes);
    }

    /// <summary>
    /// Deletes files under <paramref name="folder"/> and in <paramref name="extraFiles"/> last written more than
    /// <paramref name="keepDays"/> before <paramref name="nowUtc"/>, then the oldest under the folder until it holds
    /// at most <paramref name="maxBytes"/>. Never <paramref name="keep"/>; a file it cannot delete is skipped.
    /// <paramref name="search"/> says whether the folder's subfolders count (they do unless told otherwise).
    /// </summary>
    public static (int Files, long Bytes) Run(string folder, IEnumerable<string> extraFiles, int keepDays, long maxBytes, DateTime nowUtc, string? keep,
        SearchOption search = SearchOption.AllDirectories)
    {
        var cutoff = nowUtc - TimeSpan.FromDays(keepDays);
        int files = 0;
        long bytes = 0;

        bool TryDelete(FileInfo file)
        {
            try
            {
                var length = file.Length;
                file.Delete();
                files++;
                bytes += length;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        bool IsKept(FileInfo file) =>
            keep is not null && string.Equals(Path.GetFullPath(file.FullName), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase);

        foreach (var path in extraFiles)
        {
            var file = new FileInfo(path);
            if (file.Exists && !IsKept(file) && file.LastWriteTimeUtc < cutoff)
                TryDelete(file);
        }

        if (!Directory.Exists(folder))
            return (files, bytes);

        var remaining = new List<FileInfo>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", search))
        {
            if (!IsKept(file) && file.LastWriteTimeUtc < cutoff && TryDelete(file))
                continue;
            remaining.Add(file);
        }

        var total = remaining.Sum(f => f.Length);
        foreach (var file in remaining.Where(f => !IsKept(f)).OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= maxBytes)
                break;
            var length = file.Length;
            if (TryDelete(file))
                total -= length;
        }
        return (files, bytes);
    }
}
