using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

/// <summary>Rain: words wiped into a fogged window. Skyline: words lit up in the windows of a city.</summary>
internal sealed partial class WordScene
{
    // ---- Rain ----

    private BitmapSource? outside, window;
    private (Size, Color) outsideFor;
    private readonly Dictionary<string, Point[]> lows = new();

    private void DrawRain(DrawingContext dc, double w, double h)
    {
        var view = Outside(w, h);
        var sheen = Color.FromRgb((byte)(215 + Deep(1).R * .15), (byte)(215 + Deep(1).G * .15), (byte)(215 + Deep(1).B * .15));
        var clear = new ImageBrush(view) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(-w * .03 + Math.Sin(time * .11) * w * .02, -h * .03, w * 1.06, h * 1.06), Stretch = Stretch.Fill };
        clear.Freeze();

        // The street outside, out of focus behind fog. Its lights breathe with the music.
        dc.DrawImage(window!, new Rect(0, 0, w, h));
        for (int i = 0; i < 9; i++)
        {
            double pulse = Band(i / 9.0);
            Glow(dc, new Point(w * (.06 + .88 * Noise(i, 121)) + Math.Sin(time * .13 + i) * w * .02, h * (.25 + .65 * Noise(i, 122))), h * (.16 + .12 * Noise(i, 120)) * (1 + .25 * pulse), .05 + .34 * pulse);
        }

        // Now and then a drop lets go and runs, sticking and slipping on the way down.
        for (int i = 0; i < 16; i++)
        {
            double run = Noise(i, 127) + time * (.035 + .06 * Noise(i, 128));
            int lap = (int)Math.Floor(run);
            run -= lap;
            int id = i + lap * 71;
            double size = h * (.0045 + .0050 * Noise(id, 130)), y = (run + .030 * Math.Sin(run * 31 + i)) * h * 1.25 - h * .05;
            Trail(Noise(id, 129) * w, y - h * (.16 + .20 * Noise(id, 138)), y, size, .50);
        }

