using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Afterglow;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool self = args.Length > 0 && args[0] == "--self-test";
        bool smoke = args.Length > 0 && args[0] == "--smoke-test";
        bool image = args.Length > 0 && args[0] == "--preview";
        string? report = args.Length > 1 ? Path.GetFullPath(args[1]) : null;
        if (self)
        {
            try
            {
                ParserTests();
                LyricsTests.Run();
                var info = new FileInfo(DemoMusic.EnsureFile());
                Check(info.Length == 44 + (int)(DemoMusic.Length * 22050) * 4, "Demo WAV size");
                Write(report, "PASS: timestamp parsing, Unicode text, sorting, duplicates, translations, fractions, offset, cue boundaries, blank cue, input cap, word-timed LRCLIB documents, title and artist matching, rate limiting, saved lyrics, demo WAV.");
                return 0;
            }
            catch (Exception ex) { Write(report, "FAIL: " + ex); return 1; }
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var window = new MainWindow(smoke || image);
        app.MainWindow = window;
        if (smoke || image)
        {
            window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
            {
                try
                {
                    if (smoke)
                    {
                        await window.CheckNightfallPlayback();
                        await window.CheckPlayback();
                        window.CheckStudio();
                        Write(report, "PASS: Nightfall opened by default, original Nightfall track played silently, its lyrics followed the seek and pause restored transport; switched to Studio, original Studio demo played silently, position advanced, seek changed lyrics, pause worked, word highlighting followed actual timestamps, scene colors updated, zero-brightness desktop edges opened and closed, and the mini player collapsed and restored the app with both scenes.");
                    }
                    if (image && report is not null)
                    {
                        if (args.Length > 2 && int.TryParse(args[2], out int w)) window.Width = w;
                        if (args.Length > 3 && int.TryParse(args[3], out int h)) window.Height = h;
                        window.UpdateLayout();
                        string mode = args.Length > 4 ? args[4] : "nightfall";
                        double time = args.Length > 5 && double.TryParse(args[5], System.Globalization.CultureInfo.InvariantCulture, out double supplied) ? supplied : 8.4;
                        bool show = mode.EndsWith("-show", StringComparison.Ordinal); // The scene without lyrics.
                        if (show) mode = mode[..^5];
                        if (mode is "nightfall" or "nightfall-intro" || Enum.TryParse<NightfallStyle>(mode, true, out _))
                        {
                            window.ChooseStyle(Enum.TryParse<NightfallStyle>(mode, true, out var style) ? style : NightfallStyle.Rush, show);
                            window.PreviewNightfall(time, mode == "nightfall-intro");
                        }
                        else { window.PreviewNightfall(0, true); window.PreviewStudio(mode, time); }
                        window.UpdateLayout();
                        var visual = (Visual)window.Content;
                        var element = (FrameworkElement)window.Content;
                        var target = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        target.Render(visual);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(target));
                        using var stream = File.Create(report);
                        encoder.Save(stream);
                    }
                    app.Shutdown(0);
                }
                catch (Exception ex)
                {
                    if (smoke) Write(report, "FAIL: " + ex);
                    else if (report is not null) Write(report + ".error.txt", ex.ToString());
                    app.Shutdown(1);
                }
            }));
        }
        return app.Run(window);
    }

    private static void ParserTests()
    {
        var lyrics = Lyrics.Parse("[ar:Test]\n[00:02.5][00:08.500]first ✨\n[١:03]ignore\n[00:02:500]traducción\n[00:06.020]middle\n[00:10.20]\n[offset:+500]");
        Check(lyrics.Cues.Count == 4, "Valid timestamps, multiple timestamps, and duplicate-time translation");
        Check(lyrics.Cues[0] == new LyricCue(2, "first ✨\ntraducción"), "Translation order, Unicode, and offset");
        Check(lyrics.Cues[1] == new LyricCue(5.52, "middle"), "Fraction");
        Check(lyrics.Cues[^1].Text.Length == 0, "Instrumental marker");
        Check(lyrics.ActiveAt(1.999, 0) == -1 && lyrics.ActiveAt(2, 0) == 0, "Cue boundary");
        Check(lyrics.ActiveAt(4.52, 1) == 1 && lyrics.ActiveAt(5.52, -1) == 0, "Manual audio offset");
        Check(Lyrics.Demo.Cues.First().Text == "The city turns to violet", "Demo starts on cue 0");
        try { _ = Lyrics.Parse(new string('x', Lyrics.Limit + 1)); throw new InvalidDataException("Oversize lyrics accepted."); }
        catch (InvalidDataException ex) when (ex.Message.Contains("1 MB")) { }
    }

    private static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
    private static void Write(string? path, string text)
    {
        if (path is not null) File.WriteAllText(path, text + Environment.NewLine);
        else Console.WriteLine(text);
    }
}