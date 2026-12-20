using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

/// <summary>
/// Nightfall's now-playing layer. At rest: clock, cover, and transport. While lyrics run, the same
/// cover travels to the corner and the clock steps back, leaving the screen to the words.
/// </summary>
internal sealed class NightfallIntro : Canvas
{
    private static readonly Typeface Display = Type("Segoe UI Variable Display, Segoe UI", FontWeights.SemiBold);
    private static readonly Typeface Strong = Type("Segoe UI Variable Text, Segoe UI", FontWeights.SemiBold);
    private static readonly Typeface Plain = Type("Segoe UI Variable Text, Segoe UI", FontWeights.Normal);
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Brush Paper = White(255), Soft = White(176), Faint = White(44), Hover = White(34), Ring = White(150);
    private static readonly Brush Dark = Sleeve.Ink(16, 13, 21, 255);
    private const string PlayIcon = "\uF5B0", PauseIcon = "\uF8AE", RewindIcon = "\uEB9E", ForwardIcon = "\uEB9D", PreviousIcon = "\uF8AC", NextIcon = "\uF8AD";

    private readonly Button back, play, forward;
    private BitmapSource? art;
    private string title = "", artist = "", time = "", date = "";
    private double position, duration, amount = 1, unit = 1;
    private bool playing, canSeek, skipsTracks, clockStays;
    private Rect rail;

    public event Action? PlayPauseRequested;
    public event Action? PreviousRequested;
    public event Action? NextRequested;
    public event Action<double>? SeekRequested;

    public NightfallIntro()
    {
        ClipToBounds = true;
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        back = MakeButton(RewindIcon, false, "Back ten seconds", () => PreviousRequested?.Invoke());
        play = MakeButton(PlayIcon, true, "Play", () => PlayPauseRequested?.Invoke());
        forward = MakeButton(ForwardIcon, false, "Forward ten seconds", () => NextRequested?.Invoke());
        Children.Add(back);
        Children.Add(play);
        Children.Add(forward);
    }

    internal BitmapSource? SourceArtwork => art;

    /// <summary>Keeps the clock at the top while words run, instead of moving it to the corner.</summary>
    public bool ClockStays
    {
        get => clockStays;
        set { if (clockStays != value) { clockStays = value; InvalidateVisual(); } }
    }

