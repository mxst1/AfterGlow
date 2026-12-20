using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

/// <summary>The shared backdrop: the current cover as slow, soft light behind every view.</summary>
internal sealed class NightfallStage : FrameworkElement
{
    private const double FadeSeconds = .9;
    private static readonly Lazy<BitmapSource?> DemoCover = new(ReadDemoCover);
    private static readonly Lazy<ArtworkPalette?> DemoPalette = new(() => Artwork.Extract(DemoCover.Value));
    private static readonly Brush Void = Solid(Color.FromRgb(9, 8, 13));
    private static readonly Brush Shade = CreateShade();
    private static readonly Brush Center = CreateCenter();
    private static readonly Brush Grain = CreateGrain();

    private BitmapSource? artwork;
    private NightfallBlur? light, previous;
    private double fade = 1, energy, drift, lastClock = double.NaN, intensity = 1;
    private Color accent = Colors.White;
    private double reveal, night, rim, revealTo, nightTo, rimTo, rimClock;

    public NightfallStage()
    {
        Focusable = false;
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality); // Bilinear; the images are already smooth.
    }

    internal static BitmapSource? DemoArtwork => DemoCover.Value;
    internal static ArtworkPalette? DemoArtworkPalette => DemoPalette.Value;
    internal BitmapSource? SourceArtwork => artwork;
    internal double Energy => energy;

    /// <summary>A word landing in front, from 0 to 1: the cover leans in and the edge flares.</summary>
    public double Impact { get; set; }
    internal bool HasBlurredArtwork => light is not null;

    public void SetArtwork(BitmapSource source, Color accent, bool immediate)
    {
        if (this.accent != accent) { this.accent = accent; InvalidateVisual(); }
        if (immediate && fade < 1) { fade = 1; previous = null; InvalidateVisual(); }
        if (ReferenceEquals(artwork, source)) return;
        artwork = source;
        previous = immediate ? null : light;
        light = NightfallBlur.Create(source);
        fade = previous is null ? 1 : 0;
        InvalidateVisual();
    }

    /// <summary>What the scene in front needs, each from 0 to 1.</summary>
    /// <param name="reveal">The cover itself, drifting in and out of focus.</param>
    /// <param name="night">A near-black sky.</param>
    /// <param name="rim">Light running around the window's edge.</param>
    public void SetLook(double reveal, double night, double rim) => (revealTo, nightTo, rimTo) = (reveal, night, rim);

    /// <param name="clock">Elapsed seconds, not a song position.</param>
    public void SetFrame(double clock, double level, bool playing, bool reduceMotion, double intensity)
    {
        double dt = double.IsFinite(lastClock) ? Math.Clamp(clock - lastClock, 0, .1) : 0;
        lastClock = clock;
        bool moving = playing && !reduceMotion;
        double target = moving && double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        // Quick to rise and slow to fall, so the light breathes with the song instead of flashing.
        double next = energy + (target - energy) * (1 - Math.Exp(-dt / (target > energy ? .07 : .42)));
        bool changed = moving || fade < 1 || Math.Abs(next - energy) > .0005 || Math.Abs(this.intensity - intensity) > .001;
        energy = next;
        this.intensity = intensity;
        if (moving) drift += dt;
        if (!reduceMotion && rim > 0) { rimClock += dt * (playing ? .55 + energy * .9 : .22); changed = true; }
        double ease = reduceMotion ? 1 : 1 - Math.Exp(-dt / .28);
        foreach (var (now, to) in new[] { (reveal, revealTo), (night, nightTo), (rim, rimTo) }) changed |= Math.Abs(now - to) > .002;
        reveal = Near(reveal, revealTo); night = Near(night, nightTo); rim = Near(rim, rimTo);
        double Near(double from, double to) => Math.Abs(from - to) < .002 ? to : from + (to - from) * ease;
        if (fade < 1) { fade = Math.Min(1, fade + dt / FadeSeconds); if (fade >= 1) previous = null; }
        if (changed) InvalidateVisual();
    }

    /// <summary>A fixed moment of the motion, for still previews.</summary>
    internal void Pose(double drift, double energy) { this.drift = drift; this.energy = energy; fade = 1; previous = null; rimClock = drift * .3; (reveal, night, rim) = (revealTo, nightTo, rimTo); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        if (w <= 0 || h <= 0) return;
        var area = new Rect(0, 0, w, h);
        dc.PushClip(new RectangleGeometry(area));
        dc.DrawRectangle(Void, null, area);
        dc.PushOpacity(.34 + .66 * intensity);
        if (previous is not null) DrawLight(dc, previous, w, h);
        if (light is not null)
        {
            if (fade < 1) dc.PushOpacity(fade * fade * (3 - 2 * fade));
            DrawLight(dc, light, w, h);
            if (fade < 1) dc.Pop();
            if (reveal > .003) DrawCover(dc, light, w, h);
        }
        if (energy > .004)
        {
            var at = new Point(.5, 1.05);
            var bloom = new RadialGradientBrush { Center = at, GradientOrigin = at, RadiusX = .78, RadiusY = .72 };
            byte alpha = (byte)Math.Round(92 * energy * intensity);
            bloom.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, accent.R, accent.G, accent.B), 0));
            bloom.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha * .34), accent.R, accent.G, accent.B), .5));
            bloom.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1));
            bloom.Freeze();
            dc.DrawRectangle(bloom, null, area);
        }
        dc.Pop();
        dc.DrawRectangle(Shade, null, area);
        if (night > .003)
        {
            dc.PushOpacity(.82 * night);
            dc.DrawRectangle(Void, null, area);
            dc.Pop();
        }
        dc.DrawRectangle(Grain, null, area);
        if (rim > .003) DrawRim(dc, w, h);
        dc.Pop();
    }

    /// <summary>The cover fills the window, with soft patches of its own light wandering across it like shifting focus.</summary>
    private void DrawCover(DrawingContext dc, NightfallBlur soft, double w, double h)
    {
        if (artwork is null) return;
        dc.PushOpacity(reveal * (fade < 1 ? fade : 1));
        double scale = Math.Max(w / artwork.Width, h / artwork.Height) * (1.07 + .012 * energy + .022 * Impact);
        double iw = artwork.Width * scale, ih = artwork.Height * scale;
        double sway = Math.Sin(drift * .13) * .5, lift = Math.Cos(drift * .10) * .5;
        dc.DrawImage(artwork, new Rect((w - iw) / 2 + sway * w * .05, (h - ih) / 2 + lift * h * .05, iw, ih));
        // Bright covers are dimmed further, so white words always read.
        dc.PushOpacity(Math.Clamp(.95 * soft.Brightness - .02, 0, .66));
        dc.DrawRectangle(Void, null, new Rect(0, 0, w, h));
        dc.Pop();
        double reach = Math.Max(w, h);
        Haze(.50 + .46 * Math.Cos(drift * .19), .46 + .16 * Math.Sin(drift * .23), .90, .90);
        Haze(.50 - .50 * Math.Cos(drift * .15 + .6), .80 + .14 * Math.Cos(drift * .17), .74, .85);
        dc.DrawRectangle(Center, null, new Rect(0, 0, w, h));
        dc.Pop();

        void Haze(double x, double y, double size, double opacity)
        {
            dc.PushOpacity(opacity);
            dc.DrawImage(soft.Drift, new Rect(x * w - reach * size / 2, y * h - reach * size / 2, reach * size, reach * size));
            dc.Pop();
        }
    }

    /// <summary>The accent is softened for buttons; light needs its full color back.</summary>
    internal static Color Vivid(Color c)
    {
        double low = Math.Min(c.R, Math.Min(c.G, c.B)), high = Math.Max(c.R, Math.Max(c.G, c.B));
        if (high - low < 14) return c;
        byte Lift(byte v) => (byte)Math.Clamp((v - low * .72) * 255 / (high - low * .72), 0, 255);
        return Color.FromRgb(Lift(c.R), Lift(c.G), Lift(c.B));
    }

    /// <summary>Light running around the edge: bright stretches travel along it and swell with the music.</summary>
    private void DrawRim(DrawingContext dc, double w, double h)
    {
        double power = rim * (.35 + .65 * intensity), loop = 2 * (w + h), depth = Math.Min(w, h) * (.050 + .034 * energy + .020 * Impact);
        var glowing = Vivid(accent);
        Edge(new Rect(0, 0, w, depth), 0, w, new Point(0, 0), new Point(1, 0), new Point(0, 0), new Point(0, 1), new Rect(0, 0, w, 2.5));
        Edge(new Rect(w - depth, 0, depth, h), w, h, new Point(0, 0), new Point(0, 1), new Point(1, 0), new Point(0, 0), new Rect(w - 2.5, 0, 2.5, h));
        Edge(new Rect(0, h - depth, w, depth), w + h, w, new Point(1, 0), new Point(0, 0), new Point(0, 1), new Point(0, 0), new Rect(0, h - 2.5, w, 2.5));
        Edge(new Rect(0, 0, depth, h), 2 * w + h, h, new Point(0, 1), new Point(0, 0), new Point(0, 0), new Point(1, 0), new Rect(0, 0, 2.5, h));

        void Edge(Rect band, double from, double length, Point start, Point end, Point outer, Point inner, Rect line)
        {
            var along = new LinearGradientBrush { StartPoint = start, EndPoint = end };
            for (int i = 0; i <= 10; i++)
                along.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(255 * power * Strength((from + length * i / 10) / loop)), 255, 255, 255), i / 10.0));
            along.Freeze();
            var glow = new LinearGradientBrush { StartPoint = outer, EndPoint = inner };
            foreach (var (at, alpha) in new[] { (0.0, 255), (.09, 214), (.22, 120), (.46, 44), (.72, 11), (1.0, 0) })
                glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)alpha, glowing.R, glowing.G, glowing.B), at));
            glow.Freeze();
            var hot = new SolidColorBrush(Color.FromArgb(225, Pale(accent.R), Pale(accent.G), Pale(accent.B)));
            hot.Freeze();
            dc.PushOpacityMask(along);
            dc.DrawRectangle(glow, null, band);
            dc.DrawRectangle(hot, null, line);
            dc.Pop();
        }

        double Strength(double at)
        {
            double turn = at * Math.PI * 2;
            double wave = .5 + .5 * Math.Sin(turn - rimClock * 1.5), second = .5 + .5 * Math.Sin(2 * turn + rimClock * .9 + 1.4);
            return Math.Clamp(.10 + .72 * wave * wave + .26 * second * second + .30 * energy + .30 * Impact, 0, 1);
        }
        static byte Pale(byte c) => (byte)(c + (255 - c) * .55);
    }

    private void DrawLight(DrawingContext dc, NightfallBlur image, double w, double h)
    {
        double side = Math.Max(w, h) * 1.12;
        dc.DrawImage(image.Base, new Rect((w - side) / 2, (h - side) / 2, side, side));
        // Two feathered copies wander and turn against each other, so this never looks like a blurred photo.
        Layer(-.052, 1.30, .50 + .16 * Math.Sin(drift * .11), .42 + .15 * Math.Cos(drift * .09), 150, .62);
        Layer(.037, 1.02, .62 + .20 * Math.Cos(drift * .07 + 1), .66 + .14 * Math.Sin(drift * .10 + 2), 35, .50);

        void Layer(double speed, double size, double x, double y, double angle, double opacity)
        {
            double extent = side * size * (1 + .05 * energy);
            dc.PushOpacity(opacity);
            dc.PushTransform(new RotateTransform(angle + drift * speed * 57.3, x * w, y * h));
            dc.DrawImage(image.Drift, new Rect(x * w - extent / 2, y * h - extent / 2, extent, extent));
            dc.Pop();
            dc.Pop();
        }
    }

    private static Brush CreateShade()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(104, 7, 6, 11), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(46, 7, 6, 11), .28));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(52, 7, 6, 11), .62));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(138, 7, 6, 11), 1));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateCenter()
    {
        var brush = new RadialGradientBrush { Center = new Point(.5, .52), GradientOrigin = new Point(.5, .52), RadiusX = .46, RadiusY = .58 };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(96, 7, 5, 10), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(56, 7, 5, 10), .5));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 7, 5, 10), 1));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateGrain()
    {
        const int size = 192;
        var random = new Random(7);
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(random.Next(2) * 255);
            pixels[i + 3] = (byte)random.Next(0, 6);
        }
        var tile = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        tile.Freeze();
        var brush = new ImageBrush(tile) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, size, size) };
        brush.Freeze();
        return brush;
    }

    private static BitmapSource? ReadDemoCover()
    {
        try
        {
            var pack = Application.GetResourceStream(new Uri("Assets/Nightfall.jpg", UriKind.Relative));
            if (pack?.Stream is not Stream stream) return null;
            using (stream)
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 1672;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static Brush Solid(Color c) { var brush = new SolidColorBrush(c); brush.Freeze(); return brush; }
}
