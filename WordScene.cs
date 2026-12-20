using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

internal enum NightfallStyle { Rush, Constellation, Lines, Neon, Orbit, Embers, Rain, Skyline } // Saved by number; add new ones at the end.

/// <summary>
/// Nightfall's word-by-word lyrics. Rush: words wait small in the distance, come forward as they are sung,
/// then streak past the viewer. Constellation: every word becomes a star, joined to the one before it.
/// Each frame depends only on the song position, so seeking always lands on the right picture.
/// </summary>
internal sealed partial class WordScene : FrameworkElement
{
    private const int MostStars = 8; // Per sky.
    private const double Shutter = .034; // Seconds of motion blur.
    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Geometry Star = CreateStar();
    private static readonly Lazy<BitmapSource[]> Field = new(CreateField);

    /// <summary>A word drawn once at a font size of 100, centered on the origin.</summary>
    private sealed record Shape(Geometry Outline, Rect Bounds, double Advance)
    {
        public BitmapSource? Soft, Halo;
        public Rect SoftArea, HaloArea;
    }
    private readonly record struct Page(int First, int Last, double Start, double Leave);

    private readonly Dictionary<string, Shape> shapes = new();
    private Lyrics? source;
    private SungWord[] words = [];
    private Point[] spots = [];
    private bool[] below = [];
    private int sky;
    private Page[] pages = [];
    private NightfallStyle style;
    private Color tint = Colors.White;
    private double time, energy;
    private readonly Pen outline = new(Brushes.White, 2.4) { LineJoin = PenLineJoin.Round };

    public WordScene()
    {
        IsHitTestVisible = false;
        Focusable = false;
        outline.Freeze();
    }

    internal int WordCount => words.Length;

    /// <summary>How hard the last word landed, fading from 1 to 0, so the scene behind can answer.</summary>
    internal double Impact
    {
        get
        {
            int i = style is NightfallStyle.Rush or NightfallStyle.Neon or NightfallStyle.Embers or NightfallStyle.Skyline ? LastStarting(time) : -1;
            if (i < 0) return 0;
            double held = Math.Clamp((words[i].End - words[i].Start - .15) / .5, 0, 1);
            return (.45 + .55 * held) * Math.Exp(-4.2 * (time - words[i].Start));
        }
    }

    public void Update(Lyrics lyrics, double seconds, NightfallStyle style, Color accent, double energy = 0)
    {
        if (!ReferenceEquals(source, lyrics))
        {
            source = lyrics;
            words = WordTrack.From(lyrics);
            shapes.Clear();
            blocks.Clear();
            grains.Clear();
            track = [];
            lows.Clear();
            offices.Clear();
            Chart();
        }
        else if (time == seconds && this.style == style && tint == accent) return;
        if (tint != accent) { shapes.Clear(); tubes.Clear(); offices.Clear(); } // Halos and tubes carry the album's color.
        time = seconds;
        this.style = style;
        tint = accent;
        this.energy = Math.Min(1, energy * .65 + Kick * .75); // Drum hits reach everything that glows.
        show = ShowAmount();
        Advance();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        if (w < 40 || h < 40) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        switch (style)
        {
            case NightfallStyle.Constellation: DrawConstellation(dc, w, h); break;
            case NightfallStyle.Neon: DrawNeon(dc, w, h); break;
            case NightfallStyle.Orbit: DrawOrbit(dc, w, h); break;
            case NightfallStyle.Embers: DrawEmbers(dc, w, h); break;
            case NightfallStyle.Rain: DrawRain(dc, w, h); break;
            case NightfallStyle.Skyline: DrawSkyline(dc, w, h); break;
            default: DrawRush(dc, w, h); break;
        }
        dc.Pop();
    }

    // ---- Rush ----

    /// <summary>Distance travelled, in words: n when word n is at the front.</summary>
    private double Travel(double t)
    {
        int i = LastStarting(t + .15);
        if (i < 0) return -1;
        double lead = Lead(i), opens = words[i].Start - lead;
        if (t < opens) { i--; if (i < 0) return -1; lead = Lead(i); opens = words[i].Start - lead; }
        double tail = Math.Min(.11, Gap(i) * .35);
        double from = i == 0 ? -1 : i - 1 + Creep(i - 1, opens);
        double v = Smooth((t - opens) / (lead + tail));
        return from + (i - from) * v + Creep(i, t);
    }

