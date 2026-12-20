using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

/// <summary>Neon: each line is a sign over a wet street. Orbit: words circle the cover. Embers: words form from sparks and burn away.</summary>
internal sealed partial class WordScene
{
    private readonly record struct Spot(double X, double Y, double Size);

    private readonly Dictionary<int, Spot[]> blocks = new();
    private Size blockSize;
    private double blockMiddle, blockTall;

    /// <summary>The cover that Orbit's words travel around.</summary>
    internal BitmapSource? Cover { get; set; }

    /// <summary>Sets a page like a poster: up to three rows, each sized to fill the same width.</summary>
    private Spot[] BlockOf(int p, double w, double h, double middle, double tall)
    {
        if (blockSize != new Size(w, h) || blockMiddle != middle || blockTall != tall) { blocks.Clear(); (blockSize, blockMiddle, blockTall) = (new Size(w, h), middle, tall); }
        if (blocks.TryGetValue(p, out var spots)) return spots;
        var (first, last) = (pages[p].First, pages[p].Last);
        const double space = 27;
        double[] wide = Enumerable.Range(first, last - first + 1).Select(i => ShapeOf(words[i].Text).Advance).ToArray();
        double total = wide.Sum() + space * (wide.Length - 1);
        int rows = Math.Min(wide.Length, total < 560 ? 1 : total < 1250 ? 2 : 3);
        var starts = new List<int> { 0 };
        double run = 0;
        for (int i = 0; i < wide.Length && starts.Count < rows; i++)
        {
            run += wide[i] + space;
            if (run >= total * starts.Count / rows - wide[Math.Min(i + 1, wide.Length - 1)] * .4 && i + 1 < wide.Length) starts.Add(i + 1);
        }
        var sizes = new double[starts.Count];
        for (int r = 0; r < starts.Count; r++) sizes[r] = Math.Clamp(w * .66 / RowWidth(r) * 100, h * .09, h * (starts.Count == 1 ? .25 : .20));
        double height = sizes.Sum() * 1.02;
        double fit = Math.Min(1, h * tall / height);
        for (int r = 0; r < sizes.Length; r++) sizes[r] = Math.Min(sizes[r] * fit, w * .86 / RowWidth(r) * 100);
        bool leftward = words[first].Text.Any(c => c is >= '\u0590' and <= '\u08FF');
        spots = new Spot[wide.Length];
        double y = h * middle - sizes.Sum() * 1.02 / 2;
        for (int r = 0; r < starts.Count; r++)
        {
            double size = sizes[r], x = -RowWidth(r) * size / 200;
            for (int i = starts[r]; i < RowEnd(r); i++)
            {
                double centre = x + wide[i] * size / 200;
                spots[i] = new Spot(w / 2 + (leftward ? -centre : centre), y + size * .51, size);
                x += (wide[i] + space) * size / 100;
            }
            y += size * 1.02;
        }
        return blocks[p] = spots;

        int RowEnd(int r) => r + 1 < starts.Count ? starts[r + 1] : wide.Length;
        double RowWidth(int r) => Math.Max(40, wide[starts[r]..RowEnd(r)].Sum() + space * (RowEnd(r) - starts[r] - 1));
    }

    // ---- Neon ----

    private sealed record Tube(BitmapSource Off, BitmapSource On, Rect Area);
    private readonly Dictionary<(string, int), Tube> tubes = new();
    private static readonly Brush Bricks = CreateBricks();

