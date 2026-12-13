using System.IO;
using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class DolbyDecoderTests
{
    [Fact]
    public void LogLine_WithADecoder_SaysFound()
    {
        Assert.Equal("audio: Dolby Digital Plus decoder found (1)", DolbyDecoder.LogLine(() => 1));
    }

    [Fact]
    public void LogLine_WithNone_SaysSoundWillBeSilentAndNamesTheFix()
    {
        var line = DolbyDecoder.LogLine(() => 0);

        Assert.StartsWith("audio: no Dolby Digital Plus decoder in Windows", line);
        Assert.Contains("EAC3", line);
        Assert.Contains("silent", line);
        Assert.Contains("setup/minipc-dolby-decoder.ps1", line);
    }

    [Fact]
    public void LogLine_WhenTheLookFails_SaysSoAndNeverThrows()
    {
        var line = DolbyDecoder.LogLine(() => throw new InvalidOperationException("boom"));

        Assert.Equal("audio: could not look for a Dolby Digital Plus decoder: InvalidOperationException: boom", line);
    }

    // Asks this PC's Windows for real. Where Windows' own decoder is installed and registered (the dev PC), it is found.
    [Fact]
    public void Count_OnThisPc_FindsWindowsOwnDecoderWhenItIsRegistered()
    {
        var count = DolbyDecoder.Count();

        Assert.True(count >= 0);
        var dll = Path.Combine(Environment.SystemDirectory, "DolbyDecMFT.dll");
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Classes\MediaFoundation\Transforms\0C0EA61D-74FB-449B-8CA4-1DDF1BA9AA47");
        if (File.Exists(dll) && key is not null)
            Assert.True(count > 0, "the decoder is registered but was not found");
    }
}