    private double Lead(int i) => Math.Min(.15, (i == 0 ? 1 : words[i].Start - words[i - 1].Start) * .45);
    private double Gap(int i) => i + 1 < words.Length ? words[i + 1].Start - words[i].Start : 60;
    // The front word keeps drifting closer while it is held.
    private double Creep(int i, double t) => .09 * Math.Clamp((t - words[i].Start - Math.Min(.11, Gap(i) * .35)) / .7, 0, 1);

    private void DrawRush(DrawingContext dc, double w, double h)
    {
        double front = Travel(time), before = Travel(time - Shutter), speed = Math.Max(0, front - before);
        DrawSparks(dc, front, before, w, h);
        if (show > .01) RushShow(dc, w, h);
        int near = Math.Max(0, (int)Math.Floor(front) - 1), far = Math.Min(words.Length - 1, (int)Math.Ceiling(front) + 3);
        for (int i = far; i >= near; i--)
        {
            double depth = i - front, smear = speed;
            double wait = words[i].Start - time;
            double seen = Math.Clamp((1.9 - wait) / .6, 0, 1); // Nothing queues up during an instrumental break.
            if (Gap(i) > 1.9)
            {
                // Nothing follows soon, so the word leaves by itself.
                double leave = words[i].Start + 1.35, x = Math.Clamp((time - leave) / .42, 0, 1);
                double earlier = Math.Clamp((time - Shutter - leave) / .42, 0, 1);
                depth -= x * x * 1.1;
                smear += (x * x - earlier * earlier) * 1.1;
            }
            if (depth <= -1 || depth > 3.5 || seen <= 0) continue;
            DrawRushWord(dc, i, depth, depth < -.06 ? smear : 0, seen, w, h);
        }
    }

    /// <summary>Specks of light streaming past. They stretch into lines whenever a word rushes by.</summary>
    private void DrawSparks(DrawingContext dc, double front, double before, double w, double h)
    {
        double flow = time * .085 + front * .085 + surge * .16, trail = Shutter * (.085 + .30 * Kick) + Math.Max(0, front - before) * .085;
        var middle = new Point(w * .5, h * .46);
        for (int i = 0; i < 84; i++)
        {
            double rate = .7 + .6 * Noise(i, 60), phase = Noise(i, 61) + flow * rate;
            int lap = (int)Math.Floor(phase);
            phase -= lap;
            double angle = Noise(i + lap * 101, 62) * Math.PI * 2, spread = .05 + .13 * Noise(i + lap * 101, 63);
            double depth = 1.04 - phase, behind = Math.Min(1.04, depth + trail * rate * 2.2 + .004);
            var way = new Vector(Math.Cos(angle) * h * 1.45, Math.Sin(angle) * h);
            Point head = middle + way * (spread / depth), tail = middle + way * (spread / behind);
            if (head.X < -60 || head.X > w + 60 || head.Y < -60 || head.Y > h + 60) continue;
            double light = Smooth(phase / .3) * (.30 + .50 * Noise(i, 64)), size = h * .0011 * (.8 + .34 / depth * (.4 + Noise(i, 65)));
            if (i % 12 == 0)
            {
                Glow(dc, head, size * 12, light * .34); // A few drift by out of focus.
                continue;
            }
            if (head.Y < h * .24 && Math.Abs(head.X - w / 2) < w * .17) continue; // Keep the clock clear.
            size = Math.Min(size, h * .0036);
            var color = i % 3 == 0 ? Alpha(light * .8) : Deep(light);
            var brush = new LinearGradientBrush(Color.FromArgb(0, color.R, color.G, color.B), color, tail, head) { MappingMode = BrushMappingMode.Absolute };
            brush.Freeze();
            dc.DrawLine(new Pen(brush, size) { EndLineCap = PenLineCap.Round }, tail, head);
        }
    }

