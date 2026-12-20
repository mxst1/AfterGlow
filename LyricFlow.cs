using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace Afterglow;

/// <summary>
/// A scrolling column of lyrics. The sung line is bright and settles near one height; its neighbours
/// recede. Words fill only when the lyrics carry real word timing; line-timed lyrics light as a whole.
/// </summary>
internal sealed class LyricFlow : FrameworkElement
{
    private const int EntryLimit = 2000;
    private const double DotGap = 3.5;
    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Display, Segoe UI, Segoe UI Emoji"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface SmallFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private enum Kind { Line, Dots, Rest }
    private sealed class Entry
    {
        public double At, End, Top, Height, TextHeight, Y, Speed, Light;
        public Kind Kind;
        public string Text = "", Sub = "";
        public LyricWord[]? Words;
        public bool RightToLeft;
        public FormattedText? Main, Small;
        public Geometry? Shape, SmallShape;
        public List<Segment>? Segments;
    }
    private readonly record struct Segment(Geometry Shape, Geometry? Clip, Rect Bounds, double Start, double End);

    private readonly bool immersive;
    private Lyrics? source;
    private Entry[] entries = [];
    private Size laidOut;
    private double em = 40, seconds, lastClock = double.NaN;
    private int active = -1, hover = -1;
    private bool steady, settle = true;
    private string label = "";

    /// <param name="immersive">Oversized text with few neighbours, for Nightfall. Otherwise a readable, clickable list.</param>
    public LyricFlow(bool immersive)
    {
        this.immersive = immersive;
        ClipToBounds = true;
        Focusable = false;
        IsHitTestVisible = !immersive;
        AutomationProperties.SetName(this, "Timed lyrics");
    }

    public event Action<double>? SeekRequested;
    public bool CanSeek { get; set; }
    internal string ActiveText => active >= 0 ? entries[active].Text : "";
    internal string ActiveWord
    {
        get
        {
            if (active < 0 || entries[active].Words is not { } words) return "";
            int at = Array.FindLastIndex(words, word => word.Seconds <= seconds);
            return at < 0 ? "" : entries[active].Text.Substring(words[at].Start, words[at].Length).Trim();
        }
    }

    /// <param name="clock">Elapsed seconds that drive motion, separate from the song position.</param>
    public void Update(Lyrics lyrics, double songSeconds, double clock, bool reduceMotion)
    {
        Dispatcher.VerifyAccess();
        if (!ReferenceEquals(lyrics, source))
        {
            source = lyrics;
            entries = Compile(lyrics);
            laidOut = default;
            hover = -1;
            settle = true;
        }
        double dt = double.IsFinite(lastClock) ? Math.Clamp(clock - lastClock, 0, .05) : 0;
        if (clock - lastClock > 1) settle = true; // Returning to this view shouldn't replay the scroll.
        lastClock = clock;
        steady = reduceMotion;
        if (!double.IsFinite(songSeconds)) songSeconds = 0;
        bool moved = Math.Abs(seconds - songSeconds) > .0005;
        seconds = songSeconds;
        active = Find(seconds);
        string now = ActiveText;
        if (label != now)
        {
            // Screen readers hear about new lines, never individual frames.
            label = now;
            AutomationProperties.SetName(this, now.Length == 0 ? "Timed lyrics" : now);
        }
        if (RenderSize.Width < 60 || RenderSize.Height < 60) return;
        if (laidOut != RenderSize) Arrange();
        if (Animate(dt) || moved) InvalidateVisual();
    }

    /// <summary>Skip the scroll on the next update, for still previews.</summary>
    internal void Settle() => settle = true;

