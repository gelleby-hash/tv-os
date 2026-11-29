using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TvLauncher.Diagnostics;

/// <summary>
/// A small copy of the screen as an SDR screen would show it: red, green and blue from 0 to 1, gamma encoded (sRGB),
/// SDR white at 1. An HDR copy (scRGB, linear, 1.0 is 80 nits) is divided by the value of Windows' SDR white level
/// first, so SDR white reads 1 on an HDR desktop as on an SDR one, and HDR highlights brighter than it read 1.
/// A pixel's brightness is the largest of its three values, so a dark blue picture is not taken for black.
/// </summary>
internal sealed class ScreenImage
{
    public const int ThumbnailWidth = 320;
    public const int ThumbnailHeight = 180;

    public ScreenImage(int width, int height, float[] rgb)
    {
        Width = width;
        Height = height;
        Rgb = rgb;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Three values a pixel, row by row.</summary>
    public float[] Rgb { get; }

    /// <summary>
    /// From 16-bit float RGBA rows (DXGI's R16G16B16A16_FLOAT). <paramref name="sdrWhite"/> is the value SDR white has
    /// in them: 1 on an SDR desktop, Windows' SDR white level in nits divided by 80 on an HDR one.
    /// </summary>
    public static ScreenImage FromHalfFloat(ReadOnlySpan<byte> data, int width, int height, int pitch, double sdrWhite)
    {
        var table = HalfTable(sdrWhite);
        var rgb = new float[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            var row = data.Slice(y * pitch, width * 8);
            for (var x = 0; x < width; x++)
                for (var c = 0; c < 3; c++)
                    rgb[(y * width + x) * 3 + c] = table[BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(x * 8 + c * 2))];
        }
        return new ScreenImage(width, height, rgb);
    }

    private static (double White, float[] Table)? _halfTable;

    // The encoded value of each of the 65536 16-bit floats for one SDR white: a lookup instead of a power per value
    // (a 480 x 270 copy has nearly 400 000 values). Made again only when the SDR white level changes.
    private static float[] HalfTable(double sdrWhite)
    {
        if (_halfTable is { } cached && cached.White == sdrWhite)
            return cached.Table;
        var table = new float[65536];
        for (var bits = 0; bits < table.Length; bits++)
            table[bits] = Encode((float)BitConverter.UInt16BitsToHalf((ushort)bits) / sdrWhite);
        _halfTable = (sdrWhite, table);
        return table;
    }

    /// <summary>From 8-bit BGRA rows (DXGI's B8G8R8A8_UNORM), already gamma encoded.</summary>
    public static ScreenImage FromBgra8(ReadOnlySpan<byte> data, int width, int height, int pitch)
    {
        var rgb = new float[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            var row = data.Slice(y * pitch, width * 4);
            for (var x = 0; x < width; x++)
            {
                var at = (y * width + x) * 3;
                rgb[at] = row[x * 4 + 2] / 255f;
                rgb[at + 1] = row[x * 4 + 1] / 255f;
                rgb[at + 2] = row[x * 4] / 255f;
            }
        }
        return new ScreenImage(width, height, rgb);
    }

    /// <summary>The sRGB encoding of a linear value, clipped to 0 to 1.</summary>
    public static float Encode(double linear)
    {
        if (!(linear > 0))
            return 0;
        if (linear >= 1)
            return 1;
        return (float)(linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055);
    }

    /// <summary>The average and the largest pixel brightness.</summary>
    public (double Average, double Brightest) Brightness()
    {
        double sum = 0, brightest = 0;
        for (var i = 0; i < Rgb.Length; i += 3)
        {
            var value = Math.Max(Rgb[i], Math.Max(Rgb[i + 1], Rgb[i + 2]));
            sum += value;
            if (value > brightest)
                brightest = value;
        }
        var pixels = Rgb.Length / 3;
        return (pixels == 0 ? 0 : sum / pixels, brightest);
    }

    /// <summary>Writes a 320 x 180 JPEG, each of its pixels the average of the pixels it covers.</summary>
    public void SaveThumbnail(string path)
    {
        const int stride = ThumbnailWidth * 3;
        var bytes = new byte[stride * ThumbnailHeight];
        for (var oy = 0; oy < ThumbnailHeight; oy++)
        {
            int y0 = oy * Height / ThumbnailHeight, y1 = Math.Max(y0 + 1, (oy + 1) * Height / ThumbnailHeight);
            for (var ox = 0; ox < ThumbnailWidth; ox++)
            {
                int x0 = ox * Width / ThumbnailWidth, x1 = Math.Max(x0 + 1, (ox + 1) * Width / ThumbnailWidth);
                double r = 0, g = 0, b = 0;
                var count = 0;
                for (var y = y0; y < y1 && y < Height; y++)
                    for (var x = x0; x < x1 && x < Width; x++)
                    {
                        var at = (y * Width + x) * 3;
                        r += Rgb[at];
                        g += Rgb[at + 1];
                        b += Rgb[at + 2];
                        count++;
                    }
                var to = oy * stride + ox * 3;
                count = Math.Max(count, 1);
                bytes[to] = (byte)Math.Round(b / count * 255);
                bytes[to + 1] = (byte)Math.Round(g / count * 255);
                bytes[to + 2] = (byte)Math.Round(r / count * 255);
            }
        }
        var bitmap = BitmapSource.Create(ThumbnailWidth, ThumbnailHeight, 96, 96, PixelFormats.Bgr24, null, bytes, stride);
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