    private void DrawRushWord(DrawingContext dc, int i, double depth, double smear, double seen, double w, double h)
    {
        var shape = ShapeOf(words[i].Text);
        double age = time - words[i].Start, held = Math.Clamp((words[i].End - words[i].Start - .22) / .6, 0, 1);
        double units = Math.Max(.4, shape.Bounds.Width / 100);
        double size = Math.Min(h * (.185 + .060 * held), w * .62 / units) / 100;
        double half = units * 50 * size / w;
        double side = i % 2 == 0 ? -1 : 1, offset = Math.Min(.15, .012 + half * (.42 + .25 * Noise(i, 3)));
        double opacity = seen * Visibility(depth);
        if (opacity < .01) return;
        double hit = age > -.05 ? Math.Exp(-5.5 * Math.Max(0, age)) : 0;

        if (smear > .035)
        {
            double past = Math.Clamp(-depth, 0, 1);
            var here = Place(depth).Value;
            Glow(dc, new Point(here.OffsetX, here.OffsetY), h * (.30 + .42 * past), opacity * .42); // It lights the scene as it goes by.
            var halo = HaloOf(shape);
            for (int k = 6; k >= 0; k--) Draw(halo, shape.HaloArea, k / 7.0, .26);
            // Motion blur: brightest where the word is now, thinning toward where it was, like a light trail.
            const int copies = 30;
            var soft = SoftOf(shape);
            for (int k = copies - 1; k >= 0; k--) Draw(soft, shape.SoftArea, k / (double)copies, .17);
            return;

            void Draw(BitmapSource image, Rect area, double back, double strength)
            {
                dc.PushOpacity(opacity * strength * Math.Pow(1 - back, 1.25));
                dc.PushTransform(Place(Math.Min(0, depth + smear * 1.15 * back)));
                dc.DrawImage(image, area);
                dc.Pop();
                dc.Pop();
            }
        }

        double close = Math.Clamp(1 - Math.Abs(depth), 0, 1);
        var place = Place(depth);
        if (close > .4 && hit > .02)
        {
            // A flat lens flare on the beat.
            double reach = w * (.20 + .34 * Out(age / .5)), power = hit * close * (.45 + .55 * held);
            var flare = new RadialGradientBrush();
            flare.GradientStops.Add(new GradientStop(Alpha(.75 * power), 0));
            flare.GradientStops.Add(new GradientStop(Deep(.60 * power), .25));
            flare.GradientStops.Add(new GradientStop(Deep(0), 1));
            flare.Freeze();
            var at = new Point(place.Value.OffsetX, place.Value.OffsetY);
            dc.DrawEllipse(flare, null, at, reach, h * .010);
            dc.DrawEllipse(flare, null, at, reach * .55, h * .13);
        }
        dc.PushOpacity(opacity);
        dc.PushTransform(place);
        if (close > 0)
        {
            dc.PushOpacity(Math.Min(1, close * (.80 + .20 * energy)));
            dc.DrawImage(HaloOf(shape), shape.HaloArea);
            dc.Pop();
            dc.PushOpacity(Math.Min(1, close * (.30 + .55 * hit + .25 * energy)));
            var wide = shape.HaloArea;
            wide.Inflate(wide.Width * .10, wide.Height * .30);
            dc.DrawImage(HaloOf(shape), wide);
            dc.Pop();
        }
        // Distant words take on the color of the air between.
        var ink = depth < .04 ? Brushes.White : Air(Math.Clamp(depth / 2.6, 0, 1));
        dc.DrawGeometry(ink, depth < .04 ? outline : new Pen(ink, 2.4) { LineJoin = PenLineJoin.Round }, shape.Outline);
        dc.Pop();
        dc.Pop();

        MatrixTransform Place(double d)
        {
            double past = Math.Max(0, -d);
            double scale = d >= 0 ? 1 / (1 + .92 * d) : 1 + 2.9 * Math.Pow(past, 1.5);
            double punch = 1 + .085 * Math.Exp(-Math.Pow((age - .07) / .065, 2)) * (d > -.1 ? 1 : 0);
            // Waiting words keep to their own side, so they stay readable.
            double queued = .008 + half * scale * .92, sideways = offset + (queued - offset) * Smooth(d);
            double x = .5 + side * (sideways + .30 * Math.Pow(past, 1.35));
            double y = d >= 0 ? .565 - .455 * (1 - scale) : .565 + .64 * Math.Pow(past, 1.4);
            var matrix = Matrix.Identity;
            matrix.Scale(size * scale * punch, size * scale * punch);
            matrix.Rotate(side * 1.2);
            matrix.Translate(x * w, y * h);
            return new MatrixTransform(matrix);
        }

        static double Visibility(double d) => d >= 0 ? Math.Pow(Math.Max(0, 1 - d * .28), 1.2) : 1 - Smooth((-d - .5) / .5);
    }

