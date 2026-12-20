using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

/// <summary>
/// A cover reduced to soft light. Base fills the window; Drift is the same light with feathered
/// edges, so it can turn slowly on top without showing a border.
/// </summary>
internal sealed record NightfallBlur(BitmapSource Base, BitmapSource Drift, double Brightness)
{
    private const int Small = 72, Large = 360;

    public static NightfallBlur? Create(BitmapSource image)
    {
        try
        {
            if (image.PixelWidth <= 0 || image.PixelHeight <= 0) return null;
            // Center-crop to a square, so wide images keep their proportions.
            int side = Math.Min(image.PixelWidth, image.PixelHeight);
            var square = new CroppedBitmap(image, new System.Windows.Int32Rect(
                (image.PixelWidth - side) / 2, (image.PixelHeight - side) / 2, side, side));
            double ratio = Small / (double)side;
            var thumb = new FormatConvertedBitmap(new TransformedBitmap(square, new ScaleTransform(ratio, ratio)), PixelFormats.Pbgra32, null, 0);
            int w = thumb.PixelWidth, h = thumb.PixelHeight;
            if (w < 1 || h < 1 || w > Small + 2 || h > Small + 2) return null;
            var raw = new byte[w * h * 4];
            thumb.CopyPixels(raw, w * 4, 0);

            var light = new float[w * h * 3];
            for (int i = 0; i < w * h; i++)
            {
                float missing = 255 - raw[i * 4 + 3]; // Transparent artwork sits on near-black.
                for (int c = 0; c < 3; c++) light[i * 3 + c] = raw[i * 4 + c] + missing * .05f;
            }
            var scratch = new float[light.Length];
            for (int pass = 0; pass < 2; pass++) Blur(light, scratch, w, h, 5);
            double brightness = 0;
            for (int i = 0; i < light.Length; i += 3) brightness += Math.Max(0, Luma(light, i));
            brightness = Math.Clamp(brightness / (light.Length / 3) / 255, 0, 1);
            Tone(light);
            // Enlarge here and smooth again; stretching a tiny bitmap on screen shows its pixel grid.
            light = Enlarge(light, w, h);
            scratch = new float[light.Length];
            for (int pass = 0; pass < 2; pass++) Blur(light, scratch, Large, Large, 8);
            return new NightfallBlur(Image(light, feather: false), Image(light, feather: true), brightness);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException
            or System.Runtime.InteropServices.COMException)
        {
            return null; // A bad thumbnail must never take the window down.
        }
    }

    /// <summary>Richer color at a consistent, moderate brightness, so white text reads on any cover.</summary>
    private static void Tone(float[] light)
    {
        double sum = 0;
        for (int i = 0; i < light.Length; i += 3) sum += Luma(light, i);
        double mean = Math.Max(4, sum / (light.Length / 3));
        // Dark covers stay dark and bright ones stay rich, within a range where white text is comfortable.
        double gain = Math.Clamp(mean, Math.Min(50, mean * 1.5), 82) / mean;
        double richness = 1.16 + .55 * Math.Max(0, 1 - gain);
        for (int i = 0; i < light.Length; i += 3)
        {
            // Rounding in the blur can leave black a hair below zero, which Pow would turn into NaN.
            for (int c = 0; c < 3; c++) light[i + c] = Math.Max(0, light[i + c]);
            double luma = Luma(light, i);
            double target = mean * gain * Math.Pow(luma / mean, 1.22);
            if (target > 70) target = 70 + 46 * (1 - Math.Exp(-(target - 70) / 46));
            // Dimmed yellow turns olive, so let it fall toward amber the way warm light does.
            float blue = light[i], green = light[i + 1], red = light[i + 2];
            if (red >= green * .92f && green > red * .56f && blue < green)
                light[i + 1] = green - (green - red * .56f) * .62f * (float)Math.Max(0, 1 - gain) * 1.5f * ((red - blue) / Math.Max(1, red));
            luma = Luma(light, i);
            for (int c = 0; c < 3; c++)
            {
                double vivid = luma + (light[i + c] - luma) * richness;
                light[i + c] = (float)Math.Clamp(luma > .5 ? vivid * target / luma : target, 0, 255);
            }
        }
    }

    private static double Luma(float[] p, int i) => .0722 * p[i] + .7152 * p[i + 1] + .2126 * p[i + 2];

    private static float[] Enlarge(float[] source, int w, int h)
    {
        var result = new float[Large * Large * 3];
        for (int y = 0; y < Large; y++)
        {
            double sy = Math.Clamp((y + .5) * h / Large - .5, 0, h - 1);
            int y0 = (int)sy, y1 = Math.Min(h - 1, y0 + 1);
            float fy = (float)(sy - y0);
            for (int x = 0; x < Large; x++)
            {
                double sx = Math.Clamp((x + .5) * w / Large - .5, 0, w - 1);
                int x0 = (int)sx, x1 = Math.Min(w - 1, x0 + 1);
                float fx = (float)(sx - x0);
                for (int c = 0; c < 3; c++)
                {
                    float top = source[(y0 * w + x0) * 3 + c] * (1 - fx) + source[(y0 * w + x1) * 3 + c] * fx;
                    float bottom = source[(y1 * w + x0) * 3 + c] * (1 - fx) + source[(y1 * w + x1) * 3 + c] * fx;
                    result[(y * Large + x) * 3 + c] = top * (1 - fy) + bottom * fy;
                }
            }
        }
        return result;
    }

    private static BitmapSource Image(float[] light, bool feather)
    {
        var random = new Random(91);
        var pixels = new byte[Large * Large * 4];
        for (int y = 0; y < Large; y++)
        for (int x = 0; x < Large; x++)
        {
            double alpha = 1;
            if (feather)
            {
                double dx = (x + .5) / Large * 2 - 1, dy = (y + .5) / Large * 2 - 1;
                double edge = Math.Clamp((1 - Math.Sqrt(dx * dx + dy * dy)) / .72, 0, 1);
                alpha = edge * edge * (3 - 2 * edge);
            }
            int i = y * Large + x;
            byte opacity = (byte)Math.Round(255 * alpha);
            for (int c = 0; c < 3; c++) // Dither hides banding in the darkest gradients.
                pixels[i * 4 + c] = (byte)Math.Clamp(light[i * 3 + c] * alpha + random.NextDouble(), 0, opacity);
            pixels[i * 4 + 3] = opacity;
        }
        var bitmap = BitmapSource.Create(Large, Large, 96, 96, PixelFormats.Pbgra32, null, pixels, Large * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Blur(float[] pixels, float[] scratch, int width, int height, int radius)
    {
        Axis(pixels, scratch, width, height, 3, width * 3, radius);
        Axis(scratch, pixels, height, width, width * 3, 3, radius);
    }

    private static void Axis(float[] source, float[] destination, int count, int lines, int stride, int lineStride, int radius)
    {
        int stop = count - 1, diameter = 2 * radius + 1;
        for (int line = 0; line < lines; line++)
        for (int channel = 0; channel < 3; channel++)
        {
            int start = line * lineStride + channel;
            double sum = 0;
            for (int i = -radius; i <= radius; i++) sum += source[start + Math.Clamp(i, 0, stop) * stride];
            for (int i = 0; i < count; i++)
            {
                destination[start + i * stride] = (float)(sum / diameter);
                sum += source[start + Math.Min(stop, i + radius + 1) * stride] - source[start + Math.Max(0, i - radius) * stride];
            }
        }
    }
}