        for (int p = 0; p < pages.Length; p++)
        {
            var page = pages[p];
            if (page.Start - .2 > time) break;
            double gone = (time - page.Leave + .16) / .22;
            if (gone > 1) continue;
            var spots = BlockOf(p, w, h, .49, .48);
            dc.PushOpacity(1 - Smooth(gone));
            for (int i = page.First; i <= page.Last; i++)
            {
                double age = time - words[i].Start + .04;
                if (age < 0) break;
                var spot = spots[i - page.First];
                var shape = ShapeOf(words[i].Text);
                double scale = spot.Size / 100, width = shape.Bounds.Width * scale, left = spot.X + shape.Bounds.X * scale;
                double wiped = Math.Min(1, age / .24), mist = 1 - .34 * Smooth((age - 1.2) / 5);

                // Water gathers along the bottom of each stroke, then runs.
                int k = 0;
                foreach (var low in LowsOf(words[i].Text))
                {
                    double wait = .35 + 1.1 * Noise(i * 7 + k, 131), fell = Out((age - wait) / 2.8);
                    k++;
                    if (fell <= 0) continue;
                    double x = spot.X + low.X * scale, y = spot.Y + low.Y * scale - 2, length = h * (.035 + .15 * Noise(i * 7 + k, 132)) * fell;
                    Trail(x, y, y + length, h * .0052, .95 * mist);
                }
                bool wiping = wiped < 1;
                if (wiping)
                {
                    var edge = new LinearGradientBrush(Colors.White, Colors.Transparent, new Point(left - 30 + (width + 60) * wiped - 24, 0), new Point(left - 30 + (width + 60) * wiped, 0)) { MappingMode = BrushMappingMode.Absolute };
                    edge.Freeze();
                    dc.PushOpacityMask(edge);
                }
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, spot.X, spot.Y));
                dc.PushOpacity((.15 + .40 * Math.Exp(-2.2 * age) + .22 * energy) * mist);
                dc.DrawImage(HaloOf(shape), shape.HaloArea);
                dc.Pop();
                dc.Pop();
                // Through the wiped glass, the street is bright and clear.
                var letters = shape.Outline.Clone();
                letters.Transform = new MatrixTransform(scale, 0, 0, scale, spot.X, spot.Y);
                letters.Freeze();
                dc.PushOpacity(mist);
                dc.DrawGeometry(clear, new Pen(clear, h * .004) { LineJoin = PenLineJoin.Round }, letters);
                dc.Pop();
                if (wiping) dc.Pop();
            }
            dc.Pop();
        }

        if (show > .01)
        {
            // Nobody is singing: the music drags its fingers down the glass.
            const int strokes = 27;
            double step = w * .62 / strokes, wide = step * .52;
            dc.PushOpacity(show);
            for (int i = 0; i < strokes; i++)
            {
                double u = Math.Abs(i - (strokes - 1) / 2.0) / (strokes / 2.0), power = Band(u * .92);
                double x = w * .19 + (i + .5) * step, tall = Math.Max(wide, h * .44 * power * (1 - .25 * u)), top = h * .53 - tall / 2;
                Glow(dc, new Point(x, h * .53), tall * .55 + wide, .10 + .16 * power);
                double drip = h * (.03 + .12 * Noise(i, 184)) * (.5 + .5 * Math.Sin(time * (.3 + .3 * Noise(i, 185)) + i));
                if (i % 2 == 0) Trail(x, top + tall - wide, top + tall + drip, h * .0055, .8);
                dc.DrawRoundedRectangle(clear, null, new Rect(x - wide / 2, top, wide, tall), wide / 2, wide / 2);
            }
            dc.Pop();
        }

        // A wet path that widens toward its drop. It bends by height, so the path stays put while the drop moves on.
        void Trail(double x, double top, double bottom, double size, double opacity)
        {
            if (bottom - top < 1) return;
            double At(double y) => x + (Math.Sin(y * 9 / h * 2 + x) + .6 * Math.Sin(y * 23 / h * 2 + x * 3)) * h * .0028;
            const int steps = 14;
            var path = new StreamGeometry();
            using (var draw = path.Open())
            {
                draw.BeginFigure(new Point(At(top), top), true, true);
                for (int side = 1; side >= -1; side -= 2)
                    for (int s = 0; s <= steps; s++)
                    {
                        double u = (side > 0 ? s : steps - s) / (double)steps, y = top + (bottom - top) * u;
                        draw.LineTo(new Point(At(y) + side * size * (.22 + .60 * u * u), y), true, true);
                    }
            }
            path.Freeze();
            dc.PushOpacity(opacity);
            var water = new LinearGradientBrush(Color.FromArgb(0, 255, 255, 255), Fade(sheen, .85), 90);
            water.Freeze();
            dc.DrawGeometry(water, null, path);
            dc.Pop();
            Bead(dc, new Point(At(bottom), bottom), size, Math.Min(1, opacity * 1.5));
        }
    }

    /// <summary>A drop works like a tiny lens: dark above, bright below, with one sharp glint.</summary>
    private void Bead(DrawingContext dc, Point at, double size, double opacity)
    {
        var body = new LinearGradientBrush(Color.FromArgb((byte)(150 * opacity), 6, 8, 16), Color.FromArgb((byte)(215 * opacity), 236, 240, 255), 90);
        body.Freeze();
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(70 * opacity), 0, 0, 0)), null, new Point(at.X, at.Y + size * .35), size * 1.12, size * 1.25);
        dc.DrawEllipse(body, null, at, size, size * 1.18);
        if (size > 1.6) dc.DrawEllipse(Ink(.95 * opacity), null, new Point(at.X - size * .32, at.Y - size * .48), size * .20, size * .17);
    }

    /// <summary>City lights out of focus: bright enough that wiped letters read clearly against the fog.</summary>
    private BitmapSource Outside(double w, double h)
    {
        if (outside is not null && outsideFor == (new Size(w, h), tint)) return outside;
        outsideFor = (new Size(w, h), tint);
        var deep = Deep(1);
        byte Pale(byte c, double white) => (byte)(c + (255 - c) * white);
        Color Mix(double white) => Color.FromRgb(Pale(deep.R, white), Pale(deep.G, white), Pale(deep.B, white));
        const double scale = .5;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawRectangle(new LinearGradientBrush(Mix(.97), Mix(.72), 90), null, new Rect(0, 0, w, h));
            for (int i = 0; i < 46; i++)
            {
                var color = (i % 4) switch { 0 => Color.FromRgb(255, 240, 206), 1 => NeonInk(1), _ => Mix(.30) };
                double radius = h * (.03 + .085 * Noise(i, 133)), alpha = .10 + .22 * Noise(i, 134);
                var disc = new RadialGradientBrush();
                disc.GradientStops.Add(new GradientStop(Fade(color, alpha * .8), 0));
                disc.GradientStops.Add(new GradientStop(Fade(color, alpha), .88));
                disc.GradientStops.Add(new GradientStop(Fade(color, 0), 1));
                dc.DrawEllipse(disc, null, new Point(Noise(i, 135) * w, Noise(i, 136) * h), radius, radius);
            }
        }
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale)), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        window = Window(w, h);
        return outside = bitmap;
    }

    /// <summary>The fogged pane: soft night lights, with hundreds of drops resting on the glass.</summary>
    private BitmapSource Window(double w, double h)
    {
        var deep = Deep(1);
        // Drawn tiny and stretched, so everything behind the fog is truly out of focus.
        const int small = 96;
        int tall = Math.Max(8, (int)(small * h / w));
        var street = new DrawingVisual();
        using (var dc = street.RenderOpen())
        {
            Color Night(double share, int r, int g, int b) => Color.FromRgb((byte)(r + deep.R * share), (byte)(g + deep.G * share), (byte)(b + deep.B * share));
            dc.DrawRectangle(new LinearGradientBrush(Night(.06, 15, 18, 30), Night(.20, 22, 24, 38), 90), null, new Rect(0, 0, small, tall));
            for (int i = 0; i < 40; i++)
            {
                var color = (i % 5) switch { 0 => Color.FromRgb(255, 196, 120), 1 or 2 => NeonInk(1), _ => deep };
                double radius = small * (.025 + .060 * Noise(i, 180));
                var light = new RadialGradientBrush(Fade(color, .30 + .45 * Noise(i, 181)), Fade(color, 0));
                dc.DrawEllipse(light, null, new Point(Noise(i, 182) * small, tall * (.30 + .65 * Noise(i, 183))), radius, radius);
                // Wet ground stretches each light downward.
                dc.DrawEllipse(new RadialGradientBrush(Fade(color, .20), Fade(color, 0)), null, new Point(Noise(i, 182) * small, tall * .96), radius * .7, tall * .22);
            }
        }
        var blur = new RenderTargetBitmap(small, tall, 96, 96, PixelFormats.Pbgra32);
        blur.Render(street);
        var pane = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(pane, BitmapScalingMode.Fant);
        using (var dc = pane.RenderOpen())
        {
            dc.DrawImage(blur, new Rect(0, 0, w, h));
            dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb(34, 190, 200, 225), Color.FromArgb(12, 190, 200, 225), 90), null, new Rect(0, 0, w, h));
            for (int i = 0; i < 620; i++)
            {
                double size = h * (.0010 + .0078 * Math.Pow(Noise(i, 123), 5));
                Bead(dc, new Point(Noise(i, 124) * w, Noise(i, 125) * h), size, .22 + .45 * Noise(i, 126));
            }
            var corners = new RadialGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(150, 2, 3, 8)) { RadiusX = .78, RadiusY = .82 };
            dc.DrawRectangle(corners, null, new Rect(0, 0, w, h));
        }
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)w), Math.Max(1, (int)h), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(pane);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>A few low points of a word, where water would collect.</summary>
    private Point[] LowsOf(string text)
    {
        if (lows.TryGetValue(text, out var points)) return points;
        if (lows.Count > 150) lows.Clear();
        var all = GrainsOf(text);
        int count = Math.Clamp(text.Length / 2 + 1, 1, 5);
        double left = ShapeOf(text).Bounds.Left, width = ShapeOf(text).Bounds.Width;
        return lows[text] = Enumerable.Range(0, count)
            .Select(k => left + width * (k + .15 + .7 * Noise(k + text.Length, 137)) / count)
            .Select(x => all.Where(p => Math.Abs(p.X - x) < 7).OrderByDescending(p => p.Y).FirstOrDefault(new Point(double.NaN, 0)))
            .Where(p => !double.IsNaN(p.X)).ToArray();
    }

    // ---- Skyline ----

    private BitmapSource? city;
    private (Size, Color) cityFor;
    private readonly Dictionary<(string, int, bool), (BitmapSource Image, int Left, int Top)> offices = new();

    private void DrawSkyline(DrawingContext dc, double w, double h)
    {
        double cell = Math.Max(4, Math.Round(h * .0108));
        DrawField(dc, time * .004, w, h * .8);
        Glow(dc, new Point(w * .5, h * .80), w * .62, .20 + .16 * energy);
        dc.DrawImage(City(w, h, cell), new Rect(0, 0, w, h));

        // Windows flick on and off around town.
        for (int i = 0; i < 46; i++)
        {
            double turn = time / (2.2 + 3 * Noise(i, 140)) + Noise(i, 141);
            int lap = (int)Math.Floor(turn), id = i + lap * 97;
            if (Noise(id, 142) > .6) continue;
            double x = Math.Floor((.12 + .76 * Noise(id, 143)) * w / cell) * cell, y = Math.Floor((.36 + .50 * Noise(id, 144)) * h / cell) * cell;
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(90, 255, 214, 150)), null, new Rect(x + cell * .18, y + cell * .16, cell * .64, cell * .68));
        }

        bool made = false;
        for (int p = 0; p < pages.Length; p++)
        {
            var page = pages[p];
            if (page.Start - 2.5 > time) break;
            double gone = time - page.Leave;
            if (gone > .34) continue;
            bool soon = time < page.Start - .1;
            var spots = BlockOf(p, w, h, .545, .45);
            for (int i = page.First; i <= page.Last; i++)
            {
                var spot = spots[i - page.First];
                var shape = ShapeOf(words[i].Text);
                double age = time - words[i].Start + .03, scale = spot.Size / 100;
                if (soon || age < 0)
                {
                    if (!made && !offices.ContainsKey((words[i].Text, (int)(spot.Size * 4), true))) { Office(words[i].Text, spot, cell, true); Office(words[i].Text, spot, cell, false); made = true; }
                    continue;
                }
                double live = 1 - Smooth((time - words[i].End - .15) / .5), hit = Math.Exp(-5 * age);
                dc.PushOpacity(1 - Smooth(gone / .30));
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, spot.X, spot.Y));
                dc.PushOpacity(Math.Min(1, .22 + .55 * live + .5 * hit + .25 * energy) * Math.Min(1, age / .15));
                dc.DrawImage(HaloOf(shape), shape.HaloArea);
                dc.Pop();
                dc.Pop();
                double middle = spot.X + (shape.Bounds.X + shape.Bounds.Width / 2) * scale, reach = shape.Bounds.Width * scale * .55;
                var shine = new RadialGradientBrush(Deep((.10 + .34 * live + .2 * energy) * Math.Min(1, age / .15)), Deep(0));
                shine.Freeze();
                dc.DrawEllipse(shine, null, new Point(middle, h * .90), reach, h * .075);
                foreach (bool bright in new[] { false, true })
                {
                    if (bright && live < .01) continue;
                    var (image, left, top) = Office(words[i].Text, spot, cell, bright);
                    // Floors light up from one side, like someone running along the switches.
                    var area = new Rect(left * cell, top * cell, image.PixelWidth, image.PixelHeight);
                    dc.PushClip(new RectangleGeometry(new Rect(area.X, area.Y, Math.Ceiling(area.Width * Math.Min(1, age / .20) / cell) * cell, area.Height)));
                    dc.PushOpacity(bright ? live : 1);
                    dc.DrawImage(image, area);
                    dc.Pop();
                    dc.Pop();
                }
                dc.Pop();
            }
        }

        if (show > .01)
        {
            // The whole block becomes an equalizer.
            int bars = (int)(w * .72 / cell / 4);
            for (int i = 0; i < bars; i++)
            {
                double u = Math.Abs(i - (bars - 1) / 2.0) / (bars / 2.0), x = Math.Round(w * .14 / cell) * cell + i * cell * 4;
                double tall = Math.Floor(Band(u * .9) * h * .50 / cell) * cell, foot = Math.Floor(h * .86 / cell) * cell;
                if (tall <= 0) continue;
                dc.PushOpacity(show);
                dc.DrawRectangle(Panes(i % 2 == 0 ? Deep(1) : NeonInk(1), cell), null, new Rect(x, foot - tall, cell * 3, tall));
                dc.DrawRectangle(Panes(Colors.White, cell), null, new Rect(x, foot - tall, cell * 3, cell));
                dc.Pop();
            }
        }

        // Traffic along the bottom of the street.
        double road = h * .884;
        for (int i = 0; i < 18; i++)
        {
            bool away = i % 2 == 0;
            double at = Noise(i, 145) + time * (.035 + .03 * Noise(i, 146)) * (away ? 1 : -1);
            at -= Math.Floor(at);
            var color = away ? Color.FromRgb(255, 70, 60) : Color.FromRgb(255, 240, 214);
            double x = at * w * 1.2 - w * .1, y = road + (away ? 0 : h * .005), length = h * .07;
            var tail = new LinearGradientBrush(Fade(color, away ? 0 : .75), Fade(color, away ? .75 : 0), new Point(0, 0), new Point(1, 0));
            tail.Freeze();
            dc.DrawRectangle(tail, null, new Rect(x, y, length, Math.Max(1.5, h * .0026)));
            dc.PushOpacity(.16);
            for (int k = 1; k < 5; k++) dc.DrawRectangle(tail, null, new Rect(x + Math.Sin(time * 3 + k * 2 + i) * h * .004, y + h * (.010 + .010 * k), length, h * .0035));
            dc.Pop();
        }
    }

    private static Brush Panes(Color color, double cell)
    {
        var ink = new SolidColorBrush(color);
        var brush = new DrawingBrush(new GeometryDrawing(ink, null, new RectangleGeometry(new Rect(.16, .14, .68, .72))))
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, cell, cell), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 1, 1), ViewboxUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>A word as lit windows, on the same grid as the buildings.</summary>
    private (BitmapSource Image, int Left, int Top) Office(string text, Spot spot, double cell, bool bright)
    {
        var key = (text, (int)(spot.Size * 4), bright);
        var shape = ShapeOf(text);
        double scale = spot.Size / 100;
        int left = (int)Math.Round((spot.X + shape.Bounds.X * scale) / cell) - 1, top = (int)Math.Round((spot.Y + shape.Bounds.Y * scale) / cell) - 1;
        if (offices.TryGetValue(key, out var made)) return (made.Image, left, top);
        if (offices.Count > 64) offices.Clear();
        int columns = Math.Clamp((int)Math.Ceiling(shape.Bounds.Width * scale / cell) + 2, 1, 400), rows = Math.Clamp((int)Math.Ceiling(shape.Bounds.Height * scale / cell) + 2, 1, 120);
        var small = new DrawingVisual();
        using (var dc = small.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(scale / cell, 0, 0, scale / cell, 1 - shape.Bounds.X * scale / cell, 1 - shape.Bounds.Y * scale / cell));
            dc.DrawGeometry(Brushes.White, null, shape.Outline);
        }
        var grid = new RenderTargetBitmap(columns, rows, 96, 96, PixelFormats.Pbgra32);
        grid.Render(small);
        var pixels = new byte[columns * rows * 4];
        grid.CopyPixels(pixels, columns * 4, 0);
        var deep = Deep(1);
        byte Warm(byte c, double white) => (byte)(c + (255 - c) * white);
        var ink = bright ? Colors.White : Color.FromRgb(Warm(deep.R, .50), Warm(deep.G, .50), Warm(deep.B, .50));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < columns; x++)
                {
                    double on = Math.Clamp((pixels[(y * columns + x) * 4 + 3] / 255.0 - .22) / .45, 0, 1);
                    if (on <= 0) continue;
                    dc.DrawRectangle(new SolidColorBrush(Fade(ink, on * (.86 + .14 * Noise(x + y * 331, 147)))), null, new Rect((x + .12) * cell, (y + .10) * cell, cell * .76, cell * .80));
                }
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)(columns * cell)), Math.Max(1, (int)(rows * cell)), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        offices[key] = (bitmap, left, top);
        return (bitmap, left, top);
    }

    private BitmapSource City(double w, double h, double cell)
    {
        if (city is not null && cityFor == (new Size(w, h), tint)) return city;
        cityFor = (new Size(w, h), tint);
        offices.Clear();
        var deep = Deep(1);
        Color Dark(double share, byte alpha = 255) => Color.FromArgb(alpha, (byte)(7 + deep.R * share), (byte)(7 + deep.G * share), (byte)(13 + deep.B * share));
        double shore = h * .885;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            for (int layer = 0; layer < 3; layer++)
            {
                for (double x = -w * .02; x < w;)
                {
                    int id = (int)(x / 5) + layer * 5000;
                    double wide = w * (.020 + .038 * Noise(id, 150)), far = 1 - layer / 3.0;
                    double top = h * (.30 + .13 * layer + .24 * Noise(id, 151)), share = .10 + .22 * far;
                    dc.DrawRectangle(new LinearGradientBrush(Dark(share * .7), Dark(share * 1.5), 90), null, new Rect(x, top, wide - 1, shore - top));
                    if (Noise(id, 152) > .62) dc.DrawRectangle(new SolidColorBrush(Dark(share)), null, new Rect(x + wide * .25, top - h * .018, wide * .5, h * .018));
                    if (Noise(id, 161) > .75) dc.DrawRectangle(new SolidColorBrush(Dark(share)), null, new Rect(x + wide * .48, top - h * .07, 2, h * .07));
                    double pane = cell * (.40 + .12 * layer);
                    for (double y = top + pane; y < shore - pane; y += pane * 1.7)
                        for (double q = x + pane; q < x + wide - pane * 1.5; q += pane * 1.6)
                            if (Noise((int)(q * 3) + (int)(y * 5) * 331, 153) > .80)
                                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(40 + 90 * Noise((int)q + (int)y * 77, 154)), 255, 206, 140)), null, new Rect(q, y, pane * .8, pane * .9));
                    x += wide;
                }
                // Haze between the rows gives the city its depth.
                dc.DrawRectangle(new LinearGradientBrush(Fade(deep, 0), Fade(deep, .13), 90), null, new Rect(0, h * .30, w, shore - h * .30));
            }

            // The towers in front, tall enough in the middle to carry a lyric.
            int column = (int)(w * .09 / cell), end = (int)(w * .91 / cell);
            while (column < end)
            {
                int id = column + 900, wide = Math.Min(end - column, 7 + (int)(13 * Noise(id, 156)));
                double across = Math.Abs((column + wide / 2.0) * cell / w - .5) / .41;
                int top = (int)(h * (.225 + .085 * Noise(id, 157) + .30 * Math.Pow(across, 5)) / cell), foot = (int)(shore / cell);
                var face = new Rect(column * cell, top * cell, wide * cell, (foot - top) * cell);
                double tone = .015 + .10 * Noise(id, 158);
                dc.DrawRectangle(new LinearGradientBrush(Dark(tone), Dark(tone * .5 + .03), 90), null, face);
                // A roof line lit from below, and one side catching the glow of the city.
                dc.DrawRectangle(new LinearGradientBrush(Fade(deep, .26), Fade(deep, 0), 0), null, new Rect(face.X, face.Y, Math.Min(face.Width, cell * 2.5), face.Height));
                dc.DrawRectangle(new SolidColorBrush(Fade(deep, .35)), null, new Rect(face.X, face.Y, face.Width, 1.5));
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null, new Rect(face.Right - cell * .5, face.Y, cell * .5, face.Height));
                if (Noise(id, 159) > .55)
                {
                    dc.DrawRectangle(new SolidColorBrush(Dark(.08)), null, new Rect(face.X + face.Width / 2, face.Y - h * .045, 2, h * .045));
                    dc.DrawEllipse(Brushes.Red, null, new Point(face.X + face.Width / 2 + 1, face.Y - h * .045), 2, 2);
                }
                for (int y = top + 1; y < foot; y++)
                    for (int x = column; x < column + wide; x++)
                    {
                        double chance = Noise(x + y * 977, 160);
                        var glass = chance > .955 ? Color.FromArgb((byte)(50 + 90 * Noise(x * 7 + y, 162)), 255, 208, 142) : Color.FromArgb(14, 255, 255, 255);
                        dc.DrawRectangle(new SolidColorBrush(glass), null, new Rect((x + .18) * cell, (y + .16) * cell, cell * .64, cell * .68));
                    }
                column += wide;
            }
        }
        var land = new RenderTargetBitmap(Math.Max(1, (int)w), Math.Max(1, (int)h), 96, 96, PixelFormats.Pbgra32);
        land.Render(visual);
        // The river in front returns the city upside down, broken into ripples.
        var whole = new DrawingVisual();
        using (var dc = whole.RenderOpen())
        {
            dc.DrawImage(land, new Rect(0, 0, w, h));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(5, 5, 10)), null, new Rect(0, shore, w, h - shore + 1));
            double step = Math.Max(2, h * .0035);
            for (double y = shore; y < h; y += step)
            {
                double depth = (y - shore) / (h - shore), shift = Math.Sin(y * 1.9) * h * .004 * (.3 + 2 * depth);
                dc.PushClip(new RectangleGeometry(new Rect(0, y, w, step)));
                dc.PushOpacity(.62 * (1 - .75 * depth));
                dc.PushTransform(new MatrixTransform(1, 0, 0, -3, shift, shore + 3 * shore));
                dc.DrawImage(land, new Rect(0, 0, w, h));
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(4, 4, 8)), null, new Rect(0, shore - h * .006, w, h * .012));
        }
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)w), Math.Max(1, (int)h), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(whole);
        bitmap.Freeze();
        return city = bitmap;
    }
}