    private Brush Air(double distance)
    {
        var deep = Deep(1);
        byte Mix(byte c) => (byte)(255 - (255 - c) * (.12 + .50 * distance));
        var brush = new SolidColorBrush(Color.FromRgb(Mix(deep.R), Mix(deep.G), Mix(deep.B)));
        brush.Freeze();
        return brush;
    }

    // ---- Constellation ----

    /// <summary>Groups words into skies that read left to right, keeping each lyric line whole when it fits.</summary>
    private void Chart()
    {
        spots = new Point[words.Length];
        below = new bool[words.Length];
        sky = words.Length * 31;
        foreach (char c in string.Concat(words.Take(12).Select(x => x.Text))) sky = unchecked(sky * 17 + c) & 0xFFFFF; // Each song gets its own stars.

        var runs = new List<(int First, int Last)>();
        for (int first = 0; first < words.Length;)
        {
            int end = first;
            while (end + 1 < words.Length && words[end + 1].Cue == words[first].Cue) end++;
            int count = end - first + 1, parts = (count + MostStars - 1) / MostStars;
            for (int k = 0; k < parts; k++) runs.Add((first + count * k / parts, first + count * (k + 1) / parts - 1));
            first = end + 1;
        }
        for (int i = 0; i + 1 < runs.Count;)
        {
            var (a, b) = (runs[i], runs[i + 1]);
            if (a.Last - a.First + 1 < 5 && b.Last - a.First + 1 <= MostStars - 1 && words[b.First].Start - words[a.Last].Start < 2.5)
            {
                runs[i] = (a.First, b.Last);
                runs.RemoveAt(i + 1);
            }
            else i++;
        }
        pages = new Page[runs.Count];
        for (int p = 0; p < pages.Length; p++)
        {
            var (first, last) = runs[p];
            Place(first, last);
            double next = last + 1 < words.Length ? words[last + 1].Start : double.PositiveInfinity;
            pages[p] = new Page(first, last, words[first].Start, Math.Min(next - .22, words[last].End + 2.4));
        }
    }

    /// <summary>A zigzag with its labels on the outside, so threads never cross the words.</summary>
    private void Place(int first, int last)
    {
        int count = last - first + 1;
        double span = Math.Min(.74, .235 * (count - 1)), total = 0;
        var steps = new double[count];
        for (int i = 1; i < count; i++)
            total += steps[i] = 1 + .07 * Math.Min(9, words[first + i].Text.Length + words[first + i - 1].Text.Length) + .35 * Noise(first + i + sky, 4);
        double x = .5 - span / 2;
        bool low = Noise(first + sky, 5) > .5;
        double lean = (Noise(first + sky, 6) - .5) * .07;
        for (int i = 0; i < count; i++)
        {
            if (i > 0) x += span * steps[i] / total;
            double reach = .012 + .118 * Noise(first + i + sky, 7), tilt = count > 1 ? lean * (2.0 * i / (count - 1) - 1) : 0;
            spots[first + i] = new Point(x, .545 + tilt + (low ? reach : -reach));
            below[first + i] = low;
            low = !low;
        }
    }

