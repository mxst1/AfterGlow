using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Afterglow;

/// <summary>
/// Optional desktop lighting. Four small layered tool windows draw only the monitor rim.
/// They never activate, capture the desktop, intercept clicks, or register input hooks.
/// </summary>
internal sealed class EdgeOverlay : IDisposable
{
    private const double DefaultDepth = 39;
    private const int FramesPerSecond = 30;
    private Window? host;
    private RimStrip[]? strips;
    private int generation;
    private MonitorArea? placement;
    private bool disposed, arranging;
    private long lastFrame;
    private long nextPlacementCheck;
    private Color? lastA;
    private Color? lastB;

    public bool IsVisible => strips is not null;

    public void SetVisible(bool enabled, Window owner)
    {
        if (disposed || arranging) return;
        owner.Dispatcher.VerifyAccess();
        if (!enabled)
        {
            Hide();
            return;
        }

        if (host != owner) Hide();
        var h = new WindowInteropHelper(owner).Handle;
        if (h == IntPtr.Zero) return;
        host = owner;

        // Creating, showing, and moving windows can make WPF draw a frame before the call returns,
        // which comes straight back to Update. It must not see a half-built set of strips.
        arranging = true;
        var made = new RimStrip?[4];
        try
        {
            // Keep the layers across monitor moves and use physical rectangles, including
            // arrangements with a negative origin or different DPI from the main screen.
            if (strips is null)
            {
                owner.Closed += HostClosed;
                for (int i = 0; i < made.Length; i++)
                    made[i] = new RimStrip((Side)i);
                strips = made!;
                lastA = null;
                lastB = null;
                lastFrame = 0;
            }
            if (!Position()) Hide();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (strips is null)
                foreach (var strip in made) strip?.Close();
            Hide();
        }
        finally { arranging = false; }
    }

    public void Update(Color a, Color b, double intensity, double smoothedPeak, bool reduceMotion)
    {
        if (disposed || arranging || strips is null || host is null) return;
        host.Dispatcher.VerifyAccess();
        long now = Stopwatch.GetTimestamp();
        if (now >= nextPlacementCheck)
        {
            if (!Position())
            {
                Hide();
                return;
            }
        }
        if (now - lastFrame < Stopwatch.Frequency / FramesPerSecond) return;
        lastFrame = now;

        if (a != lastA || b != lastB)
        {
            foreach (var strip in strips) strip.SetPalette(a, b);
            lastA = a;
            lastB = b;
        }

        double level = Unit(intensity), peak = Math.Sqrt(Unit(smoothedPeak));
        // Keep a low visible baseline so the gradient does not blink fully off between notes.
        double gain = reduceMotion ? 0.56 : 0.27 + 0.70 * peak;
        foreach (var strip in strips) strip.SetBrightness(level * gain);
    }

    public void Dispose()
    {
        if (disposed) return;
        Hide();
        disposed = true;
    }

    private void HostClosed(object? sender, EventArgs e) => Dispose();

    private void Hide()
    {
        if (host is not null) host.Closed -= HostClosed;
        host = null;
        placement = null;
        nextPlacementCheck = 0;
        var closing = strips;
        strips = null;
        ++generation;
        if (closing is null) return;
        foreach (var strip in closing)
            strip?.Close();
    }

