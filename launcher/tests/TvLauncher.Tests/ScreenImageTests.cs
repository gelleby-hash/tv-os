using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class ScreenImageTests
{
    // One pixel of 16-bit float RGBA, scRGB (1.0 is 80 nits).
    private static byte[] Pixel(float r, float g, float b)
    {
        var bytes = new byte[8];
        BitConverter.TryWriteBytes(bytes.AsSpan(0), (Half)r);
        BitConverter.TryWriteBytes(bytes.AsSpan(2), (Half)g);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), (Half)b);
        BitConverter.TryWriteBytes(bytes.AsSpan(6), (Half)1f);
        return bytes;
    }

    [Fact]
    public void Hdr_sdr_white_reads_one_and_highlights_clip()
    {
        // SDR white at 240 nits on an HDR desktop is 3.0 in scRGB.
        const double sdrWhite = 240 / 80.0;

        Assert.Equal(1, ScreenImage.FromHalfFloat(Pixel(3, 3, 3), 1, 1, 8, sdrWhite).Brightness().Brightest, 3);
        Assert.Equal(1, ScreenImage.FromHalfFloat(Pixel(12.5f, 12.5f, 12.5f), 1, 1, 8, sdrWhite).Brightness().Brightest, 3);
        Assert.Equal(0, ScreenImage.FromHalfFloat(Pixel(0, 0, 0), 1, 1, 8, sdrWhite).Brightness().Brightest);
        // Half of SDR white's light is 0.735 encoded, as an SDR screen would show it.
        Assert.Equal(0.735, ScreenImage.FromHalfFloat(Pixel(1.5f, 1.5f, 1.5f), 1, 1, 8, sdrWhite).Brightness().Brightest, 3);
    }

    [Fact]
    public void Sdr_float_and_8_bit_copies_agree()
    {
        var half = ScreenImage.FromHalfFloat(Pixel(0.2140f, 0.2140f, 0.2140f), 1, 1, 8, 1).Brightness().Brightest;
        var bgra = ScreenImage.FromBgra8([128, 128, 128, 255], 1, 1, 4).Brightness().Brightest;

        Assert.Equal(bgra, half, 2);
    }

    [Fact]
    public void Dark_blue_is_not_taken_for_black()
    {
        var (_, brightest) = ScreenImage.FromBgra8([60, 0, 0, 255], 1, 1, 4).Brightness();

        Assert.Equal(60 / 255.0, brightest, 3);
    }
}
