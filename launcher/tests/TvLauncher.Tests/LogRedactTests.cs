using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class LogRedactTests
{
    [Fact]
    public void KeyName_masks_letters_digits_punctuation_numpad()
    {
        int[] vks = [0x30, 0x39, 0x41, 0x5A, 0x60, 0x69, 0x6F, 0xBA, 0xC0, 0xDB, 0xDF, 0xE2];
        Assert.All(vks, vk => Assert.Equal("character key", LogRedact.KeyName(vk)));
    }

    [Fact]
    public void KeyName_names_arrows_and_media_keys()
    {
        Assert.Equal("Left", LogRedact.KeyName(37));
        Assert.Equal("Enter", LogRedact.KeyName(13));
        Assert.Equal("Space", LogRedact.KeyName(32));
        Assert.Equal("BrowserBack", LogRedact.KeyName(166));
        Assert.Equal("BrowserHome", LogRedact.KeyName(172));
        Assert.Equal("VolumeMute", LogRedact.KeyName(173));
        Assert.Equal("PlayPause", LogRedact.KeyName(179));
        Assert.Equal("Apps", LogRedact.KeyName(93));
        Assert.Equal("F12", LogRedact.KeyName(123));
        Assert.Equal("VK 170", LogRedact.KeyName(170));
    }

    [Fact]
    public void Address_drops_query_and_fragment()
    {
        Assert.Equal("https://www.netflix.com/watch/123",
            LogRedact.Address("https://user:pw@www.netflix.com:8443/watch/123?trackId=9&x=y#frag"));
        Assert.Equal("(not a web address)", LogRedact.Address("web+primevideo://open?id=1"));
        Assert.Equal("(not a web address)", LogRedact.Address("not a url"));
    }

    [Fact]
    public void Message_hides_coordinates_at_any_depth()
    {
        var shown = LogRedact.Message(
            "{\"type\":\"weather\",\"Latitude\":51.5,\"place\":{\"lon\":-0.12,\"items\":[{\"coords\":[1,2],\"n\":3}]},\"lng\":1}");
        Assert.DoesNotContain("51.5", shown);
        Assert.DoesNotContain("-0.12", shown);
        Assert.DoesNotContain("[1,2]", shown);
        Assert.Contains("\"n\":3", shown);
        Assert.Contains("\"type\":\"weather\"", shown);
        Assert.Contains("(hidden)", shown);
    }

    [Fact]
    public void Message_cuts_to_500()
    {
        var shown = LogRedact.Message("{\"a\":\"" + new string('x', 2000) + "\"}");
        Assert.Equal(503, shown.Length);
        Assert.EndsWith("...", shown);
    }

    [Fact]
    public void Message_that_is_not_json_is_not_written()
    {
        Assert.Equal("(not json)", LogRedact.Message("lat=51.5"));
    }

    [Fact]
    public void Message_never_throws()
    {
        Assert.Equal("(not json)", LogRedact.Message("{\"lat\":1,\"lat\":2}"));
        Assert.Equal("(not json)", LogRedact.Message(null));
    }

    [Fact]
    public void Message_cuts_web_addresses_in_values_to_scheme_host_and_path()
    {
        var shown = LogRedact.Message("{\"url\":\"https://api.x/forecast?latitude=51.5#f\",\"n\":[\"http://a.b/c?d=1\"]}");
        Assert.Equal("{\"url\":\"https://api.x/forecast\",\"n\":[\"http://a.b/c\"]}", shown);
    }

    [Fact]
    public void Message_hides_coordinate_names_but_not_lookalikes()
    {
        var shown = LogRedact.Message(
            "{\"lat\":1,\"userLat\":2,\"Longitude\":3,\"coords\":4,\"platform\":\"p\",\"translate\":\"t\",\"template\":\"m\",\"latency\":5}");
        Assert.Equal(
            "{\"lat\":\"(hidden)\",\"userLat\":\"(hidden)\",\"Longitude\":\"(hidden)\",\"coords\":\"(hidden)\","
            + "\"platform\":\"p\",\"translate\":\"t\",\"template\":\"m\",\"latency\":5}", shown);
    }
}
