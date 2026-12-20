
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Afterglow;

// A small opt-in player, not a desktop service. The main window owns this
// object's lifetime but the island deliberately works while it is minimized.
internal sealed class MiniIsland : Window, IDisposable
{
    private const double DesignWidth = 356;
    private const double DesignHeight = 137;
    private const double ClosedHeight = 58;
    private const double OpenHeight = 111;
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x80;
    private const int WsExAppWindow = 0x40000;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private static readonly SolidColorBrush Ink = Brush("#F4F3F8");
    private static readonly SolidColorBrush Secondary = Brush("#B3FFFFFF");
    private static readonly SolidColorBrush Muted = Brush("#8CFFFFFF");
    private static readonly SolidColorBrush Silent = Brush("#33FFFFFF");
    private static readonly SolidColorBrush Rest = Brush("#14FFFFFF");
    private static readonly SolidColorBrush Hover = Brush("#24FFFFFF");
    private static readonly SolidColorBrush Pressed = Brush("#38FFFFFF");
    private static readonly SolidColorBrush GlyphDark = Brush("#100D15");
    private static readonly Geometry Play = Geometry.Parse("M 2,1 L 11,6.5 L 2,12 Z");
    private static readonly Geometry Pause = Geometry.Parse("M 2,1 H 5 V 12 H 2 Z M 7.5,1 H 10.5 V 12 H 7.5 Z");
    private static readonly Geometry ExpandGlyph = Geometry.Parse("M 3,11 L 11,3 M 6,3 H 11 V 8");
    private static readonly Geometry CloseGlyph = Geometry.Parse("M 3,3 L 10,10 M 3,10 L 10,3");

    private readonly Window host;
    private readonly Action togglePlayback;
    private readonly Action openMain;
    private readonly Action userClosed;
    private readonly DispatcherTimer collapseTimer;
    private readonly Border panel;
    private readonly Border artBox;
    private readonly Image cover;
    private readonly Signal signal;
    private readonly TextBlock titleText;
    private readonly TextBlock artistText;
    private readonly TextBlock elapsed;
    private readonly TextBlock length;
    private readonly TextBlock mode;
    private readonly Border led;
    private readonly Grid detail;
    private readonly ScaleTransform progress = new(0, 1);
    private readonly Border progressFill;
    private readonly Button playButton;
    private readonly Path playPath;
    private readonly Border playFace;
    private bool disposed;
    private bool expanded;
    private bool lowMotion;
    private bool? latestPlaying;
    private IntPtr hwnd;
    private HwndSource? source;
    private (int X, int Y, int Width, int Height)? placed;

    public MiniIsland(Window host, Action togglePlayback, Action openMain, Action closed)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        this.togglePlayback = togglePlayback ?? throw new ArgumentNullException(nameof(togglePlayback));
        this.openMain = openMain ?? throw new ArgumentNullException(nameof(openMain));
        userClosed = closed ?? throw new ArgumentNullException(nameof(closed));

        Title = "Afterglow Mini";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        Width = DesignWidth;
        Height = DesignHeight;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Foreground = Ink;
        SnapsToDevicePixels = true;