    private void DrawConstellation(DrawingContext dc, double w, double h)
    {
        // Every new sky pushes the viewer a little further through the star field.
        double travel = time * .014;
        foreach (var page in pages)
        {
            if (page.Start - .4 > time) break;
            travel += .11 * Smooth((time - page.Start + .4) / 1.1);
        }
        DrawField(dc, travel, w, h);
        DrawMeteor(dc, w, h);
        if (show > .01) ConstellationShow(dc, w, h);

        foreach (var page in pages)
        {
            if (time < page.Start - .55 || time > page.Leave + .6) continue;
            double leaving = Math.Clamp((time - page.Leave) / .55, 0, 1), arriving = Smooth((time - page.Start + .55) / .5);
            var focus = Focus(page);
            double zoom = 1.03 + .012 * Math.Min(6, Math.Max(0, time - page.Start)) + .55 * leaving * leaving;
            var camera = Matrix.Identity;
            camera.ScaleAt(zoom, zoom, w / 2, h * .545);
            camera.Translate((.5 - focus.X) * .15 * w, (.545 - focus.Y) * .22 * h);
            dc.PushOpacity(arriving * Math.Pow(1 - leaving, 1.5));
            dc.PushTransform(new MatrixTransform(camera));

            // Album-colored dust gathers behind the word being sung.
            var dust = new RadialGradientBrush();
            foreach (var (at, alpha) in new[] { (0.0, .20), (.35, .11), (.7, .035), (1.0, 0.0) })
                dust.GradientStops.Add(new GradientStop(Deep(alpha * (1 + .5 * energy)), at));
            dust.Freeze();
            dc.DrawEllipse(dust, null, new Point(focus.X * w, focus.Y * h), w * .40, h * .42);

            for (int i = page.First; i <= page.Last; i++) DrawBranch(dc, i, w, h);
            for (int i = page.First + 1; i <= page.Last; i++) DrawThread(dc, i, w, h);
            double step = page.Last > page.First ? (spots[page.Last].X - spots[page.First].X) / (page.Last - page.First) : .3;
            for (int pass = 0; pass < 2; pass++) // The word being sung goes on top.
                for (int i = page.First; i <= page.Last; i++)
                {
                    double until = i == page.Last ? words[i].End + .5 : words[i + 1].Start;
                    bool current = time >= words[i].Start - .1 && time < until + .3;
                    if (current == (pass == 1)) DrawStar(dc, i, until, Math.Clamp(4 * step - .10, .16, .46), w, h);
                }
            dc.Pop();
            dc.Pop();
        }
    }

    /// <summary>Where the camera looks: the recent words, averaged, so it glides instead of jumping.</summary>
    private Point Focus(Page page)
    {
        double x = 0, y = 0, sum = 0;
        int i = page.Last;
        for (int k = 0; k < 24; k++)
        {
            double at = time + .25 - k * .075, weight = Math.Sin(Math.PI * (k + .5) / 24);
            while (i > page.First && words[i].Start > at) i--;
            x += spots[i].X * weight;
            y += spots[i].Y * weight;
            sum += weight;
        }
        return new Point(x / sum, y / sum);
    }

    private void DrawField(DrawingContext dc, double travel, double w, double h)
    {
        var layers = Field.Value;
        double side = Math.Max(w, h * 1.6);
        for (int k = 0; k < layers.Length; k++)
        {
            double phase = travel + k / (double)layers.Length;
            phase -= Math.Floor(phase);
            double scale = 1 + 1.1 * phase, width = side * scale, height = side / 1.6 * scale;
            dc.PushOpacity(Math.Pow(Math.Sin(Math.PI * phase), .8) * (.85 + .15 * energy));
            dc.DrawImage(layers[k], new Rect((w - width) / 2, h * .5 - height / 2, width, height));
            dc.Pop();
        }
        for (int i = 0; i < 18; i++)
        {
            double pulse = .5 + .5 * Math.Sin(time * (1.1 + 1.6 * Noise(i, 20)) + i * 2.4), arm = h * (.004 + .006 * Noise(i, 21)) * (.5 + .5 * pulse);
            dc.PushTransform(new MatrixTransform(arm, 0, 0, arm, Noise(i, 22) * w, Noise(i, 23) * h));
            dc.DrawGeometry(Ink(.10 + .50 * pulse * pulse), null, Star);
            dc.Pop();
        }
    }

    private void DrawMeteor(DrawingContext dc, double w, double h)
    {
        int turn = (int)Math.Floor(time / 5.3);
        double life = (time / 5.3 - turn) * 5.3 / .75;
        if (life > 1 || Noise(turn + sky, 30) < .45) return;
        double way = Noise(turn + sky, 31) > .5 ? 1 : -1, ease = Out(life);
        var from = new Point(w * (.5 - way * (.05 + .35 * Noise(turn + sky, 32))), h * (.04 + .22 * Noise(turn + sky, 33)));
        var along = new Vector(way * .34 * w, .15 * h);
        Point head = from + along * ease, tail = from + along * Math.Max(0, ease - .38);
        var trail = new LinearGradientBrush(Alpha(0), Alpha(.85 * Math.Sin(Math.PI * Math.Sqrt(life))), tail, head) { MappingMode = BrushMappingMode.Absolute };
        trail.Freeze();
        dc.DrawLine(new Pen(trail, Math.Max(1.2, h * .0024)) { EndLineCap = PenLineCap.Round }, tail, head);
    }