    /// <param name="amount">One is the resting view; zero leaves the screen to the lyrics.</param>
    public void Update(BitmapSource cover, string title, string artist, double position, double duration, bool playing,
        double amount, bool canPlay, bool canSeek, bool skipsTracks, bool canBack, bool canForward, DateTime now)
    {
        Dispatcher.VerifyAccess();
        title = Short(title, "Untitled track");
        artist = Short(artist, "");
        position = Seconds(position);
        duration = Seconds(duration);
        amount = double.IsFinite(amount) ? Math.Clamp(amount, 0, 1) : 1;
        string time = now.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Replace("tt", "").Trim(), CultureInfo.CurrentCulture);
        string date = now.ToString("dddd, MMMM d", CultureInfo.CurrentCulture);
        // Redraw for progress only once the line has grown by a visible amount.
        double step = Math.Min(.5, .5 * duration / Math.Max(200, amount < .01 ? RenderSize.Width : rail.Width));
        bool same = ReferenceEquals(art, cover) && this.title == title && this.artist == artist && this.time == time && this.date == date
            && Math.Abs(this.position - position) < step && this.duration == duration && this.amount == amount && this.canSeek == canSeek;
        if (this.title != title || this.artist != artist)
            AutomationProperties.SetName(this, artist.Length == 0 ? title : title + " by " + artist);
        art = cover;
        this.title = title;
        this.artist = artist;
        this.time = time;
        this.date = date;
        if (!same) this.position = position;
        this.duration = duration;
        this.amount = amount;
        this.canSeek = canSeek;
        if (this.playing != playing)
        {
            this.playing = playing;
            Describe(play, playing ? PauseIcon : PlayIcon, playing ? "Pause" : "Play");
        }
        if (this.skipsTracks != skipsTracks)
        {
            this.skipsTracks = skipsTracks;
            Describe(back, skipsTracks ? PreviousIcon : RewindIcon, skipsTracks ? "Previous track" : "Back ten seconds");
            Describe(forward, skipsTracks ? NextIcon : ForwardIcon, skipsTracks ? "Next track" : "Forward ten seconds");
        }
        play.IsEnabled = canPlay;
        back.IsEnabled = canBack;
        forward.IsEnabled = canForward;
        foreach (var button in new[] { back, play, forward })
        {
            button.Opacity = Math.Pow(amount, 2.4);
            button.Visibility = amount > .06 ? Visibility.Visible : Visibility.Collapsed;
            button.IsHitTestVisible = amount > .77;
            button.IsTabStop = amount > .77 && button.IsEnabled;
        }
        Cursor = amount > .77 && canSeek ? Cursors.Hand : null;
        if (!same) InvalidateVisual();
    }

    protected override Size ArrangeOverride(Size size)
    {
        double w = size.Width, h = size.Height;
        unit = Math.Clamp(h / 760, .68, 1.7);
        double span = Math.Min(Math.Max(Math.Min(h * .36, w * .42), 280 * unit), w - 60);
        rail = new Rect((w - span) / 2, h * .786, span, 4 * unit);
        double row = h * .874;
        Place(back, w / 2 - 66 * unit, row, 44 * unit, 19 * unit);
        Place(play, w / 2, row, 58 * unit, 21 * unit);
        Place(forward, w / 2 + 66 * unit, row, 44 * unit, 19 * unit);
        foreach (var button in new[] { back, play, forward }) button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return base.ArrangeOverride(size);

        static void Place(Button button, double x, double y, double side, double icon)
        {
            button.Width = button.Height = side;
            button.FontSize = icon;
            SetLeft(button, x - side / 2);
            SetTop(button, y - side / 2);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = RenderSize.Width, h = RenderSize.Height;
        if (w < 40 || h < 40) return;
        double rest = amount * amount * (3 - 2 * amount), away = 1 - rest;
        double margin = Math.Max(26, w * .045), thumb = 54 * unit;
        double side = Math.Min(h * .36, w * .42);

        // One cover moves between both layouts.
        var large = new Rect((w - side) / 2, h * .283, side, side);
        var small = new Rect(margin, h - margin * .82 - thumb, thumb, thumb);
        double Between(double a, double b) => a + (b - a) * away;
        double size = Between(large.Width, small.Width);
        Sleeve.Draw(dc, art, new Rect(Between(large.X, small.X), Between(large.Y, small.Y), size, size),
            Between(Math.Clamp(side * .035, 7, 16), 8 * unit), .45 + .55 * rest);

        if (rest > .01)
        {
            dc.PushOpacity(Math.Pow(rest, 1.6));
            if (!clockStays) DrawClock(1);
            double wide = Math.Min(w - 2 * margin, Math.Max(side, 460 * unit));
            var name = Text(title, Display, 24 * unit, Paper, wide);
            var by = Text(artist, Plain, 16 * unit, Soft, wide);
            dc.DrawText(name, new Point((w - name.Width) / 2, h * .672));
            dc.DrawText(by, new Point((w - by.Width) / 2, h * .672 + name.Height + 1));
            DrawRail(dc);
            dc.Pop();
        }
        if (clockStays) DrawClock(rest);
        if (away > .01)
        {
            dc.PushOpacity(Math.Pow(away, 2.2));
            double left = margin + thumb + 15 * unit, center = h - margin * .82 - thumb / 2;
            double room = w * .5 - left;
            var name = Text(title, Strong, 16 * unit, Paper, room);
            var by = Text(artist, Plain, 13.5 * unit, Soft, room);
            double block = name.Height + (artist.Length > 0 ? by.Height : 0);
            dc.DrawText(name, new Point(left, center - block / 2));
            if (artist.Length > 0) dc.DrawText(by, new Point(left, center - block / 2 + name.Height));
            if (!clockStays)
            {
                var digits = Text(time, Strong, 22 * unit, Paper);
                dc.DrawText(digits, new Point(w - margin - digits.Width, center - digits.Height / 2));
            }
            if (duration > 0)
            {
                dc.DrawRectangle(White(22), null, new Rect(0, h - 2.5, w, 2.5));
                dc.DrawRectangle(White(150), null, new Rect(0, h - 2.5, w * Math.Clamp(position / duration, 0, 1), 2.5));
            }
            dc.Pop();
        }

        // Drawn at its full size and scaled, so the digits never jitter on the way.
        void DrawClock(double large)
        {
            double scale = .66 + .34 * large;
            var digits = Text(time, Display, h * .142, Paper);
            var day = Text(date, Strong, 17 * unit, Soft);
            dc.PushOpacity(.74 + .26 * large);
            dc.DrawText(day, new Point((w - day.Width) / 2, h * .052));
            dc.PushTransform(new ScaleTransform(scale, scale, w / 2, h * .052 + day.Height));
            dc.DrawText(digits, new Point((w - digits.Width) / 2, h * .058 + day.Height * .62));
            dc.Pop();
            dc.Pop();
        }
    }

    private void DrawRail(DrawingContext dc)
    {
        double round = rail.Height / 2;
        dc.DrawRoundedRectangle(Faint, null, rail, round, round);
        if (duration <= 0) return;
        double filled = Math.Clamp(position / duration, 0, 1) * rail.Width;
        if (filled > rail.Height) dc.DrawRoundedRectangle(Paper, null, new Rect(rail.X, rail.Y, filled, rail.Height), round, round);
        var start = Text(Clock(position), Strong, 12 * unit, Soft);
        var left = Text("-" + Clock(Math.Max(0, duration - position)), Strong, 12 * unit, Soft);
        dc.DrawText(start, new Point(rail.X, rail.Bottom + 6 * unit));
        dc.DrawText(left, new Point(rail.Right - left.Width, rail.Bottom + 6 * unit));
    }

    private bool OnRail(Point point)
    {
        var area = rail;
        area.Inflate(4, 11 * unit);
        return amount > .77 && canSeek && duration > 0 && area.Contains(point);
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hit) =>
        OnRail(hit.HitPoint) ? new PointHitTestResult(this, hit.HitPoint) : null;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        if (OnRail(point))
        {
            SeekRequested?.Invoke(Math.Clamp((point.X - rail.X) / rail.Width, 0, 1) * duration);
            e.Handled = true;
            return;
        }
        base.OnMouseLeftButtonDown(e);
    }

    private static Button MakeButton(string icon, bool primary, string name, Action invoke)
    {
        var plate = new FrameworkElementFactory(typeof(Border), "Plate");
        plate.SetValue(Border.CornerRadiusProperty, new CornerRadius(100));
        plate.SetValue(Border.BackgroundProperty, primary ? Paper : Brushes.Transparent);
        plate.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        plate.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        plate.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = plate };
        template.Triggers.Add(On(IsMouseOverProperty, true, Border.BackgroundProperty, primary ? White(226) : Hover));
        template.Triggers.Add(On(IsKeyboardFocusedProperty, true, Border.BorderBrushProperty, Ring));
        template.Triggers.Add(On(System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, true, OpacityProperty, .7));
        template.Triggers.Add(On(IsEnabledProperty, false, OpacityProperty, .32));
        var button = new Button
        {
            Template = template, FontFamily = Icons, Foreground = primary ? Dark : Paper, Content = icon, Cursor = Cursors.Hand, FocusVisualStyle = null
        };
        Describe(button, icon, name);
        button.Click += (_, _) => invoke();
        return button;

        static Trigger On(DependencyProperty when, bool value, DependencyProperty set, object to)
        {
            var trigger = new Trigger { Property = when, Value = value };
            trigger.Setters.Add(new Setter(set, to, "Plate"));
            return trigger;
        }
    }

    private static void Describe(Button button, string icon, string name)
    {
        button.Content = icon;
        button.ToolTip = name;
        AutomationProperties.SetName(button, name);
    }

    private FormattedText Text(string text, Typeface face, double size, Brush brush, double width = 0)
    {
        var result = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (width > 0)
        {
            result.MaxLineCount = 1;
            result.Trimming = TextTrimming.CharacterEllipsis;
            result.MaxTextWidth = Math.Max(20, width);
        }
        return result;
    }

    private static string Short(string? value, string fallback)
    {
        string s = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        if (s.Length > 160) s = s[..(char.IsHighSurrogate(s[159]) ? 159 : 160)];
        return s.Replace('\n', ' ').Replace('\r', ' ');
    }
    private static string Clock(double seconds)
    {
        int whole = (int)seconds;
        return whole >= 3600 ? $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}" : $"{whole / 60}:{whole % 60:00}";
    }
    private static double Seconds(double t) => double.IsFinite(t) ? Math.Clamp(t, 0, 24 * 60 * 60) : 0;
    private static Brush White(byte alpha) => Sleeve.Ink(255, 255, 255, alpha);
    private static Typeface Type(string family, FontWeight weight) => new(new FontFamily(family), FontStyles.Normal, weight, FontStretches.Normal);
}
