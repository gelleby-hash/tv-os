using TvLauncher.Config;

namespace TvLauncher.Tests;

public sealed class KeyChordTests
{
    [Fact]
    public void Parse_CtrlP() => Assert.Equal(new KeyChord(0x50, Ctrl: true), KeyChord.Parse("Ctrl+P"));

    [Fact]
    public void Parse_CaseAndSpaces() =>
        Assert.Equal(new KeyChord(0x37, true, true, true), KeyChord.Parse(" ctrl + alt + shift + 7 "));

    [Fact]
    public void Parse_Space() => Assert.Equal(new KeyChord(0x20), KeyChord.Parse("Space"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl+P")]
    [InlineData("Hyper+P")]
    [InlineData("PP")]
    [InlineData("Ctrl+F13")]
    public void Parse_Unreadable_Null(string? text) => Assert.Null(KeyChord.Parse(text));

    [Fact]
    public void ToString_RoundTrips() => Assert.Equal("Ctrl+P", KeyChord.Parse("Ctrl+P")!.ToString());
}