    private bool Position()
    {
        nextPlacementCheck = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        if (host is null || strips is null) return false;
        var hwnd = new WindowInteropHelper(host).Handle;
        if (hwnd == IntPtr.Zero) return false;
        var source = HwndSource.FromHwnd(hwnd);
        if (source is null) return false;
        var monitor = MonitorFromWindow(hwnd, 2);
        if (monitor == IntPtr.Zero) return false;
        var info = new NativeMonitorInfo { cbSize = (uint)Marshal.SizeOf<NativeMonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;
        var r = info.Monitor;
        if (r.Right <= r.Left || r.Bottom <= r.Top) return false;
        var dpi = ReadMonitorScale(monitor, source);
        var depth = Math.Clamp((int)Math.Round(DefaultDepth * dpi), 10, Math.Max(10, Math.Min(r.Right - r.Left, r.Bottom - r.Top) / 4));
        var newPlacement = new MonitorArea(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, depth);
        if (newPlacement == placement) return true;
        placement = newPlacement;
        int refreshGeneration = generation;
        foreach (var strip in strips)
            if (!strip.Place(newPlacement)) return false;
        // WPF may recompute its intended size when processing the first monitor/DPI transition.
        // Reapply native rectangles once after the framework's Loaded/Render work settles.
        _ = host.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (generation != refreshGeneration || strips is null || placement != newPlacement) return;
            foreach (var strip in strips)
            {
                if (!strip.Place(newPlacement))
                {
                    Hide();
                    return;
                }
            }
        }));
        return true;
    }

    private static double ReadMonitorScale(IntPtr monitor, HwndSource source)
    {
        try
        {
            if (GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0)
                return dpi / 96d;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return source.CompositionTarget?.TransformToDevice.M11 ?? 1;
    }

    private static double Unit(double n) => double.IsFinite(n) ? Math.Clamp(n, 0, 1) : 0;

    private enum Side { Top, Right, Bottom, Left }

    private readonly record struct MonitorArea(int X, int Y, int Width, int Height, int Depth);

    private sealed class RimStrip
    {
        private readonly Side side;
        private readonly Window window;
        private readonly Rectangle fill;
        private readonly IntPtr handle;

        public RimStrip(Side side)
        {
            this.side = side;
            fill = new Rectangle
            {
                Opacity = 0,
                IsHitTestVisible = false,
                OpacityMask = Feather(side)
            };
            window = new Window
            {
                Title = "Afterglow screen edge",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Topmost = true,
                Focusable = false,
                IsHitTestVisible = false,
                Background = Brushes.Transparent,
                Width = 1,
                Height = 1,
                Content = fill
            };
            handle = new WindowInteropHelper(window).EnsureHandle();
            var src = HwndSource.FromHwnd(handle);
            src?.AddHook(WindowProc);
            const long required = WsExTransparent | WsExToolWindow | WsExNoActivate;
            SetStyle(handle, GetStyle(handle) | required);
            if ((GetStyle(handle) & required) != required)
            {
                window.Close();
                throw new InvalidOperationException("Unable to enable click-through on the desktop edge.");
            }
        }

        public void SetPalette(Color a, Color b)
        {
            Point end = side is Side.Top or Side.Bottom ? new Point(1, 0) : new Point(0, 1);
            if (side is Side.Bottom or Side.Left) (a, b) = (b, a);
            var gradient = new LinearGradientBrush(a, b, new Point(0, 0), end);
            gradient.Freeze();
            fill.Fill = gradient;
        }

        public void SetBrightness(double opacity)
        {
            opacity = Unit(opacity);
            if (Math.Abs(fill.Opacity - opacity) > 0.002 || opacity == 0 || opacity == 1)
                fill.Opacity = opacity;
        }

        public bool Place(MonitorArea m)
        {
            (int x, int y, int w, int h) = side switch
            {
                Side.Top => (m.X, m.Y, m.Width, m.Depth),
                Side.Bottom => (m.X, m.Y + m.Height - m.Depth, m.Width, m.Depth),
                Side.Left => (m.X, m.Y, m.Depth, m.Height),
                _ => (m.X + m.Width - m.Depth, m.Y, m.Depth, m.Height)
            };
            // Hit testing alone is not sufficient cross-process: combine the
            // layered-window transparent style with no-activation and HTTRANSPARENT.
            try
            {
                if (!SetWindowPos(handle, new IntPtr(-1), x, y, w, h, SwpNoActivate)) return false;
                if (window.IsVisible) return true;
                window.Show();
                return SetWindowPos(handle, new IntPtr(-1), x, y, w, h, SwpNoActivate);
            }
            catch (InvalidOperationException) { return false; }
        }

        public void Close() => window.Close();

        private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
        {
            if (msg == 0x0084) // WM_NCHITTEST
            {
                handled = true;
                return new IntPtr(-1); // HTTRANSPARENT
            }
            if (msg == 0x0021) // WM_MOUSEACTIVATE
            {
                handled = true;
                return new IntPtr(3); // MA_NOACTIVATE
            }
            return IntPtr.Zero;
        }

        private static LinearGradientBrush Feather(Side side)
        {
            (Point start, Point end) = side switch
            {
                Side.Top => (new Point(0, 0), new Point(0, 1)),
                Side.Bottom => (new Point(0, 1), new Point(0, 0)),
                Side.Left => (new Point(0, 0), new Point(1, 0)),
                _ => (new Point(1, 0), new Point(0, 0))
            };
            var mask = new LinearGradientBrush { StartPoint = start, EndPoint = end };
            mask.GradientStops.Add(new GradientStop(Colors.White, 0));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(170,255,255,255), 0.09));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(80,255,255,255), 0.33));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(19,255,255,255), 0.66));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,255,255), 1));
            mask.Freeze();
            return mask;
        }
    }

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const uint SwpNoActivate = 0x0010;

    private static long GetStyle(IntPtr hwnd) => IntPtr.Size == 8 ? GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() : GetWindowLong(hwnd, GwlExStyle);
    private static void SetStyle(IntPtr hwnd, long style)
    {
        if (IntPtr.Size == 8) _ = SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style));
        else _ = SetWindowLong(hwnd, GwlExStyle, unchecked((int)style));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public uint cbSize;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);
    [DllImport("Shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint x, out uint y);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