    private void DrawNeon(DrawingContext dc, double w, double h)
    {
        const double middle = .465, tall = .44;
        double floor = h * .755;
        bool made = false; // Build at most one new sign part per frame.
        var sign = new DrawingGroup();
        var wall = new List<(Point At, double Radius, Color Color)>();
        using (var draw = sign.Open())
            for (int p = 0; p < pages.Length; p++)
            {
                var page = pages[p];
                if (page.Start - 2.5 > time) break;
                if (time > page.Leave + .3) continue;
                bool soon = time < page.Start - .3;
                var spots = BlockOf(p, w, h, middle, tall);
                double leaving = time - page.Leave, shown = Smooth((time - page.Start + .3) / .22) * (1 - Smooth(leaving / .28));
                for (int i = page.First; i <= page.Last; i++)
                {
                    var spot = spots[i - page.First];
                    int ink = (p + (spot.Y > spots[0].Y + 1 ? 1 : 0)) % 2;
                    if (!tubes.ContainsKey((words[i].Text, ink)))
                    {
                        if (soon && made) continue;
                        made = true;
                    }
                    var tube = TubeOf(words[i].Text, ink);
                    if (soon) continue;
                    double on = Lit(i) * (leaving <= 0 ? 1 : Noise((int)(leaving / .04) + i * 17, 73) > leaving / .26 ? .9 : 0);
                    draw.PushTransform(new MatrixTransform(spot.Size / 100, 0, 0, spot.Size / 100, spot.X, spot.Y));
                    draw.PushOpacity(.75 * shown);
                    draw.DrawImage(tube.Off, tube.Area);
                    draw.Pop();
                    if (on > .01)
                    {
                        draw.PushOpacity(Math.Min(1, on * (Pulse is null ? 1 : .84 + .24 * Kick)));
                        draw.DrawImage(tube.On, tube.Area);
                        draw.Pop();
                        wall.Add((new Point(spot.X, spot.Y), spot.Size * (1.1 + ShapeOf(words[i].Text).Bounds.Width / 170), Fade(NeonInk(ink), .19 * on * (1 + .75 * energy))));
                    }
                    draw.Pop();
                }
            }

        if (show > .01)
        {
            using (var draw = sign.Append()) NeonShow(draw, w, h, floor);
            for (int i = 0; i < 5; i++)
                wall.Add((new Point(w * (.26 + .12 * i), h * .56), h * .24, Fade(NeonInk(i % 2), (.07 + .16 * Band(Math.Abs(i - 2) / 2.2)) * show)));
        }

        // The sign lights the bricks behind it. Mortar only shows where light falls.
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, floor)));
        foreach (var (at, radius, color) in wall) Light(at, radius * 1.5, radius * 1.15, color);
        dc.DrawRectangle(Bricks, null, new Rect(0, 0, w, floor));
        dc.Pop();

        var ground = new LinearGradientBrush(Color.FromArgb(235, 5, 4, 9), Color.FromArgb(150, 5, 4, 9), 90);
        ground.Freeze();
        dc.DrawRectangle(ground, null, new Rect(0, floor, w, h - floor));
        var curb = new LinearGradientBrush(Color.FromArgb(0, 5, 4, 9), Color.FromArgb(235, 5, 4, 9), 90);
        curb.Freeze();
        dc.DrawRectangle(curb, null, new Rect(0, floor - h * .05, w, h * .05 + .5));
        foreach (var (at, radius, color) in wall) Light(new Point(at.X, floor + h * .035), radius * 1.6, h * .10, Fade(color, color.A / 255.0 * 1.5));

        // A wet street: the sign upside down, torn sideways by ripples and lost toward the viewer.
        const int strips = 22;
        double deep = h - floor, squash = .62;
        for (int k = 0; k < strips; k++)
        {
            double y = deep * k / strips, away = k / (double)strips;
            double slide = (Math.Sin(k * 1.7 + time * 2.3) + .6 * Math.Sin(k * .63 - time * 1.4)) * h * (.0012 + .0065 * away);
            dc.PushClip(new RectangleGeometry(new Rect(0, floor + y, w, deep / strips + .6)));
            dc.PushOpacity(.62 * Math.Pow(1 - away, 1.3));
            dc.PushTransform(new MatrixTransform(1, 0, 0, -squash, slide, floor + floor * squash - h * .045));
            dc.DrawDrawing(sign);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
        dc.DrawDrawing(sign);

        // Rain, brightest where it passes the light.
        double glow = Math.Min(1, wall.Count * .3);
        for (int i = 0; i < 70; i++)
        {
            double speed = 1.5 + .9 * Noise(i, 74), fall = Noise(i, 75) + time * speed;
            int lap = (int)Math.Floor(fall);
            double y = (fall - lap) * 1.15 * h - h * .08, x = Noise(i + lap * 131, 76) * w * 1.1 - w * .05, length = h * (.022 + .03 * Noise(i, 77));
            if (y > floor + deep * Noise(i + lap * 131, 78)) continue;
            double light = (.05 + .17 * glow * Math.Exp(-Math.Pow((y / h - middle) / .3, 2))) * (.5 + Noise(i, 79));
            dc.DrawLine(new Pen(Ink(light), Math.Max(.8, h * .0011)), new Point(x, y), new Point(x - length * .10, y + length));
        }

        void Light(Point at, double rx, double ry, Color color)
        {
            var brush = new RadialGradientBrush();
            brush.GradientStops.Add(new GradientStop(color, 0));
            brush.GradientStops.Add(new GradientStop(Fade(color, color.A / 255.0 * .42), .42));
            brush.GradientStops.Add(new GradientStop(Fade(color, 0), 1));
            brush.Freeze();
            dc.DrawEllipse(brush, null, at, rx, ry);
        }
    }

    /// <summary>How bright a tube is: it stutters on as the word is sung, then hums.</summary>
    private double Lit(int i)
    {
        double age = time - words[i].Start + .03;
        if (age < 0) return 0;
        if (age < .30) return Noise((int)(age / .05) + i * 31, 70) > .50 - age * 1.7 ? 1 : .12;
        double hum = 1 - .07 * Noise((int)(time * 22) + i * 53, 71);
        return Noise((int)(time * 9) + i * 97, 72) > .994 ? .4 : hum;
    }

    private Color NeonInk(int which)
    {
        var c = Deep(1);
        if (which == 0) return c;
        // The second tube color sits a third of the way around the color wheel.
        double high = Math.Max(c.R, Math.Max(c.G, c.B)), low = Math.Min(c.R, Math.Min(c.G, c.B));
        if (high - low < 20) return Color.FromRgb(120, 200, 255);
        double hue = high == c.R ? (c.G - c.B) / (high - low) : high == c.G ? 2 + (c.B - c.R) / (high - low) : 4 + (c.R - c.G) / (high - low);
        hue = (hue - 2.1 + 12) % 6;
        double x = 1 - Math.Abs(hue % 2 - 1);
        var (r, g, b) = (int)hue switch { 0 => (1.0, x, 0.0), 1 => (x, 1.0, 0.0), 2 => (0.0, 1.0, x), 3 => (0.0, x, 1.0), 4 => (x, 0.0, 1.0), _ => (1.0, 0.0, x) };
        return Color.FromRgb((byte)(55 + 200 * r), (byte)(55 + 200 * g), (byte)(55 + 200 * b));
    }

    private static Color Fade(Color c, double opacity) => Color.FromArgb((byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B);

    private Tube TubeOf(string text, int ink)
    {
        if (tubes.TryGetValue((text, ink), out var tube)) return tube;
        if (tubes.Count > 48) tubes.Clear();
        var shape = ShapeOf(text);
        const double scale = 1.8;
        var area = Rect.Inflate(shape.Bounds, 34, 34);
        var color = NeonInk(ink);
        var hot = Color.FromRgb((byte)(255 - (255 - color.R) * .14), (byte)(255 - (255 - color.G) * .14), (byte)(255 - (255 - color.B) * .14));
        tube = new Tube(
            Paint((Color.FromArgb(255, 20, 17, 26), 6.5), (Color.FromArgb(255, 66, 60, 76), 3.4), (Color.FromArgb(120, 120, 112, 132), 1.0)),
            Paint((Fade(color, .030), 64), (Fade(color, .045), 48), (Fade(color, .07), 34), (Fade(color, .11), 23), (Fade(color, .20), 14), (Fade(color, .95), 6.6), (hot, 3.0)), area);
        return tubes[(text, ink)] = tube;

        BitmapSource Paint(params (Color Color, double Width)[] strokes)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, -area.X * scale, -area.Y * scale));
                foreach (var (stroke, width) in strokes)
                    dc.DrawGeometry(null, new Pen(new SolidColorBrush(stroke), width) { LineJoin = PenLineJoin.Round }, shape.Outline);
            }
            var bitmap = new RenderTargetBitmap(Math.Clamp((int)(area.Width * scale), 1, 3000), Math.Clamp((int)(area.Height * scale), 1, 600), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
    }

    private static Brush CreateBricks()
    {
        var mortar = new Pen(new SolidColorBrush(Color.FromArgb(120, 4, 3, 8)), 2.2);
        var lip = new Pen(new SolidColorBrush(Color.FromArgb(12, 255, 255, 255)), 1);
        var tile = new DrawingGroup();
        using (var dc = tile.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 72, 48));
            foreach (double y in new[] { 0.0, 24 })
            {
                dc.DrawLine(mortar, new Point(0, y + 1), new Point(72, y + 1));
                dc.DrawLine(lip, new Point(0, y + 3), new Point(72, y + 3));
            }
            dc.DrawLine(mortar, new Point(18, 0), new Point(18, 24));
            dc.DrawLine(mortar, new Point(54, 24), new Point(54, 48));
        }
        var brush = new DrawingBrush(tile) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 72, 48), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 72, 48), ViewboxUnits = BrushMappingMode.Absolute };
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        brush.Freeze();
        return brush;
    }

    // ---- Orbit ----

    private double[] track = []; // Where each word sits along the ring, at a font size of 100.

    private void DrawOrbit(DrawingContext dc, double w, double h)
    {
        if (track.Length != words.Length)
        {
            track = new double[words.Length];
            for (int i = 1; i < track.Length; i++)
                track[i] = track[i - 1] + (ShapeOf(words[i - 1].Text).Advance + ShapeOf(words[i].Text).Advance) / 2 + 52;
        }
        double front = words.Length == 0 ? 0 : Math.Max(0, Travel(time));
        int at = Math.Min(words.Length - 1, (int)front);
        if (words.Length == 0) at = -1;
        double along = at < 0 ? 0 : track[at] + (at + 1 < track.Length ? (track[at + 1] - track[at]) * (front - at) : 0);
        double Wide(int i) => ShapeOf(words[i].Text).Bounds.Width;
        double frontWide = at < 0 ? 0 : Wide(at) + (at + 1 < words.Length ? (Wide(at + 1) - Wide(at)) * (front - at) : 0);
        double size = h * .125, radius = Math.Max(h * .46, Math.Min(w * .335, h * .78)), tilt = h * .145;
        var middle = new Point(w / 2, h * .525);
        bool leftward = at >= 0 && words[at].Text.Any(c => c is >= '\u0590' and <= '\u08FF');
        int current = LastStarting(time);

        DrawField(dc, time * .010, w, h);
        Glow(dc, middle, h * (.50 + .05 * energy), .34 + .25 * energy);
        Dust(back: true);
        Ring(back: true);
        if (show > .01) OrbitShow(dc, middle, radius, tilt, h, back: true);
        var near = new List<(double Z, int I, double Angle)>();
        for (int i = at; i >= 0; i--) if (!Add(i)) break;
        for (int i = at + 1; i < words.Length; i++) if (!Add(i)) break;
        near.Sort((a, b) => a.Z.CompareTo(b.Z));
        foreach (var (z, i, angle) in near) if (z < 0) Word(i, angle, z);
        DrawSleeve();
        Dust(back: false);
        Ring(back: false);
        if (show > .01) OrbitShow(dc, middle, radius, tilt, h, back: false);
        foreach (var (z, i, angle) in near) if (z >= 0) Word(i, angle, z);

        bool Add(int i)
        {
            double angle = (track[i] - along) * size / 100 / radius;
            angle += .23 * frontWide * size / 100 / radius * Math.Tanh(angle * 4); // Make room for the larger word in front.
            if (Math.Abs(angle) > 3.1) return false; // Once around is enough.
            near.Add((Math.Cos(angle), i, angle));
            return true;
        }

        void Word(int i, double angle, double z)
        {
            double sin = Math.Sin(angle) * (leftward ? -1 : 1), depth = 1 / (1 + .42 * (1 - z));
            if (Math.Abs(z) < .05) return;
            double age = time - words[i].Start, live = i == current ? 1 : 0;
            double hit = i == current ? Math.Exp(-5 * Math.Max(0, age)) : 0;
            double pop = 1 + (.34 * Smooth((z - .80) / .20) + .12 * hit) * Math.Min(1, w * .62 / Math.Max(1, ShapeOf(words[i].Text).Bounds.Width * size * .0146));
            double scale = size / 100 * depth * pop;
            double x = middle.X + sin * radius * (.62 + .38 * depth), y = middle.Y + z * tilt + angle * h * .030;
            // Each word lies along the ring, so it turns away, thins, and reads backward behind the cover.
            var place = new Matrix(z * scale, -sin * tilt / radius * scale, 0, scale, x, y);
            double opacity = (z > 0 ? .30 + .70 * z : .30 + .12 * z) * (1 - Smooth((Math.Abs(angle) - 2.2) / .9));
            var shape = ShapeOf(words[i].Text);
            dc.PushOpacity(opacity);
            dc.PushTransform(new MatrixTransform(place));
            if (live > 0)
            {
                dc.PushOpacity(Math.Min(1, .65 + .5 * hit + .2 * energy));
                dc.DrawImage(HaloOf(shape), shape.HaloArea);
                dc.Pop();
            }
            dc.DrawGeometry(live > 0 ? Brushes.White : Air(Math.Clamp(1 - z, .12, 1)), null, shape.Outline);
            dc.Pop();
            dc.Pop();
        }

        void Ring(bool back)
        {
            foreach (double wide in new[] { 1.0, 1.13 })
            {
                var arc = new StreamGeometry();
                using (var draw = arc.Open())
                {
                    draw.BeginFigure(new Point(middle.X - radius * wide, middle.Y), false, false);
                    draw.ArcTo(new Point(middle.X + radius * wide, middle.Y), new Size(radius * wide, tilt * 1.25 * wide), 0, false, back ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, false);
                }
                arc.Freeze();
                dc.DrawGeometry(null, new Pen(Ink((back ? .10 : .20) / wide), Math.Max(.8, h * .0013)), arc);
            }
        }

        void Dust(bool back)
        {
            double turn = along * size / 100 / radius * .55 + time * .06 + spin * .8;
            for (int i = 0; i < 150; i++)
            {
                double angle = Noise(i, 80) * Math.PI * 2 - turn * (.8 + .4 * Noise(i, 81)), z = Math.Cos(angle);
                if (z < 0 != back) continue;
                double wide = .94 + .30 * Noise(i, 82), dot = h * (.0008 + .0019 * Noise(i, 83)) * (1 + .35 * z);
                dc.DrawEllipse(i % 4 == 0 ? Ink(.65 * (.55 + .45 * z)) : new SolidColorBrush(Deep(.75 * (.55 + .45 * z))), null,
                    new Point(middle.X + Math.Sin(angle) * radius * wide, middle.Y + z * tilt * 1.25 * wide + (Noise(i, 84) - .5) * h * .018), dot, dot);
            }
        }

        void DrawSleeve()
        {
            if (Cover is null) return;
            double side = h * (.33 + .016 * energy + .05 * show), sway = Math.Sin(time * .55), lean = Math.Cos(time * .41) * .035;
            dc.PushTransform(new MatrixTransform(new Matrix(1 - .07 * Math.Abs(sway), lean * sway, 0, 1, middle.X, middle.Y - h * .035 + Math.Sin(time * .8) * h * .006)));
            var tile = new Rect(-side / 2, -side / 2, side, side);
            for (int k = 5; k > 0; k--)
            {
                var dark = new SolidColorBrush(Color.FromArgb(34, 0, 0, 0));
                dark.Freeze();
                dc.DrawRoundedRectangle(dark, null, Rect.Offset(Rect.Inflate(tile, k * h * .006, k * h * .006), 0, h * .012), h * .03, h * .03);
            }
            var art = new ImageBrush(Cover) { Stretch = Stretch.UniformToFill };
            art.Freeze();
            dc.DrawRoundedRectangle(art, null, tile, h * .016, h * .016);
            // A slow sheen, as if the cover were turning under a light.
            double sheen = .5 + .9 * sway;
            var shine = new LinearGradientBrush { StartPoint = new Point(sheen - .5, 0), EndPoint = new Point(sheen + .5, 1) };
            shine.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), .25));
            shine.GradientStops.Add(new GradientStop(Color.FromArgb(38, 255, 255, 255), .5));
            shine.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), .75));
            shine.Freeze();
            dc.DrawRoundedRectangle(shine, new Pen(Ink(.28), Math.Max(1, h * .0014)), tile, h * .016, h * .016);
            dc.Pop();
        }
    }

    // ---- Embers ----

    private readonly Dictionary<string, Point[]> grains = new();
    private WriteableBitmap? fire;
    private int[] heat = [], flame = [];
    private readonly int[] glowing = new int[512];
    private Color glowingFor;

    private void DrawEmbers(DrawingContext dc, double w, double h)
    {
        const double middle = .50, tall = .50;
        double zoom = Math.Min(1, 960 / w);
        int width = Math.Max(1, (int)(w * zoom)), height = Math.Max(1, (int)(h * zoom));
        if (fire is null || fire.PixelWidth != width || fire.PixelHeight != height)
        {
            fire = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            heat = new int[width * height];
            flame = new int[width * height];
        }
        Array.Clear(heat);

        // Coals below the window's edge, and sparks rising off them.
        var coals = new RadialGradientBrush { Center = new Point(.5, 1), GradientOrigin = new Point(.5, 1), RadiusX = .75, RadiusY = .95 };
        coals.GradientStops.Add(new GradientStop(Deep(.34 + .30 * energy), 0));
        coals.GradientStops.Add(new GradientStop(Deep(.11 + .10 * energy), .45));
        coals.GradientStops.Add(new GradientStop(Deep(0), 1));
        coals.Freeze();
        dc.DrawRectangle(coals, null, new Rect(0, h * .45, w, h * .55));
        for (int i = 0; i < 240; i++)
        {
            double rise = Noise(i, 90) + time * (.05 + .10 * Noise(i, 91));
            int lap = (int)Math.Floor(rise);
            rise -= lap;
            double x = Noise(i + lap * 211, 92) * w + Math.Sin(time * (.6 + Noise(i, 93)) + i) * h * .035 + rise * h * .10, y = h * (1.04 - 1.1 * rise);
            double flicker = .6 + .4 * Math.Sin(time * (7 + 6 * Noise(i, 94)) + i * 3);
            Spark(x, y, 420 * Math.Sin(Math.PI * Math.Pow(rise, .6)) * flicker * (.35 + .65 * Noise(i, 95)), Noise(i, 96) > .8);
        }

        EmbersShow(w, h, Spark);
        bool made = false;
        for (int p = 0; p < pages.Length; p++)
        {
            var page = pages[p];
            if (page.Start - 2.5 > time) break;
            if (time > page.Leave + 1.9) continue;
            var spots = BlockOf(p, w, h, middle, tall);
            double left = double.MaxValue, right = double.MinValue;
            for (int i = page.First; i <= page.Last; i++)
            {
                if (!grains.ContainsKey(words[i].Text) && !made) { GrainsOf(words[i].Text); made = true; }
                double half = ShapeOf(words[i].Text).Bounds.Width * spots[i - page.First].Size / 200;
                left = Math.Min(left, spots[i - page.First].X - half);
                right = Math.Max(right, spots[i - page.First].X + half);
            }
            const double sweep = .20;
            double burning = time - page.Leave, edge = left + (right - left) * burning / sweep;
            for (int i = page.First; i <= page.Last; i++)
            {
                double age = time - words[i].Start;
                if (age < -.24) break;
                var spot = spots[i - page.First];
                var shape = ShapeOf(words[i].Text);
                double scale = spot.Size / 100;
                if (age < .42 || burning > -.02) Sparks(i, spot, scale, age, burning, left, right, sweep);
                double solid = Smooth((age + .015) / .12);
                if (solid <= 0 || burning > sweep + .1) continue;
                if (burning < 0)
                {
                    // Standing words smolder.
                    double wide = shape.Bounds.Width * scale;
                    for (int k = 0; k < 16; k++)
                    {
                        double rise = Noise(k + i * 37, 110) + time * (.45 + .5 * Noise(k, 111));
                        int lap = (int)Math.Floor(rise);
                        rise -= lap;
                        double from = Noise(k + i * 37 + lap * 613, 112);
                        Spark(spot.X + (from - .5) * wide + rise * rise * h * .05, spot.Y + (shape.Bounds.Top + shape.Bounds.Height * .25) * scale - rise * h * .10,
                            330 * solid * Math.Pow(1 - rise, 1.5) * Math.Min(1, rise * 8), k % 5 == 0);
                    }
                }

                // White-hot when it lands, then it cools.
                double hot = Math.Exp(-2.6 * Math.Max(0, age));
                if (burning > 0)
                {
                    var burn = new LinearGradientBrush(Colors.Transparent, Colors.White, new Point(edge, 0), new Point(edge + h * .10, 0)) { MappingMode = BrushMappingMode.Absolute };
                    burn.Freeze();
                    dc.PushOpacityMask(Masked(burn, spot, shape, scale));
                }
                dc.PushOpacity(solid);
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, spot.X, spot.Y));
                dc.PushOpacity(Math.Min(1, .38 + .62 * hot + .25 * energy));
                dc.DrawImage(HaloOf(shape), shape.HaloArea);
                dc.Pop();
                var ink = Ember(hot, shape.Bounds);
                dc.DrawGeometry(ink, null, shape.Outline);
                dc.Pop();
                dc.Pop();
                if (burning > 0) dc.Pop();
            }
        }

        if (glowingFor != Deep(1)) BuildFlame();
        for (int i = 0; i < heat.Length; i++) flame[i] = glowing[Math.Min(511, heat[i])];
        fire.WritePixels(new Int32Rect(0, 0, width, height), flame, width * 4, 0);
        dc.DrawImage(fire, new Rect(0, 0, w, h));

        void Sparks(int i, Spot spot, double scale, double age, double burning, double left, double right, double sweep)
        {
            var points = GrainsOf(words[i].Text);
            double force = h * .001;
            for (int k = 0; k < points.Length; k++)
            {
                int id = k + i * 1009;
                double x = spot.X + points[k].X * scale, y = spot.Y + points[k].Y * scale, light;
                double gone = burning - sweep * (x - left) / Math.Max(1, right - left) - .05 * Noise(id, 97);
                if (gone > 0)
                {
                    // Torn off by the wind, curling as it cools.
                    double life = .40 + .95 * Math.Pow(Noise(id, 98), 2), u = gone / life;
                    if (u >= 1) continue;
                    double push = gone * gone * (160 + 340 * Noise(id, 99)) + gone * (70 + 170 * Noise(id, 100));
                    double curl = gone * 85;
                    x += (push * 1.25 + Math.Sin(y * .021 / (h / 760) + gone * 5 + Noise(id, 101) * 2) * curl) * force;
                    y -= (push * .62 + Math.Cos(x * .017 / (h / 760) + gone * 4 + Noise(id, 102) * 2) * curl - 16 * gone) * force;
                    light = 360 * Math.Pow(1 - u, 1.5);
                }
                else
                {
                    // Rushing in from a swirl around the word.
                    double u = (age + .24 - .10 * Noise(id, 103)) / .24;
                    if (u <= 0 || age > .42 || burning > 0) continue;
                    double far = Math.Pow(1 - Math.Min(1, u), 2.2), turn = Noise(id, 104) * Math.PI * 2 + far * 2.4;
                    double reach = h * (.05 + .28 * Noise(id, 105)) * far;
                    x += Math.Cos(turn) * reach * 1.5;
                    y += Math.Sin(turn) * reach;
                    light = 260 * Math.Min(1, u * 1.6) * (1 - Smooth((age - .02) / .38));
                }
                Spark(x, y, light, k % 9 == 0);
            }
        }

        void Spark(double x, double y, double light, bool large)
        {
            int px = (int)(x * zoom), py = (int)(y * zoom), v = (int)light;
            if (px < 2 || py < 2 || px >= width - 2 || py >= height - 2 || v <= 0) return;
            int at = py * width + px;
            heat[at] += v;
            int side = large ? v * 3 / 4 : v * 2 / 5;
            heat[at - 1] += side; heat[at + 1] += side; heat[at - width] += side; heat[at + width] += side;
            if (!large) return;
            int corner = v / 3;
            heat[at - width - 1] += corner; heat[at - width + 1] += corner; heat[at + width - 1] += corner; heat[at + width + 1] += corner;
            heat[at - 2] += corner; heat[at + 2] += corner; heat[at - 2 * width] += corner; heat[at + 2 * width] += corner;
        }
    }

    /// <summary>An opacity mask is stretched to what it covers, so give it the window's own coordinates.</summary>
    private static Brush Masked(Brush burn, Spot spot, Shape shape, double scale)
    {
        var area = new Rect(spot.X + (shape.Bounds.X - 50) * scale, spot.Y + (shape.Bounds.Y - 50) * scale, (shape.Bounds.Width + 100) * scale, (shape.Bounds.Height + 100) * scale);
        var brush = new DrawingBrush(new GeometryDrawing(burn, null, new RectangleGeometry(area))) { Viewbox = area, ViewboxUnits = BrushMappingMode.Absolute, Viewport = area, ViewportUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    /// <summary>Hottest along the bottom edge, like a coal.</summary>
    private Brush Ember(double hot, Rect area)
    {
        var deep = Deep(1);
        Color Mix(double cool) { byte One(byte c) => (byte)(255 - (255 - c) * cool * (1 - hot)); return Color.FromRgb(One(deep.R), One(deep.G), One(deep.B)); }
        var brush = new LinearGradientBrush(Mix(.46), Mix(.04), new Point(0, -38), new Point(0, 40)) { MappingMode = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    /// <summary>From black through the album's color to white.</summary>
    private void BuildFlame()
    {
        glowingFor = Deep(1);
        for (int i = 0; i < glowing.Length; i++)
        {
            double v = i / 511.0, body = Math.Min(1, v * 2.1), white = Smooth((v - .38) / .62);
            int r = Mix(glowingFor.R), g = Mix(glowingFor.G), b = Mix(glowingFor.B), a = Math.Max(r, Math.Max(g, b));
            glowing[i] = a << 24 | r << 16 | g << 8 | b;
            int Mix(byte c) => (int)Math.Clamp((c + (255 - c) * white) * body, 0, 255);
        }
    }

    /// <summary>Points scattered evenly through a word's letters.</summary>
    private Point[] GrainsOf(string text)
    {
        if (grains.TryGetValue(text, out var points)) return points;
        if (grains.Count > 80) grains.Clear();
        var shape = ShapeOf(text);
        const double scale = .6;
        int width = Math.Clamp((int)(shape.Bounds.Width * scale) + 2, 1, 1200), height = Math.Clamp((int)(shape.Bounds.Height * scale) + 2, 1, 200);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, -shape.Bounds.X * scale + 1, -shape.Bounds.Y * scale + 1));
            dc.DrawGeometry(Brushes.White, null, shape.Outline);
        }
        var mask = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        mask.Render(visual);
        var pixels = new byte[width * height * 4];
        mask.CopyPixels(pixels, width * 4, 0);
        var inside = new List<Point>();
        for (int i = 0; i < width * height; i++)
            if (pixels[i * 4 + 3] > 110) inside.Add(new Point((i % width - 1 + Noise(i, 106)) / scale + shape.Bounds.X, (i / width - 1 + Noise(i, 107)) / scale + shape.Bounds.Y));
        int count = Math.Min(inside.Count, Math.Clamp(inside.Count / 2, 260, 1150));
        points = Enumerable.Range(0, count).Select(k => inside[(int)((k + Noise(k, 108) * .99) * inside.Count / count)]).ToArray();
        return grains[text] = points;
    }
}