        var outer = new Grid { Margin = new Thickness(10, 7, 10, 13) };
        panel = new Border
        {
            CornerRadius = new CornerRadius(21),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("#1FFFFFFF"),
            Background = new LinearGradientBrush(Color.FromRgb(29, 26, 35), Color.FromRgb(21, 19, 26), 90),
            ClipToBounds = true,
            Height = ClosedHeight,
            VerticalAlignment = VerticalAlignment.Top,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = .70, Color = Color.FromRgb(6, 4, 10) }
        };
        outer.Children.Add(panel);
        Content = outer;

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.Child = body;

        var header = new Grid { Margin = new Thickness(9, 0, 8, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(94) });
        body.Children.Add(header);

        var art = new Grid();
        cover = new Image
        {
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Width = 35,
            Height = 35,
            Clip = new RectangleGeometry(new Rect(0, 0, 35, 35), 10, 10)
        };
        signal = new Signal { Width = 30, Height = 25, IsHitTestVisible = false };
        art.Children.Add(signal);
        art.Children.Add(cover);
        artBox = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(11),
            Background = Rest,
            BorderBrush = Hover,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = art
        };
        header.Children.Add(artBox);

        titleText = Label("Afterglow", 13, FontWeights.SemiBold, Ink);
        artistText = Label("", 11, FontWeights.Normal, Secondary);
        artistText.Margin = new Thickness(0, 2, 0, 0);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(titleText);
        labels.Children.Add(artistText);
        var track = new Button
        {
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
            Content = labels,
            Template = FlatTemplate()
        };
        track.Click += (_, _) => this.openMain();
        AutomationProperties.SetName(track, "Open Afterglow");
        track.ToolTip = "Open Afterglow";
        Grid.SetColumn(track, 1);
        header.Children.Add(track);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        playPath = new Path { Data = Play, Width = 12, Height = 13, Fill = GlyphDark, Stretch = Stretch.Uniform };
        playFace = new Border { CornerRadius = new CornerRadius(16), Height = 32, Width = 32, Child = Center(playPath) };
        playButton = new Button
        {
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
            Padding = new Thickness(0),
            Content = playFace,
            Template = FlatTemplate(),
            Margin = new Thickness(0, 0, 4, 0)
        };
        playButton.MouseEnter += (_, _) => SetPlayFace();
        playButton.MouseLeave += (_, _) => SetPlayFace();
        playButton.Click += (_, _) => this.togglePlayback();
        controls.Children.Add(playButton);

        var pop = IconButton(ExpandGlyph, "Open Afterglow");
        pop.Margin = new Thickness(0, 0, 2, 0);
        pop.Click += (_, _) => this.openMain();
        controls.Children.Add(pop);

        var close = IconButton(CloseGlyph, "Hide mini player");
        close.Click += (_, _) => HideFromButton();
        controls.Children.Add(close);
        Grid.SetColumn(controls, 2);
        header.Children.Add(controls);

        detail = new Grid
        {
            Margin = new Thickness(14, 2, 14, 10),
            Opacity = 0,
            IsHitTestVisible = false,
            ClipToBounds = true
        };
        detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(9) });
        detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
        var progressLane = new Grid { Height = 3, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        progressLane.Children.Add(new Border { Background = Silent, CornerRadius = new CornerRadius(2) });
        progressFill = new Border
        {
            CornerRadius = new CornerRadius(2),
            Background = Ink,
            RenderTransform = progress
        };
        progressLane.Children.Add(progressFill);
        detail.Children.Add(progressLane);

        var stats = new Grid();
        elapsed = Label("0:00", 10.1, FontWeights.SemiBold, Ink);
        length = Label("–:––", 10.1, FontWeights.SemiBold, Secondary);
        length.HorizontalAlignment = HorizontalAlignment.Right;
        stats.Children.Add(elapsed);
        stats.Children.Add(length);
        var stateWrap = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        led = new Border
        {
            Width = 5, Height = 5, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(3), Background = Muted
        };
        mode = Label("Paused", 10.5, FontWeights.SemiBold, Muted);
        stateWrap.Children.Add(led);
        stateWrap.Children.Add(mode);
        stats.Children.Add(stateWrap);
        Grid.SetRow(stats, 1);
        detail.Children.Add(stats);
        Grid.SetRow(detail, 1);
        body.Children.Add(detail);

        SetPlayFace();
        SetPlaying(false);
        collapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        collapseTimer.Tick += (_, _) =>
        {
            collapseTimer.Stop();
            if (!panel.IsMouseOver) SetExpanded(false);
        };
        panel.MouseEnter += (_, _) =>
        {
            collapseTimer.Stop();
            SetExpanded(true);
        };
        panel.MouseLeave += (_, _) => collapseTimer.Start();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            collapseTimer.Stop();
            SetExpanded(false, immediate: true);
            placed = null;
        };
        host.Closed += HostClosed;
        host.LocationChanged += HostMoved;
        host.StateChanged += HostMoved;
    }

    public void Open()
    {
        Dispatcher.VerifyAccess();
        if (disposed) return;
        if (!IsVisible)
        {
            try
            {
                SetExpanded(false, immediate: true);
                hwnd = new WindowInteropHelper(this).EnsureHandle();
                source ??= HwndSource.FromHwnd(hwnd);
                source?.RemoveHook(NonActivatingHook);
                source?.AddHook(NonActivatingHook);
                // For clicks that do not explicitly reopen the full player, keep
                // the previous application in focus. This does not pass through clicks.
                int style = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, (style | WsExNoActivate | WsExToolWindow) & ~WsExAppWindow);
                int applied = GetWindowLong(hwnd, GwlExStyle);
                if ((applied & WsExNoActivate) == 0) return;
                placed = null;
                PutOnDisplay();
                Show();
                PutOnDisplay(force: true);
            }
            catch (InvalidOperationException)
            {
                if (IsVisible) Hide();
            }
        }
        else Reposition();
    }

    public void Reposition()
    {
        Dispatcher.VerifyAccess();
        if (disposed || !IsVisible) return;
        if (!PutOnDisplay()) return;
        // WPF reacts to WM_DPICHANGED after our first move; apply the intended
        // physical rectangle again once its layout work is finished.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!disposed && IsVisible) PutOnDisplay(force: true);
        }));
    }

    public void Update(string title, string artist, double positionSeconds, double durationSeconds,
        bool playing, ImageSource? artwork, double level, bool reduceMotion)
    {
        Dispatcher.VerifyAccess();
        if (disposed) return;
        string titleDisplay = string.IsNullOrWhiteSpace(title) ? "Afterglow" : title.Trim();
        string artistDisplay = string.IsNullOrWhiteSpace(artist) ? "" : artist.Trim();
        if (titleText.Text != titleDisplay) titleText.Text = titleDisplay;
        if (artistText.Text != artistDisplay) artistText.Text = artistDisplay;
        if (!ReferenceEquals(cover.Source, artwork))
        {
            cover.Source = artwork;
            cover.Visibility = artwork is null ? Visibility.Collapsed : Visibility.Visible;
            signal.Visibility = artwork is null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (lowMotion != reduceMotion)
        {
            lowMotion = reduceMotion;
            SetExpanded(expanded, immediate: true);
        }
        SetPlaying(playing);

        double duration = double.IsFinite(durationSeconds) ? Math.Max(0, durationSeconds) : 0;
        double position = double.IsFinite(positionSeconds) ? Math.Max(0, positionSeconds) : 0;
        if (duration > 0) position = Math.Min(position, duration);
        progress.ScaleX = duration > 0 ? Math.Clamp(position / duration, 0, 1) : 0;
        string start = Stamp(position);
        string end = duration > 0 ? Stamp(duration) : "–:––";
        if (elapsed.Text != start) elapsed.Text = start;
        if (length.Text != end) length.Text = end;
        if (artwork is null) signal.SetFrame(position, playing, level, reduceMotion);
    }

    private void SetPlayFace()
    {
        playFace.Background = playButton.IsMouseOver ? Brush("#E0FFFFFF") : Ink;
    }

    private void SetPlaying(bool playing)
    {
        if (latestPlaying == playing) return;
        latestPlaying = playing;
        playPath.Data = playing ? Pause : Play;
        string tooltip = playing ? "Pause" : "Play";
        playButton.ToolTip = tooltip;
        AutomationProperties.SetName(playButton, tooltip);
        mode.Text = playing ? "Playing" : "Paused";
        led.Background = playing ? Ink : Muted;
    }

    private void SetExpanded(bool value, bool immediate = false)
    {
        if (expanded == value && !immediate) return;
        expanded = value;
        double height = value ? OpenHeight : ClosedHeight;
        double opacity = value ? 1 : 0;
        if (immediate || lowMotion)
        {
            panel.BeginAnimation(HeightProperty, null);
            detail.BeginAnimation(OpacityProperty, null);
            panel.Height = height;
            detail.Opacity = opacity;
            return;
        }
        double fromHeight = panel.Height;
        double fromOpacity = detail.Opacity;
        panel.Height = height;
        detail.Opacity = opacity;
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(value ? 205 : 145);
        panel.BeginAnimation(HeightProperty, new DoubleAnimation(fromHeight, height, time) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        detail.BeginAnimation(OpacityProperty, new DoubleAnimation(fromOpacity, opacity, time) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
    }

    private void HideFromButton()
    {
        if (!IsVisible) return;
        Hide();
        userClosed();
    }

    internal void SetExpandedForPreview(bool value) => SetExpanded(value, immediate: true);

    public void Dispose()
    {
        Dispatcher.VerifyAccess();
        if (disposed) return;
        disposed = true;
        collapseTimer.Stop();
        host.Closed -= HostClosed;
        host.LocationChanged -= HostMoved;
        host.StateChanged -= HostMoved;
        source?.RemoveHook(NonActivatingHook);
        source = null;
        Close();
    }

    private void HostClosed(object? sender, EventArgs e) => Dispose();
    private void HostMoved(object? sender, EventArgs e) => Reposition();

    private bool PutOnDisplay(bool force = false)
    {
        if (hwnd == IntPtr.Zero) return false;
        var target = MonitorFromWindow(new WindowInteropHelper(host).Handle, 2);
        var info = new NativeMonitorInfo { Size = (uint)Marshal.SizeOf<NativeMonitorInfo>() };
        if (target == IntPtr.Zero || !GetMonitorInfo(target, ref info)) return false;
        var work = info.Work;
        double scale = source?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        try
        {
            if (GetDpiForMonitor(target, 0, out uint dpi, out _) == 0 && dpi > 0) scale = dpi / 96d;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;

        int width = Math.Min((int)Math.Round(DesignWidth * scale), work.Right - work.Left);
        int height = Math.Min((int)Math.Round(DesignHeight * scale), work.Bottom - work.Top);
        if (width <= 0 || height <= 0) return false;
        int dx = work.Left + (work.Right - work.Left - width) / 2;
        int dy = work.Top + (int)Math.Round(3 * scale);
        var bounds = (dx, dy, width, height);
        if (!force && placed == bounds) return false;
        // HWND_TOPMOST | SWP_NOACTIVATE | SWP_NOOWNERZORDER.
        if (!SetWindowPos(hwnd, new IntPtr(-1), dx, dy, width, height, 0x0010 | 0x0200)) return false;
        placed = bounds;
        return true;
    }

    private static IntPtr NonActivatingHook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != WmMouseActivate) return IntPtr.Zero;
        handled = true;
        return new IntPtr(MaNoActivate);
    }

    private static Grid Center(UIElement child)
    {
        var grid = new Grid();
        if (child is FrameworkElement element)
        {
            element.HorizontalAlignment = HorizontalAlignment.Center;
            element.VerticalAlignment = VerticalAlignment.Center;
        }
        grid.Children.Add(child);
        return grid;
    }

    private static TextBlock Label(string text, double size, FontWeight weight, Brush foreground) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Foreground = foreground,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };

    private static ControlTemplate FlatTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var backdrop = new FrameworkElementFactory(typeof(Border));
        backdrop.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        backdrop.AppendChild(presenter);
        template.VisualTree = backdrop;
        return template;
    }

    private static Button IconButton(Geometry glyph, string help)
    {
        var path = new Path
        {
            Data = glyph, Width = 10, Height = 10, Stroke = Secondary, StrokeThickness = 1.35,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Stretch = Stretch.Uniform
        };
        var face = new Border
        {
            Width = 26, Height = 29, CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent, Child = Center(path)
        };
        var button = new Button
        {
            Cursor = System.Windows.Input.Cursors.Hand, Content = face,
            Focusable = false, Padding = new Thickness(0), Template = FlatTemplate(), ToolTip = help
        };
        void UpdateHover()
        {
            face.Background = button.IsMouseOver ? Hover : Brushes.Transparent;
            path.Stroke = button.IsMouseOver ? Ink : Secondary;
        }
        button.MouseEnter += (_, _) => UpdateHover();
        button.MouseLeave += (_, _) => UpdateHover();
        button.PreviewMouseLeftButtonDown += (_, _) => face.Background = Pressed;
        button.PreviewMouseLeftButtonUp += (_, _) => face.Background = button.IsMouseOver ? Hover : Brushes.Transparent;
        AutomationProperties.SetName(button, help);
        return button;
    }

    private sealed class Signal : FrameworkElement
    {
        private Color accent = Colors.White;
        private SolidColorBrush tint = Brush("#AAEEFF");
        private double phase;
        private double energy;
        private bool animate;
        public Color Accent
        {
            set
            {
                if (value == accent) return;
                accent = value;
                tint = new SolidColorBrush(value);
                tint.Freeze();
                InvalidateVisual();
            }
        }
        public void SetFrame(double pos, bool playing, double level, bool reduceMotion)
        {
            bool lively = playing && !reduceMotion && level > .01;
            double amplitude = lively && double.IsFinite(level) ? Math.Clamp(Math.Sqrt(level * 1.5), 0, 1) : 0;
            if (lively == animate && !lively) return;
            energy = amplitude;
            animate = lively;
            phase = pos * 8;
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext context)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 1 || h < 1) return;
            var baseline = new double[] { .16, .27, .50, .70, .44, .28, .15 };
            for (int i = 0; i < baseline.Length; i++)
            {
                double shape = baseline[i];
                if (animate) shape = Math.Clamp(shape * (.63 + energy) + .23 * energy * Math.Sin(phase + i * 1.65), .12, .90);
                double bar = Math.Round(h * shape);
                double x = (w - 23) * .5 + i * 3.6;
                context.DrawRoundedRectangle(tint, null, new Rect(x, (h - bar) / 2, 2, bar), 1, 1);
            }
        }
    }

    private static string Stamp(double seconds)
    {
        int n = (int)Math.Clamp(seconds, 0, 359999);
        return n >= 3600 ? $"{n / 3600}:{n % 3600 / 60:00}:{n % 60:00}" : $"{n / 60}:{n % 60:00}";
    }

    private static SolidColorBrush Brush(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public uint Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newValue);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}

