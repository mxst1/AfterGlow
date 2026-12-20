using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Afterglow;

/// <summary>What each scene does while nobody is singing: the music itself takes the stage.</summary>
internal sealed partial class WordScene
{
    private double show, surge, spin, lastClock;

    /// <summary>The sound being played. Optional; scenes fall back to a gentle idle motion.</summary>
    internal MusicPulse? Pulse { get; set; }

    private double Kick => Pulse?.Kick ?? 0;

    /// <summary>The spectrum at a point from 0 (bass) to 1 (treble).</summary>
    private double Band(double at)
    {
        if (Pulse is null) return .12 + .08 * Math.Sin(time * 2 + at * 9);
        double place = Math.Clamp(at, 0, 1) * (MusicPulse.BandCount - 1);
        int i = Math.Min(MusicPulse.BandCount - 2, (int)place);
        return Math.Max(.03, Pulse.Bands[i] + (Pulse.Bands[i + 1] - Pulse.Bands[i]) * (place - i));
    }

    /// <summary>Rises in intros, solos, and songs without words; gone before the next word arrives.</summary>
    private double ShowAmount()
    {
        if (words.Length == 0) return 1;
        int i = LastStarting(time);
        double ended = i < 0 ? -10 : words[i].End, next = i + 1 < words.Length ? words[i + 1].Start : double.PositiveInfinity;
        if (next - ended < 5.5) return 0;
        return Smooth((time - ended - 2.0) / 1.2) * Smooth((next - time - .7) / .9);
    }

    /// <summary>Moves the parts that the music pushes along.</summary>
    private void Advance()
    {
        double clock = Pulse?.Now ?? 0, dt = Math.Clamp(clock - lastClock, 0, .05);
        lastClock = clock;
        surge += dt * (Kick * 1.5 + .25 * (Pulse?.Swell ?? 0));
        spin += dt * (Kick * .9 + .28 * Math.Pow(Pulse?.Swell ?? 0, 2));
    }