    private static Entry[] Compile(Lyrics lyrics)
    {
        var list = new List<Entry>();
        var cues = lyrics.Cues;
        if (cues.Count > 0 && cues[0].Text.Length > 0 && cues[0].Seconds > DotGap)
            list.Add(new Entry { At = 0, Kind = Kind.Dots });
        for (int i = 0; i < cues.Count && list.Count < EntryLimit; i++)
        {
            var cue = cues[i];
            var parts = cue.Text.Split('\n', 2);
            if (string.IsNullOrWhiteSpace(parts[0]))
            {
                int next = i + 1;
                while (next < cues.Count && string.IsNullOrWhiteSpace(cues[next].Text)) next++;
                if (next == cues.Count) { list.Add(new Entry { At = cue.Seconds, Kind = Kind.Rest }); break; }
                if (cues[next].Seconds - cue.Seconds > DotGap) list.Add(new Entry { At = cue.Seconds, Kind = Kind.Dots });
                i = next - 1;
                continue;
            }
            var words = cue.Words?.Where(word => word.Start >= 0 && word.Length > 0 && word.Start + word.Length <= parts[0].Length
                && double.IsFinite(word.Seconds)).OrderBy(word => word.Start).ToArray();
            list.Add(new Entry
            {
                At = cue.Seconds, Text = parts[0], Sub = parts.Length > 1 ? parts[1].Trim() : "",
                Words = words is { Length: > 0 } ? words : null, RightToLeft = IsRightToLeft(parts[0])
            });
        }
        for (int i = 0; i < list.Count; i++) list[i].End = i + 1 < list.Count ? list[i + 1].At : list[i].At + 8;
        return list.ToArray();
    }

