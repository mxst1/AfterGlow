using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

internal readonly record struct GlowPalette(string Name, Color Key, Color A, Color B, Color C);

/// <summary>The four moods, and the soft abstract artwork that stands in when a track has no cover.</summary>
internal static class Glow
{
    public static readonly GlowPalette[] Palettes =
    [
        new("Ultraviolet", Color.FromRgb(205,189,255), Color.FromRgb(97,57,229), Color.FromRgb(37,22,105), Color.FromRgb(159,77,239)),
        new("Solar Flare", Color.FromRgb(255,193,154), Color.FromRgb(219,85,61), Color.FromRgb(119,28,49), Color.FromRgb(254,145,75)),
        new("Blue Hour", Color.FromRgb(156,236,242), Color.FromRgb(25,101,209), Color.FromRgb(11,48,121), Color.FromRgb(30,208,202)),
        new("Rose Quartz", Color.FromRgb(255,180,221), Color.FromRgb(190,54,151), Color.FromRgb(79,23,109), Color.FromRgb(241,103,177))
    ];

    private static readonly BitmapSource?[] Drawn = new BitmapSource?[Palettes.Length];

    public static BitmapSource Art(int palette)
    {
        palette = Math.Clamp(palette, 0, Palettes.Length - 1);
        return Drawn[palette] ??= Draw(Palettes[palette]);
    }

    private static BitmapSource Draw(GlowPalette colors)
    {
        const int size = 480;
        // Overlapping pools of light on bent coordinates, so the result reads as a fold rather than blobs.
        (Color Ink, double X, double Y, double Spread, double Weight)[] pools =
        [
            (colors.B, .10, .06, .42, 1.3), (colors.A, .86, .20, .36, 1.25), (colors.C, .64, .58, .24, 1.15),
            (colors.Key, .40, .70, .15, .85), (colors.B, .95, .95, .40, 1.5), (colors.A, .06, .84, .30, 1.0)
        ];
        var grain = new Random(4073);
        var data = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            double u = x / (double)size, v = y / (double)size;
            double bendU = u + .10 * Math.Sin(v * 5.2 + .6), bendV = v + .13 * Math.Sin(u * 4.1 + 1.1);
            double r = 0, g = 0, b = 0, total = .0001;
            foreach (var pool in pools)
            {
                double dx = bendU - pool.X, dy = bendV - pool.Y;
                double weight = pool.Weight * Math.Exp(-(dx * dx + dy * dy) / (pool.Spread * pool.Spread));
                r += pool.Ink.R * weight; g += pool.Ink.G * weight; b += pool.Ink.B * weight;
                total += weight;
            }
            double noise = (grain.NextDouble() - .5) * 9;
            int i = (y * size + x) * 4;
            data[i] = Level(b / total + noise);
            data[i + 1] = Level(g / total + noise);
            data[i + 2] = Level(r / total + noise);
            data[i + 3] = 255;
        }
        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, data, size * 4);
        image.Freeze();
        return image;
    }

    private static byte Level(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
}
