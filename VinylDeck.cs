using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

/// <summary>Shared drawing for album sleeves.</summary>
internal static class Sleeve
{
    public static void Draw(DrawingContext dc, ImageSource? art, Rect box, double corner, double shadow = 1, double opacity = 1)
    {
        if (box.Width < 2 || box.Height < 2 || opacity < .01) return;
        if (opacity < 1) dc.PushOpacity(opacity);
        Shadow(dc, box, corner, shadow);
        var shape = new RectangleGeometry(box, corner, corner);
        dc.PushClip(shape);
        dc.DrawRectangle(Ink(24, 22, 30, 255), null, box);
        if (art is not null)
        {
            double scale = Math.Max(box.Width / art.Width, box.Height / art.Height), w = art.Width * scale, h = art.Height * scale;
            dc.DrawImage(art, new Rect(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h));
        }
        dc.Pop();
        // A faint inner edge keeps dark covers from dissolving into the backdrop.
        var rim = box;
        rim.Inflate(-.5, -.5);
        dc.DrawRoundedRectangle(null, new Pen(Ink(255, 255, 255, 26), 1), rim, corner, corner);
        if (opacity < 1) dc.Pop();
    }

    public static void Shadow(DrawingContext dc, Rect box, double corner, double strength)
    {
        if (strength <= 0) return;
        const int steps = 18;
        double reach = Math.Clamp(box.Width * .15, 6, 64) * strength;
        var ink = Ink(0, 0, 0, (byte)Math.Clamp(8 * strength, 1, 12));
        for (int i = 1; i <= steps; i++)
        {
            double grow = reach * Math.Pow(i / (double)steps, 1.5);
            var layer = box;
            layer.Inflate(grow - reach * .16, grow - reach * .16);
            layer.Offset(0, reach * .42);
            dc.DrawRoundedRectangle(ink, null, layer, corner + grow, corner + grow);
        }
    }

    public static SolidColorBrush Ink(byte r, byte g, byte b, byte a)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>Ease a value toward a target at a rate independent of frame timing.</summary>
    public static double Toward(double value, double target, double dt, double seconds)
    {
        double next = value + (target - value) * (1 - Math.Exp(-dt / seconds));
        return Math.Abs(next - target) < .0004 ? target : next;
    }
}

/// <summary>The large cover beside the lyrics. It settles back slightly while paused.</summary>
internal sealed class CoverView : FrameworkElement
{
    private ImageSource? art;
    private double size = 1, last = double.NaN;

    public CoverView()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(this, "Cover art");
    }

    public void SetFrame(double clock, bool playing, bool reduceMotion, ImageSource? artwork)
    {
        double dt = double.IsFinite(last) ? Math.Clamp(clock - last, 0, .1) : 0;
        last = clock;
        double next = reduceMotion ? 1 : Sleeve.Toward(size, playing ? 1 : .92, dt, .16);
        if (next == size && ReferenceEquals(art, artwork)) return;
        size = next;
        art = artwork;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double side = Math.Min(RenderSize.Width, RenderSize.Height) * size;
        if (side < 4) return;
        Sleeve.Draw(dc, art, new Rect((RenderSize.Width - side) / 2, (RenderSize.Height - side) / 2, side, side), Math.Clamp(side * .03, 6, 16));
    }
}

/// <summary>A record that slides out of its sleeve and turns at 33⅓ rpm while music plays.</summary>
internal sealed class VinylDeck : FrameworkElement
{
    private const double LabelSize = .335;
    private static readonly Lazy<BitmapSource> Disc = new(PressDisc);
    private ImageSource? art;
    private double last = double.NaN, rotation, slide;