    private static Point Half(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private void RushShow(DrawingContext dc, double w, double h)
    {
        // A tunnel of light whose walls are shaped by the spectrum.
        var middle = new Point(w * .5, h * .50);
        const int rings = 11, points = 64;
        double travel = time * .22 + surge * .55;
        for (int r = 0; r < rings; r++)
        {
            double phase = (r / (double)rings + travel) % 1, depth = 1.03 - phase;
            int id = (int)Math.Floor(r / (double)rings + travel) * 3 + r;
            double radius = h * .085 / depth, light = Math.Sin(Math.PI * Math.Pow(phase, 1.4)) * (.35 + .65 * Kick);
            if (radius > w) continue;
            var edge = new Point[points];
            for (int k = 0; k < points; k++)
            {
                double angle = 2 * Math.PI * k / points + r * .2 + time * .10, u = Math.Abs(k / (double)points * 2 - 1);
                double reach = radius * (1 + .55 * Band(u) * (.4 + .6 * phase));
                edge[k] = new Point(middle.X + Math.Cos(angle) * reach * 1.35, middle.Y + Math.Sin(angle) * reach);
            }
            var ring = new StreamGeometry();
            using (var draw = ring.Open())
            {
                draw.BeginFigure(Half(edge[^1], edge[0]), false, true);
                for (int k = 0; k < points; k++) draw.QuadraticBezierTo(edge[k], Half(edge[k], edge[(k + 1) % points]), true, true);
            }
            ring.Freeze();
            var color = id % 3 == 0 ? Alpha(1) : Deep(1);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Fade(color, .16 * light * show)), h * .020 * (.4 + phase)) { LineJoin = PenLineJoin.Round }, ring);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Fade(color, .85 * light * show)), h * .0026 * (.5 + 1.6 * phase)) { LineJoin = PenLineJoin.Round }, ring);
        }
        Glow(dc, middle, h * (.16 + .12 * Kick), .55 * show);
    }

    private void ConstellationShow(DrawingContext dc, double w, double h)
    {
        // Stars join into a ring that breathes with the spectrum.
        const int stars = 40;
        var middle = new Point(w * .5, h * .545);
        var at = Enumerable.Range(0, stars).Select(i =>
        {
            double angle = 2 * Math.PI * i / stars + spin * .5 + time * .05, u = Math.Abs(i / (double)stars * 2 - 1);
            double reach = h * (.165 + .015 * Noise(i, 170) + .175 * Band(u));
            return (At: new Point(middle.X + Math.Cos(angle) * reach * 1.15, middle.Y + Math.Sin(angle) * reach), Power: Band(u));
        }).ToArray();
        Glow(dc, middle, h * (.30 + .06 * Kick), (.22 + .22 * Kick) * show);
        for (int i = 0; i < stars; i++)
        {
            var (a, b) = (at[i], at[(i + 1) % stars]);
            dc.DrawLine(new Pen(new SolidColorBrush(Deep(.28 * show)), h * .007), a.At, b.At);
            dc.DrawLine(new Pen(Ink((.30 + .6 * a.Power) * show), Math.Max(1, h * .0016)), a.At, b.At);
            if (i % 5 == 0) dc.DrawLine(new Pen(Ink(.16 * show), 1), a.At, at[(i + 15) % stars].At);
        }
        foreach (var (p, power) in at)
        {
            double arm = h * (.006 + .020 * power);
            Glow(dc, p, arm * 2.4, .8 * show);
            dc.PushTransform(new MatrixTransform(arm, 0, 0, arm, p.X, p.Y));
            dc.DrawGeometry(Ink(show), null, Star);
            dc.Pop();
        }
    }

    /// <summary>Equalizer tubes, drawn into the sign so the street reflects them too.</summary>
    private void NeonShow(DrawingContext dc, double w, double h, double floor)
    {
        const int bars = 23;
        double step = w * .60 / bars, wide = step * .56, foot = floor - h * .085;
        for (int i = 0; i < bars; i++)
        {
            double u = Math.Abs(i - (bars - 1) / 2.0) / (bars / 2.0), tall = Math.Max(wide, h * .42 * Band(u * .92));
            var color = NeonInk(i % 2);
            var box = new Rect(w * .20 + i * step + (step - wide) / 2, foot - tall, wide, tall);
            double on = show * (.80 + .20 * Kick);
            foreach (var (alpha, width) in new[] { (.07, .034), (.13, .019), (.95, .0056) })
                dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Fade(color, alpha * on)), h * width), box, wide / 2, wide / 2);
            var hot = Color.FromRgb((byte)(255 - (255 - color.R) * .15), (byte)(255 - (255 - color.G) * .15), (byte)(255 - (255 - color.B) * .15));
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Fade(hot, on)), h * .0026), box, wide / 2, wide / 2);
        }
    }

    /// <summary>Light standing up from the ring around the cover.</summary>
    private void OrbitShow(DrawingContext dc, Point middle, double radius, double tilt, double h, bool back)
    {
        const int bars = 84;
        for (int i = 0; i < bars; i++)
        {
            double angle = 2 * Math.PI * i / bars + spin + time * .12, z = Math.Cos(angle);
            if (z < 0 != back) continue;
            double u = Math.Abs(i / (double)bars * 2 - 1), power = Band(u), tall = h * .36 * power * (.75 + .25 * z);
            var foot = new Point(middle.X + Math.Sin(angle) * radius, middle.Y + z * tilt * 1.25);
            double light = show * (.45 + .55 * (z + 1) / 2);
            var beam = new LinearGradientBrush(Fade(i % 2 == 0 ? Deep(1) : Alpha(1), 0), Fade(i % 2 == 0 ? Deep(1) : Alpha(1), light), 0);
            beam.StartPoint = new Point(0, 0); beam.EndPoint = new Point(0, 1);
            beam.Freeze();
            double wide = h * .0062 * (.7 + .3 * z);
            dc.DrawRectangle(beam, null, new Rect(foot.X - wide / 2, foot.Y - tall, wide, tall));
            dc.DrawEllipse(Ink(light), null, foot, wide * .6, wide * .4);
        }
    }

    /// <summary>Flames along the bottom, and a burst of sparks on every drum hit.</summary>
    private void EmbersShow(double w, double h, Action<double, double, double, bool> spark)
    {
        if (Pulse is null) return;
        double power = .35 + .65 * show;
        for (int n = 0; n < Pulse.Hits.Count; n++)
        {
            double age = Pulse.Now - Pulse.Hits[n];
            if (age is < 0 or > 1.4) continue;
            int id = (int)(Pulse.Hits[n] * 50);
            double x0 = w * (.12 + .76 * Noise(id, 171));
            for (int k = 0; k < 120 * power; k++)
            {
                int q = id * 131 + k;
                double life = .5 + .9 * Noise(q, 172);
                if (age > life) continue;
                double angle = -Math.PI / 2 + (Noise(q, 173) - .5) * 1.9, speed = h * (.35 + 1.15 * Noise(q, 174)) * (.75 + .5 * show);
                spark(x0 + Math.Cos(angle) * speed * age, h * 1.01 + Math.Sin(angle) * speed * age + h * .75 * age * age, 420 * (1 - age / life), k % 6 == 0);
            }
        }
        if (show < .01) return;
        const int columns = 72;
        int tick = (int)(Pulse.Now * 60);
        for (int c = 0; c < columns; c++)
        {
            double u = Math.Abs(c - (columns - 1) / 2.0) / (columns / 2.0), tall = h * (.06 + .78 * Band(u * .9)) * show;
            for (int k = 0; k < 96; k++)
            {
                double rise = (Noise(c * 97 + k, 175) + Pulse.Now * (.9 + 1.1 * Noise(c * 97 + k, 176))) % 1;
                double sway = Math.Sin(Pulse.Now * 3.1 + c * .5 + rise * 5) * w * .010 * rise;
                double x = w * (.23 + .54 * (c + Noise(c * 97 + k, 177)) / columns) + sway + (u < 0 ? 0 : (.5 - (c + .5) / columns) * rise * w * .05);
                spark(x, h * .985 - rise * tall, 760 * Math.Pow(1 - rise, 1.1) * (.6 + .4 * Noise(tick + k * 7 + c, 178)), k % 7 == 0);
            }
        }
    }
}