    private void DrawThread(DrawingContext dc, int i, double w, double h)
    {
        double reach = Math.Min(.26, (words[i].Start - words[i - 1].Start) * .75);
        double drawn = Smooth((time - words[i].Start + reach) / (reach + .02));
        if (drawn <= 0) return;
        Point a = At(i - 1, w, h), b = At(i, w, h);
        var way = b - a;
        double room = h * .020;
        if (way.Length < room * 3) return;
        way.Normalize();
        a += way * room;
        b -= way * room;
        var head = a + (b - a) * drawn;
        double fresh = 1 - Smooth((time - words[i].Start - .1) / 1.3);
        dc.DrawLine(new Pen(new SolidColorBrush(Deep(.10 + .30 * fresh)), h * .0095) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, a, head);
        dc.DrawLine(new Pen(Ink(.42 + .52 * fresh), Math.Max(1.1, h * (.0016 + .0010 * fresh))), a, head);
        if (drawn < 1) Glow(dc, head, h * .020, .9); // A spark draws the line.
    }

    /// <summary>Some stars have a nameless neighbor on the side away from their label, so the shape is a constellation and not a chart.</summary>
    private void DrawBranch(DrawingContext dc, int i, double w, double h)
    {
        double grown = Smooth((time - words[i].Start - .25) / .7);
        if (grown <= 0 || Noise(i + sky, 50) < .42) return;
        Point from = At(i, w, h);
        double up = below[i] ? -1 : 1, length = h * (.10 + .10 * Noise(i + sky, 51)), lean = (Noise(i + sky, 52) - .5) * 1.1;
        Branch(from, new Vector(Math.Sin(lean), up * Math.Cos(lean)) * length, i);
        if (Noise(i + sky, 53) > .5)
        {
            var first = new Vector(Math.Sin(lean), up * Math.Cos(lean)) * length;
            double turn = lean + (lean > 0 ? -1.15 : 1.15);
            Branch(from + first, new Vector(Math.Sin(turn), up * Math.Cos(turn)) * length * .62, i + 7);
        }

        void Branch(Point start, Vector way, int id)
        {
            var end = start + way * grown;
            dc.DrawLine(new Pen(Ink(.20), Math.Max(1, h * .0012)), start + way * .12, end);
            double arm = h * (.0055 + .004 * Noise(id + sky, 54)) * grown;
            Glow(dc, end, arm * 2.6, .45);
            dc.PushTransform(new MatrixTransform(arm, 0, 0, arm, end.X, end.Y));
            dc.DrawGeometry(Ink(.72), null, Star);
            dc.Pop();
        }
    }

    private void DrawStar(DrawingContext dc, int i, double until, double widest, double w, double h)
    {
        var at = At(i, w, h);
        double age = time - words[i].Start, shown = Out((age + .07) / .16);
        if (shown <= 0)
        {
            // Stars still to come are already faintly in the sky.
            double size = h * .0024;
            dc.DrawEllipse(Ink(.34), null, at, size, size);
            return;
        }
        double rest = Smooth((time - until + .06) / .42), weight = Math.Clamp((until - words[i].Start - .2) / .55, 0, 1);
        double flare = Math.Exp(-4.5 * Math.Max(0, age));

        if (age is > 0 and < .9)
        {
            double wave = Out(age / .9), radius = h * (.018 + .085 * wave);
            dc.DrawEllipse(null, new Pen(Ink(.34 * (1 - wave)), Math.Max(1, h * .0016)), at, radius, radius);
        }
        double arm = h * (.015 + .009 * weight) * (1 + 1.3 * flare + .22 * energy * (1 - .6 * rest)) * shown;
        Glow(dc, at, arm * (3.0 - .8 * rest), .95 - .30 * rest);
        dc.PushTransform(new MatrixTransform(arm, 0, 0, arm, at.X, at.Y));
        dc.DrawGeometry(Ink(1), null, Star);
        dc.PushTransform(new MatrixTransform(.32, .32, -.32, .32, 0, 0));
        dc.DrawGeometry(Ink(.75), null, Star);
        dc.Pop();
        dc.Pop();

        var shape = ShapeOf(words[i].Text);
        double units = Math.Max(.3, shape.Bounds.Width / 100);
        double sung = Math.Min(h * (.086 + .054 * weight), w * widest / units), small = Math.Min(h * (.031 + .009 * weight), w * .15 / units);
        double scale = (sung + (small - sung) * rest) * (.78 + .22 * shown) * (1 + .03 * Math.Clamp(age, 0, 1) * (1 - rest));
        double down = below[i] ? 1 : -1, gap = h * (.024 + .010 * (1 - rest)) + (below[i] ? -shape.Bounds.Top : shape.Bounds.Bottom) * scale / 100;
        double half = shape.Bounds.Width * scale / 200, margin = w * .05;
        double x = Math.Clamp(at.X, margin + half, Math.Max(margin + half, w - margin - half));
        dc.PushOpacity(shown * (1 - .30 * rest));
        dc.PushTransform(new MatrixTransform(scale / 100, 0, 0, scale / 100, x, at.Y + down * gap));
        if (rest < 1)
        {
            dc.PushOpacity((.62 + .3 * flare) * (1 - rest));
            dc.DrawImage(HaloOf(shape), shape.HaloArea);
            dc.Pop();
        }
        dc.DrawGeometry(rest < 1 ? Brushes.White : Ink(1), null, shape.Outline);
        dc.Pop();
        dc.Pop();
    }

