using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Afterglow;

/// <summary>
/// The lyric scene without controls: behind the desktop icons as a live wallpaper, or over everything while you are away.
/// The Windows wallpaper setting is never touched, so closing this brings the usual desktop straight back.
/// </summary>
internal sealed class AmbientWindow : Window
{
    private readonly NightfallStage stage = new();
    private readonly NightfallIntro label = new();
    private readonly LyricFlow lines = new(immersive: true);
    private readonly WordScene scene = new();
    private readonly Grid root = new() { Background = Brushes.Black, ClipToBounds = true };
    private double wordsShown, opened;
    private IntPtr handle, parent, host;

    public bool Wallpaper { get; }

    internal readonly record struct View(Lyrics Lyrics, bool HasWords, double LyricTime, double Position, double Duration, bool Playing, double Now, double Level, double Intensity,
        double StyleOpacity, NightfallStyle Style, Color Accent, BitmapSource Backdrop, BitmapSource Cover, string Title, string Artist, MusicPulse Pulse, bool ReduceMotion);

    private AmbientWindow(bool wallpaper)
    {
        Wallpaper = wallpaper;
        Title = wallpaper ? "Afterglow wallpaper" : "Afterglow";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = !wallpaper;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -30000; // Placed in real pixels once it exists.
        Width = Height = 200;
        if (!wallpaper) Cursor = Cursors.None;
        root.Children.Add(stage);
        root.Children.Add(scene);
        root.Children.Add(label);
        root.Children.Add(lines);
        label.IsHitTestVisible = false;
        root.SizeChanged += (_, e) =>
        {
            double side = Math.Max(26, e.NewSize.Width * .045), unit = Math.Clamp(e.NewSize.Height / 760, .68, 1.7);
            lines.Margin = new Thickness(side, 24 * unit, side, side * .82 + 70 * unit);
        };
        Content = root;
        if (!wallpaper) root.Opacity = 0;
    }