    public VinylDeck()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(this, "Record and cover art");
    }

    /// <param name="clock">Elapsed seconds, not a song position.</param>
    public void SetFrame(double clock, bool playing, bool reduceMotion, ImageSource? artwork)
    {
        double dt = double.IsFinite(last) ? Math.Clamp(clock - last, 0, .1) : 0;
        last = clock;
        double next = reduceMotion ? 1 : Sleeve.Toward(slide, playing ? 1 : 0, dt, .30);
        bool turning = playing && !reduceMotion;
        if (next == slide && !turning && ReferenceEquals(art, artwork)) return;
        slide = next;
        art = artwork;
        if (turning) rotation = (rotation + dt * 200) % 360;
        InvalidateVisual();
    }

    internal void Pose(double slide, double rotation) { this.slide = slide; this.rotation = rotation; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        double size = Math.Min(h * .84, w / 1.80);
        if (size < 20) return;
        double radius = size * .485, reach = size * (-.20 + .37 * slide);
        double total = size + reach + radius;
        var sleeve = new Rect((w - total) / 2, (h - size) / 2 - size * .015, size, size);
        var hub = new Point(sleeve.Right + reach, sleeve.Top + size / 2);

        var disc = new Rect(hub.X - radius, hub.Y - radius, radius * 2, radius * 2);
        Sleeve.Shadow(dc, disc, radius, 1);
        dc.DrawImage(Disc.Value, disc); // The light stays put while the pressing turns under it.

        double label = radius * LabelSize;
        dc.PushTransform(new RotateTransform(rotation, hub.X, hub.Y));
        dc.PushClip(new EllipseGeometry(hub, label, label));
        var paper = new Rect(hub.X - label, hub.Y - label, label * 2, label * 2);
        dc.DrawRectangle(Sleeve.Ink(40, 36, 48, 255), null, paper);
        if (art is not null)
        {
            double scale = Math.Max(paper.Width / art.Width, paper.Height / art.Height), iw = art.Width * scale, ih = art.Height * scale;
            dc.DrawImage(art, new Rect(hub.X - iw / 2, hub.Y - ih / 2, iw, ih));
        }
        dc.Pop();
        dc.Pop();
        dc.DrawEllipse(null, new Pen(Sleeve.Ink(0, 0, 0, 120), Math.Max(1, radius * .008)), hub, label, label);
        dc.DrawEllipse(null, new Pen(Sleeve.Ink(255, 255, 255, 30), 1), hub, label * .36, label * .36);
        dc.DrawEllipse(Sleeve.Ink(12, 11, 16, 255), new Pen(Sleeve.Ink(255, 255, 255, 70), 1), hub, radius * .022, radius * .022);

        Sleeve.Draw(dc, art, sleeve, Math.Clamp(size * .016, 4, 9));
    }

    /// <summary>Shades every point of the record, which vector rings can't do convincingly.</summary>
    private static BitmapSource PressDisc()
    {
        const int size = 1100;
        const double half = size / 2.0;
        var random = new Random(33);
        var groove = new double[size];
        double run = 0;
        for (int i = 0; i < size; i++) { run = run * .55 + (random.NextDouble() - .5); groove[i] = run; }
        double[] gaps = [.47, .585, .69, .80, .895];

        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            double dx = (x + .5 - half) / half, dy = (y + .5 - half) / half, r = Math.Sqrt(dx * dx + dy * dy);
            double alpha = Math.Clamp((1 - r) * half, 0, 1);
            if (alpha <= 0) continue;
            double angle = Math.Atan2(dy, dx), tone = 15;
            bool smooth = r is < .40 or > .972;
            foreach (double gap in gaps) smooth |= Math.Abs(r - gap) < .0035;
            double texture = smooth ? 0 : groove[(int)(r * (size - 1))];

            // Grooves reflect a lamp as bright wedges that run through the center.
            double Wedge(double at, double tightness) => Math.Pow(Math.Abs(Math.Cos(angle - at)), tightness);
            double sheen = 58 * Wedge(-.92, 22) + 34 * Wedge(-.66, 70) + 20 * Wedge(.75, 34) + 12 * Wedge(-1.35, 120);
            tone += sheen * (smooth ? .42 : .80 + .34 * texture) * Math.Clamp((r - .30) * 3.2, 0, 1);
            tone += texture * 4.2;
            if (r > .985) tone += 46 * Math.Max(0, Math.Cos(angle + .92)) + 8; // Light catching the outer lip.
            int i = (y * size + x) * 4;
            byte Level(double value) => (byte)(Math.Clamp(value, 0, 255) * alpha);
            pixels[i] = Level(tone * 1.06);
            pixels[i + 1] = Level(tone * .985);
            pixels[i + 2] = Level(tone);
            pixels[i + 3] = (byte)Math.Round(255 * alpha);
        }
        var disc = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
        disc.Freeze();
        return disc;
    }
}