    private void Glow(DrawingContext dc, Point at, double radius, double strength)
    {
        var light = new RadialGradientBrush();
        light.GradientStops.Add(new GradientStop(Alpha(.80 * strength), 0));
        light.GradientStops.Add(new GradientStop(Deep(.46 * strength), .22));
        light.GradientStops.Add(new GradientStop(Deep(.14 * strength), .55));
        light.GradientStops.Add(new GradientStop(Deep(0), 1));
        light.Freeze();
        dc.DrawEllipse(light, null, at, radius, radius);
    }

    private Point At(int i, double w, double h) => new(spots[i].X * w, spots[i].Y * h);

    /// <summary>Three star fields, drawn once. Moving through them in turn gives endless depth.</summary>
    private static BitmapSource[] CreateField()
    {
        const int width = 1600, height = 1000;
        return Enumerable.Range(0, 3).Select(layer =>
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                for (int i = 0; i < 420; i++)
                {
                    int id = i + layer * 1000;
                    double size = .55 + 1.5 * Math.Pow(Noise(id, 43), 5), bright = .24 + .72 * Math.Pow(Noise(id, 44), 2);
                    byte cool = (byte)(205 + 50 * Noise(id, 45)), warm = (byte)(205 + 50 * Noise(id, 46));
                    var ink = new SolidColorBrush(Color.FromArgb((byte)(255 * bright), warm, (byte)((warm + cool) / 2), cool));
                    ink.Freeze();
                    dc.DrawEllipse(ink, null, new Point(Noise(id, 41) * width, Noise(id, 42) * height), size, size);
                }
            var field = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            field.Render(visual);
            field.Freeze();
            return (BitmapSource)field;
        }).ToArray();
    }

    // ---- Shared ----

    private int LastStarting(double t)
    {
        int lo = 0, hi = words.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (words[mid].Start <= t) lo = mid + 1; else hi = mid;
        }
        return lo - 1;
    }

    private Shape ShapeOf(string text)
    {
        if (shapes.TryGetValue(text, out var shape)) return shape;
        if (shapes.Count > 120) shapes.Clear();
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 100, Brushes.White, 1);
        var raw = formatted.BuildGeometry(new Point(0, 0));
        // Center on the line, not on the ink, so "you" and "the" share a baseline rhythm.
        var ink = raw.Bounds.IsEmpty ? new Rect(0, 0, 1, 1) : raw.Bounds;
        var group = new GeometryGroup { FillRule = FillRule.Nonzero, Transform = new TranslateTransform(-ink.X - ink.Width / 2, -formatted.Baseline + 35) };
        group.Children.Add(raw);
        var flat = group.GetFlattenedPathGeometry(.12, ToleranceType.Absolute);
        flat.Freeze();
        return shapes[text] = new Shape(flat, flat.Bounds.IsEmpty ? new Rect(-.5, -.5, 1, 1) : flat.Bounds, formatted.Width);
    }

    /// <summary>The word at a quarter size; stretching it back up softens it for streaks and halos.</summary>
    private static BitmapSource SoftOf(Shape shape)
    {
        if (shape.Soft is not null) return shape.Soft;
        const double scale = .25;
        var area = Rect.Inflate(shape.Bounds, 12, 12);
        int width = Math.Clamp((int)Math.Ceiling(area.Width * scale), 1, 1024), height = Math.Clamp((int)Math.Ceiling(area.Height * scale), 1, 256);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, -area.X * scale, -area.Y * scale));
            dc.DrawGeometry(Brushes.White, null, shape.Outline);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        shape.SoftArea = new Rect(area.X, area.Y, width / scale, height / scale);
        return shape.Soft = bitmap;
    }

    /// <summary>The word as blurred light, for the glow behind it.</summary>
    private BitmapSource HaloOf(Shape shape)
    {
        if (shape.Halo is not null) return shape.Halo;
        const double scale = .16;
        const int radius = 2;
        var area = Rect.Inflate(shape.Bounds, 46, 46);
        int width = Math.Clamp((int)Math.Ceiling(area.Width * scale), 1, 800), height = Math.Clamp((int)Math.Ceiling(area.Height * scale), 1, 200);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, -area.X * scale, -area.Y * scale));
            dc.DrawGeometry(Brushes.White, null, shape.Outline);
        }
        var drawn = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        drawn.Render(visual);
        var pixels = new byte[width * height * 4];
        drawn.CopyPixels(pixels, width * 4, 0);
        var color = Deep(1);
        double[] light = new double[width * height], next = new double[light.Length];
        for (int i = 0; i < light.Length; i++) light[i] = pixels[i * 4 + 3];
        for (int pass = 0; pass < 3; pass++)
        {
            Spread(light, next, width, height, 1, width);
            Spread(next, light, height, width, width, 1);
        }
        for (int i = 0; i < light.Length; i++) 
        {
            double alpha = Math.Clamp(light[i] * 1.25, 0, 255);
            pixels[i * 4] = (byte)(alpha * color.B / 255);
            pixels[i * 4 + 1] = (byte)(alpha * color.G / 255);
            pixels[i * 4 + 2] = (byte)(alpha * color.R / 255);
            pixels[i * 4 + 3] = (byte)alpha;
        }
        var halo = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        halo.Freeze();
        shape.HaloArea = new Rect(area.X, area.Y, width / scale, height / scale);
        return shape.Halo = halo;

        static void Spread(double[] from, double[] to, int count, int lines, int stride, int lineStride)
        {
            for (int line = 0; line < lines; line++)
            for (int i = 0; i < count; i++)
            {
                double sum = 0;
                for (int k = -radius; k <= radius; k++) if (i + k >= 0 && i + k < count) sum += from[line * lineStride + (i + k) * stride];
                to[line * lineStride + i * stride] = sum / (2 * radius + 1);
            }
        }
    }

    private Color Alpha(double opacity)
    {
        byte Mix(byte c) => (byte)(255 - (255 - c) * .20);
        return Color.FromArgb((byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)), Mix(tint.R), Mix(tint.G), Mix(tint.B));
    }
    /// <summary>The album's color at full strength, for glows.</summary>
    private Color Deep(double opacity)
    {
        var c = NightfallStage.Vivid(tint);
        return Color.FromArgb((byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B);
    }
    private Brush Ink(double opacity) { var brush = new SolidColorBrush(Alpha(opacity)); brush.Freeze(); return brush; }

    private static Geometry CreateStar()
    {
        var star = new StreamGeometry();
        using (var draw = star.Open())
        {
            draw.BeginFigure(new Point(0, -1), true, true);
            draw.QuadraticBezierTo(new Point(.13, -.13), new Point(1, 0), false, true);
            draw.QuadraticBezierTo(new Point(.13, .13), new Point(0, 1), false, true);
            draw.QuadraticBezierTo(new Point(-.13, .13), new Point(-1, 0), false, true);
            draw.QuadraticBezierTo(new Point(-.13, -.13), new Point(0, -1), false, true);
        }
        star.Freeze();
        return star;
    }

    /// <summary>Repeatable noise from 0 to 1, so a song looks the same every time.</summary>
    private static double Noise(int i, int salt)
    {
        uint x = (uint)(i * 374761393 + salt * 668265263);
        x = (x ^ (x >> 13)) * 1274126177;
        x ^= x >> 16;
        return (x & 0xFFFFFF) / (double)0xFFFFFF;
    }

    private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    private static double Out(double x) { x = 1 - Math.Clamp(x, 0, 1); return 1 - x * x * x; }
}