    /// <returns>Null when Windows will not allow it.</returns>
    public static AmbientWindow? Open(bool wallpaper, IntPtr near)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(near, 2), ref info)) return null;
        var area = info.Monitor;
        var window = new AmbientWindow(wallpaper);
        try
        {
            window.handle = new WindowInteropHelper(window).EnsureHandle();
            long extra = GetWindowLongPtr(window.handle, -20).ToInt64() | 0x80 | 0x08000000; // Tool window, never activated.
            SetWindowLongPtr(window.handle, -20, new IntPtr(wallpaper ? extra | 0x20 : extra));
            if (wallpaper && !window.GoBehindIcons()) { window.Close(); return null; }
            window.Show();
            if (wallpaper)
            {
                var at = new NativePoint { X = area.Left, Y = area.Top };
                ScreenToClient(window.parent, ref at);
                SetWindowPos(window.host, IconLayer(window.parent), at.X, at.Y, area.Right - area.Left, area.Bottom - area.Top, 0x0050);
                SetWindowPos(window.handle, IntPtr.Zero, 0, 0, area.Right - area.Left, area.Bottom - area.Top, 0x0010);
            }
            else SetWindowPos(window.handle, new IntPtr(-1), area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, 0x0010);
            return window;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            try { window.Close(); } catch (InvalidOperationException) { }
            return null;
        }
    }

    /// <summary>False once Explorer has restarted and taken the desktop, and this window, with it.</summary>
    public bool Alive => IsWindow(handle) && (!Wallpaper || IsWindow(parent));

    public void Present(in View v)
    {
        double dt = opened == 0 ? 0 : Math.Clamp(v.Now - opened, 0, .1);
        opened = v.Now;
        if (!Wallpaper && root.Opacity < 1) root.Opacity = Math.Min(1, root.Opacity + dt / 1.2);
        bool isLines = v.Style == NightfallStyle.Lines;
        // Pausing leaves the clock and the light.
        wordsShown = Math.Clamp(wordsShown + (v.Playing && (v.HasWords || !isLines) ? dt : -dt) / .5, 0, 1);
        stage.SetLook(wordsShown > .5 && v.Style == NightfallStyle.Rush ? 1 : 0, wordsShown > .5 && v.Style is not (NightfallStyle.Rush or NightfallStyle.Lines) ? 1 : 0,
            wordsShown > .5 && v.Style == NightfallStyle.Skyline ? 0 : wordsShown > .5 && v.Style == NightfallStyle.Rain ? .45 : 1);
        stage.Impact = v.Playing ? Math.Max(scene.Impact, v.Pulse.Kick * .6) : 0;
        stage.SetArtwork(v.Backdrop, v.Accent, v.ReduceMotion);
        stage.SetFrame(v.Now, v.Level, v.Playing, v.ReduceMotion, v.Intensity);
        label.ClockStays = !isLines;
        label.Update(v.Cover, v.Title, v.Artist, v.Position, v.Duration, v.Playing, 0, false, false, false, false, false, DateTime.Now);
        scene.Opacity = isLines ? 0 : wordsShown * v.StyleOpacity;
        lines.Opacity = isLines ? wordsShown * v.StyleOpacity : 0;
        scene.Pulse = v.Pulse;
        scene.Cover = v.Backdrop;
        if (scene.Opacity > 0) scene.Update(v.Lyrics, v.HasWords ? v.LyricTime : v.Now, v.Style, v.Accent, stage.Energy);
        if (lines.Opacity > 0) lines.Update(v.Lyrics, v.LyricTime, v.Now, v.ReduceMotion);
    }

    private bool GoBehindIcons()
    {
        var desktop = FindWindow("Progman", null);
        if (desktop == IntPtr.Zero) return false;
        // Asks Explorer to split the desktop into icons and a layer behind them.
        SendMessageTimeout(desktop, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out _);
        if (IconLayer(desktop) != IntPtr.Zero) parent = desktop; // Windows 11 24H2 and later.
        else
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((top, _) =>
            {
                if (IconLayer(top) == IntPtr.Zero) return true;
                found = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                return false;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) return false;
            parent = found;
        }
        long style = GetWindowLongPtr(handle, -16).ToInt64();
        SetWindowLongPtr(handle, -16, new IntPtr((style & ~0x80000000L) | 0x40000000L)); // A child, not a popup.
        // Windows 11 only shows layered windows here, and WPF removes that style from its own, so a plain window carries it.
        host = CreateWindowEx(0x00080000 | 0x20 | 0x08000000, "Static", null, 0x40000000 | 0x02000000 | 4, 0, 0, 1, 1, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (host == IntPtr.Zero) return false;
        SetLayeredWindowAttributes(host, 0, 255, 2);
        return SetParent(handle, host) != IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (host != IntPtr.Zero) DestroyWindow(host);
        host = IntPtr.Zero;
    }

    private static IntPtr IconLayer(IntPtr top) => FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);

    /// <summary>Seconds since the mouse or keyboard was last used.</summary>
    public static double IdleSeconds
    {
        get
        {
            var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
            return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Time) / 1000.0 : 0;
        }
    }

    /// <summary>A game, film, or presentation is running.</summary>
    public static bool SomethingIsFullscreen => SHQueryUserNotificationState(out int state) == 0 && state is (2 or 3 or 4);

    /// <summary>
    /// Looks at points across the display for any bare desktop. Asking which window is active isn't enough:
    /// after Show Desktop, Windows can still report a fullscreen window that is no longer in front.
    /// </summary>
    public static bool DesktopShows(IntPtr near)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(near, 2), ref info)) return true;
        const int across = 9, down = 7;
        for (int i = 0; i < across * down; i++)
        {
            var at = new NativePoint
            {
                X = info.Monitor.Left + (int)((i % across + .5) / across * (info.Monitor.Right - info.Monitor.Left)),
                Y = info.Monitor.Top + (int)((i / across + .5) / down * (info.Monitor.Bottom - info.Monitor.Top))
            };
            var top = GetAncestor(WindowFromPoint(at), 2);
            if (top == IntPtr.Zero) continue;
            var name = new System.Text.StringBuilder(32);
            _ = GetClassName(top, name, name.Capacity);
            if (name.ToString() is "Progman" or "WorkerW") return true;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public uint Size; public NativeRect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    private delegate bool WindowVisitor(IntPtr window, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string type, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string type, string? name);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visit, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr a, IntPtr b, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint extra, string type, string? name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint at);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
}