    private int Find(double when)
    {
        int lo = 0, hi = entries.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (entries[mid].At <= when) lo = mid + 1; else hi = mid;
        }
        return lo - 1;
    }

    private void Arrange()
    {
        laidOut = RenderSize;
        double w = RenderSize.Width, h = RenderSize.Height;
        em = immersive ? Math.Clamp(Math.Min(h * .112, w * .070), 28, 168) : Math.Clamp(Math.Min(h * .078, w * .080), 21, 50);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double top = 0, gap = em * (immersive ? .50 : .62);
        foreach (var entry in entries)
        {
            entry.Shape = entry.SmallShape = null;
            entry.Segments = null;
            entry.Main = entry.Small = null;
            if (entry.Kind == Kind.Line)
            {
                entry.Main = Format(entry.Text, Face, em, em * 1.14, entry.RightToLeft, 4);
                Balance(entry.Main);
                entry.TextHeight = entry.Height = entry.Main.Height;
                if (entry.Sub.Length > 0)
                {
                    entry.Small = Format(entry.Sub, SmallFace, em * .46, em * .62, entry.RightToLeft, 3);
                    entry.Height += em * .14 + entry.Small.Height;
                }
            }
            else entry.Height = entry.Kind == Kind.Dots ? em * .8 : 0;
            entry.Top = top;
            top += entry.Height + gap;
        }
        settle = true;

        FormattedText Format(string text, Typeface face, double size, double lineHeight, bool rtl, int lines) =>
            new(text, CultureInfo.CurrentUICulture, rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, face, size, Brushes.White, dpi)
            { MaxTextWidth = TextWidth, MaxLineCount = lines, Trimming = TextTrimming.WordEllipsis, LineHeight = lineHeight };
    }

    /// <summary>Narrows wrapped text until its rows are even, so a line never ends with one stranded word.</summary>
    private static void Balance(FormattedText text)
    {
        double full = text.MaxTextWidth, height = text.Height;
        if (height < text.LineHeight * 1.5) return;
        double narrow = full * .4, wide = full;
        for (int i = 0; i < 7; i++)
        {
            double middle = (narrow + wide) / 2;
            text.MaxTextWidth = middle;
            if (text.Height > height + 1 || text.MinWidth > middle) narrow = middle; else wide = middle;
        }
        text.MaxTextWidth = wide;
    }

    private double TextWidth => Math.Max(40, laidOut.Width * .965);

    /// <returns>Whether anything is still moving.</returns>
    private bool Animate(double dt)
    {
        if (entries.Length == 0) return false;
        int focus = Math.Max(0, active);
        double scroll = RenderSize.Height * (immersive ? .47 : .40) - (entries[focus].Top + entries[focus].Height / 2);
        bool jump = settle || steady, moving = settle;
        settle = false;
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            double target = entry.Top + scroll, light = i == active ? 1 : 0;
            if (jump || Math.Abs(i - focus) > 14) { entry.Y = target; entry.Speed = 0; entry.Light = light; continue; }
            // Lines below follow slightly later than the sung one, so the column moves like a ribbon.
            double stiffness = i <= focus ? 11.5 : Math.Max(6.2, 11.5 - (i - focus) * 1.05);
            entry.Speed += (-2 * stiffness * entry.Speed - stiffness * stiffness * (entry.Y - target)) * dt;
            entry.Y += entry.Speed * dt;
            entry.Light += (light - entry.Light) * (1 - Math.Exp(-dt / (light > entry.Light ? .10 : .20)));
            if (Math.Abs(entry.Y - target) > .05 || Math.Abs(entry.Light - light) > .004) moving = true;
            else { entry.Y = target; entry.Speed = 0; entry.Light = light; }
        }
        return moving;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // Keeps the whole column clickable.
        if (laidOut != RenderSize || entries.Length == 0) return;
        int focus = Math.Max(0, active);
        double fade = h * (immersive ? .16 : .13);
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Kind == Kind.Rest || entry.Y > h || entry.Y + entry.Height < 0) continue;
            double middle = entry.Y + entry.Height / 2;
            // Neighbours are gone by the time they would touch the edge; the sung line always stays.
            double edge = Math.Clamp(Math.Min((entry.Y + em * .1) / fade, (h - entry.Y - entry.Height + em * .1) / fade), 0, 1);
            edge += (1 - edge) * entry.Light;
            int ahead = i - focus;
            double idle = immersive
                ? ahead > 0 ? .34 * Math.Pow(.46, ahead - 1) : ahead < 0 ? .15 * Math.Pow(.4, -ahead - 1) : .34
                : ahead >= 0 ? Math.Max(.20, .42 - .05 * ahead) : Math.Max(.16, .30 + .04 * ahead);
            if (i == hover && CanSeek) idle = Math.Max(idle, .72);
            if (edge <= .01 || idle < .012 && entry.Light < .01) continue;

            double scale = steady ? 1 : (immersive ? .93 : .965) + (immersive ? .07 : .035) * entry.Light;
            dc.PushOpacity(edge);
            dc.PushTransform(new ScaleTransform(scale, scale, entry.RightToLeft ? w : 0, middle));
            dc.PushTransform(new TranslateTransform(0, entry.Y));
            if (entry.Kind == Kind.Dots) DrawDots(dc, entry);
            else DrawLine(dc, entry, idle);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }

    private void DrawLine(DrawingContext dc, Entry entry, double idle)
    {
        entry.Shape ??= Outline(entry.Main!, Origin(entry, entry.Main!, 0));
        double lit = entry.Light;
        if (entry.Words is null || lit < .004)
            dc.DrawGeometry(White(idle + (1 - idle) * lit), null, entry.Shape);
        else
        {
            entry.Segments ??= Split(entry);
            double waiting = idle + (.40 - idle) * lit, sung = idle + (1 - idle) * lit;
            foreach (var segment in entry.Segments)
            {
                double p = Math.Clamp((seconds - segment.Start) / Math.Max(.05, segment.End - segment.Start), 0, 1);
                double lift = steady ? 0 : -em * .03 * lit * (1 - Math.Pow(1 - p, 3));
                Brush ink;
                if (p <= 0) ink = White(waiting);
                else if (p >= 1 || steady) ink = White(sung);
                else
                {
                    double soft = Math.Max(em * .45, segment.Bounds.Width * .3);
                    double travelled = (segment.Bounds.Width + soft) * p;
                    double from = entry.RightToLeft ? segment.Bounds.Right - travelled + soft : segment.Bounds.Left + travelled - soft;
                    var sweep = new LinearGradientBrush
                    {
                        MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(from, 0),
                        EndPoint = new Point(entry.RightToLeft ? from - soft : from + soft, 0)
                    };
                    sweep.GradientStops.Add(new GradientStop(Alpha(sung), 0));
                    sweep.GradientStops.Add(new GradientStop(Alpha(waiting), 1));
                    sweep.Freeze();
                    ink = sweep;
                }
                if (lift != 0) dc.PushTransform(new TranslateTransform(0, lift));
                if (segment.Clip is not null) dc.PushClip(segment.Clip);
                dc.DrawGeometry(ink, null, segment.Shape);
                if (segment.Clip is not null) dc.Pop();
                if (lift != 0) dc.Pop();
            }
        }
        if (entry.Small is null) return;
        entry.SmallShape ??= Outline(entry.Small, Origin(entry, entry.Small, entry.TextHeight + em * .14));
        dc.DrawGeometry(White(idle * .8 + (.72 - idle * .8) * lit), null, entry.SmallShape);
    }

    /// <summary>Three dots fill across an instrumental break.</summary>
    private void DrawDots(DrawingContext dc, Entry entry)
    {
        if (entry.Light < .01) return;
        double p = Math.Clamp((seconds - entry.At) / Math.Max(.1, entry.End - entry.At), 0, 1), r = em * .125;
        double swell = steady ? 1 : 1 + .07 * Math.Sin(seconds * 2.4);
        for (int i = 0; i < 3; i++)
        {
            double on = Math.Clamp(p * 3 - i, 0, 1);
            dc.DrawEllipse(White((.26 + .74 * on) * entry.Light), null, new Point(r * 1.3 + i * em * .42, entry.Height / 2), r * swell, r * swell);
        }
    }

    private List<Segment> Split(Entry entry)
    {
        var result = new List<Segment>();
        var words = entry.Words!;
        var origin = Origin(entry, entry.Main!, 0);
        for (int i = 0; i < words.Length; i++)
        {
            // Each piece runs up to the next word, so punctuation and spaces are never dropped.
            int from = i == 0 ? 0 : words[i].Start, to = i + 1 < words.Length ? words[i + 1].Start : entry.Text.Length;
            if (to <= from) continue;
            var clip = entry.Main!.BuildHighlightGeometry(origin, from, to - from);
            if (clip is null || clip.Bounds.IsEmpty) continue;
            var box = clip.Bounds;
            Geometry shape = entry.Shape!;
            if (box.Height < em * 1.6 && !entry.RightToLeft)
            {
                // Usual case: the piece sits on one row and can be its own small outline.
                var piece = new FormattedText(entry.Text[from..to], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, em,
                    Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip) { LineHeight = em * 1.14 };
                shape = Outline(piece, new Point(box.X, box.Y));
                clip = null;
            }
            else if (box.Height < em * 1.6) // Highlight boxes would otherwise shave the tails off letters.
                clip = new RectangleGeometry(new Rect(box.X, box.Y, box.Width, box.Height + em * .16));
            if (clip?.CanFreeze == true) clip.Freeze();
            double start = words[i].Seconds, next = i + 1 < words.Length ? words[i + 1].Seconds : Math.Min(entry.End, start + .7);
            result.Add(new Segment(shape, clip, box, start, Math.Min(next, start + 1.6)));
        }
        return result;
    }

    // Right-to-left lines finish flush with the right edge of the column.
    private Point Origin(Entry entry, FormattedText text, double y) =>
        new(entry.RightToLeft && text.BuildGeometry(new Point(0, 0)) is { } shape && !shape.Bounds.IsEmpty ? laidOut.Width - shape.Bounds.Right : 0, y);

    private static Geometry Outline(FormattedText text, Point origin)
    {
        var shape = text.BuildGeometry(origin) ?? Geometry.Empty;
        if (shape.CanFreeze) shape.Freeze();
        return shape;
    }

    private static Color Alpha(double opacity) => Color.FromArgb((byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)), 255, 255, 255);
    private static Brush White(double opacity) { var brush = new SolidColorBrush(Alpha(opacity)); brush.Freeze(); return brush; }

    private static bool IsRightToLeft(string text)
    {
        foreach (char c in text)
        {
            if (c is >= '\u0590' and <= '\u08ff') return true;
            if (char.IsLetter(c)) return false;
        }
        return false;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        laidOut = default;
    }

    private int LineAt(Point point) => Array.FindIndex(entries, entry => entry.Kind == Kind.Line
        && point.Y >= entry.Y - em * .2 && point.Y <= entry.Y + entry.Height + em * .2);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int over = CanSeek ? LineAt(e.GetPosition(this)) : -1;
        Cursor = over >= 0 ? Cursors.Hand : null;
        if (over == hover) return;
        hover = over;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hover < 0) return;
        hover = -1;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        int line = CanSeek ? LineAt(e.GetPosition(this)) : -1;
        if (line < 0) return;
        SeekRequested?.Invoke(entries[line].At);
        e.Handled = true;
    }
}
