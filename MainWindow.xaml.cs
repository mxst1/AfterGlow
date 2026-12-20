using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Afterglow;

public partial class MainWindow : Window
{
    private enum Mode { Demo, Local, Live }
    private Mode mode;
    private readonly SceneSettings scene;
    private readonly MediaPlayer player = new();
    private readonly NowPlaying windowsMedia = new();
    private readonly ReactiveAudio output = new();
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private readonly bool preview;
    private readonly CancellationTokenSource lifetime = new();
    private Lyrics lyrics = Lyrics.Demo;
    private TrackSnapshot? live;
    private LiveArtwork? lastAutomaticArtwork;
    private double liveObserved;
    private double? liveSeek;
    private double seekHoldUntil;
    private bool keepingAwake;
    private string title = "Midnight Frequency";
    private string artist = "Afterglow";
    private string? mediaPath;
    private Task<string>? demoTask;
    private bool ready, playing, mediaReady, fullscreen, pointerHidden, pinned, wasClosed;
    private double lastFrame;
    private string? lookupKey;
    private bool loadingLookup, updatingTimeline, started;
    private string? playbackError;
    private long lyricRevision;
    private double toastUntil, lastInput;
    private WindowState previousState;
    private Rect windowed;

    public MainWindow() : this(false) {}
    internal MainWindow(bool preview)
    {
        this.preview = preview;
        scene = preview ? new SceneSettings() : SceneSettings.Read();
        InitializeComponent();
        InitializeStudio();
        InitializeNightfall();
        BrightnessSlider.Value = scene.Intensity;
        SyncSlider.Value = scene.Sync;
        VolumeSlider.Value = scene.Volume;
        ReactToggle.IsChecked = scene.React;
        ReduceToggle.IsChecked = scene.ReduceMotion;
        AutoLyricsToggle.IsChecked = scene.FindLyrics;
        MatchToggle.IsChecked = scene.MatchMusic;
        MatchToggle.IsEnabled = WordListener.Available;
        AutoStyleToggle.IsChecked = scene.AutoStyle;
        WallpaperToggle.IsChecked = scene.Wallpaper;
        AwayToggle.IsChecked = scene.WhenAway;
        ApplyPalette();
        UpdateSettingsLabels();
        player.Volume = scene.Volume;
        RootGrid.Focusable = true;
        KeyDown += Keys;
        PreviewMouseMove += PointerMoved;
        DragOver += OnDrag;
        Drop += OnDrop;
        player.MediaOpened += MediaOpened;
        player.MediaEnded += MediaEnded;
        player.MediaFailed += MediaFailed;
        windowsMedia.Changed += MediaSessionChanged;
        Loaded += Begin;
        LocationChanged += (_, _) => UpdateEdgePlacement();
        StateChanged += (_, _) => UpdateEdgePlacement();
        Closed += End;
        if (!preview)
        {
            // Follow whatever this PC is playing. The demo is there when asked for.
            mode = Mode.Live;
            lyrics = Lyrics.Empty;
            title = "Nothing playing";
            artist = "";
        }
        ready = true;
        ApplyNightfall(scene.Nightfall, persist: false);
        UpdateTrackLabels();
        UpdateStage(0);
    }

    private async void Begin(object sender, RoutedEventArgs e)
    {
        if (started) return;
        started = true;
        Keyboard.Focus(RootGrid);
        lastInput = watch.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += Frame;
        if (preview) await ActivateDemo(start: false, userChoice: false);
        else
        {
            SetLive(userChoice: false);
            await StartWindowsMedia();
        }
    }

    private async Task StartWindowsMedia()
    {
        try { await windowsMedia.StartAsync(); }
        catch { /* A Windows media session is optional. */ }
    }

    private void End(object? sender, EventArgs e)
    {
        wasClosed = true;
        CompositionTarget.Rendering -= Frame;
        KeepAwake(false);
        lifetime.Cancel();
        StopListening();
        windowsMedia.Changed -= MediaSessionChanged;
        windowsMedia.Dispose();
        output.Dispose();
        DisposeEdges();
        EndAmbient();
        EndStudio();
        player.Close();
        if (!preview) scene.Save();
        lifetime.Dispose();
    }

    private async Task ActivateDemo(bool start, bool userChoice, bool? useNightfall = null)
    {
        if (userChoice) pinned = true;
        if (!userChoice && mode != Mode.Demo) return;
        bool modern = useNightfall ?? nightfallActive;
        ChangeMode(Mode.Demo);
        nightfallDemo = modern;
        lyrics = modern ? NightfallDemo.TimedLyrics : Lyrics.Demo;
        title = modern ? NightfallDemo.Title : "Midnight Frequency";
        artist = modern ? NightfallDemo.Artist : "Afterglow";
        playing = start;
        ApplyPalette();
        UpdateStage(0);
        try
        {
            var read = modern ? nightfallDemoTask ??= Task.Run(NightfallDemo.EnsureFile) : demoTask ??= Task.Run(DemoMusic.EnsureFile);
            var file = await read;
            if (wasClosed || mode != Mode.Demo || nightfallDemo != modern) return;
            LoadMedia(file, playing);
        }
        catch (Exception ex)
        {
            if (modern) nightfallDemoTask = null; else demoTask = null;
            if (!wasClosed && mode == Mode.Demo && nightfallDemo == modern)
            {
                playing = false;
                Notify("Could not prepare demo audio: " + ex.Message, 6);
            }
        }
    }

    private void ChangeMode(Mode next)
    {
        lyricRevision++;
        playbackError = null;
        mode = next;
        player.Close();
        mediaReady = false;
        mediaPath = null;
        playing = false;
        lyrics = Lyrics.Empty;
        lyricsAutomatic = false;
        lookupKey = resolvedKey = null;
        liveSeek = null;
        ClearCover();
        lastAutomaticArtwork = null;
    }

    private void LoadMedia(string path, bool start)
    {
        mediaPath = path;
        player.Open(new Uri(path, UriKind.Absolute));
        player.Volume = scene.Volume;
        playing = start;
        if (playing) player.Play();
        else player.Pause();
        UpdateTransport();
    }

    private void SetLocal(string path)
    {
        if (!File.Exists(path)) { Notify("That track file no longer exists."); return; }
        try
        {
            pinned = true;
            ChangeMode(Mode.Local);
            string track = Path.GetFileNameWithoutExtension(path);
            int split = track.IndexOf(" - ", StringComparison.Ordinal);
            artist = split > 0 ? track[..split].Trim() : "";
            title = split > 0 ? track[(split + 3)..].Trim() : track;
            if (string.IsNullOrWhiteSpace(title)) title = track;
            string sidecar = Path.ChangeExtension(path, ".lrc");
            string? lyricError = null;
            if (File.Exists(sidecar))
            {
                try { lyrics = Lyrics.Load(sidecar); }
                catch (Exception ex) { lyricError = "Could not read the matching .lrc: " + ex.Message; }
            }
            LoadMedia(path, start: true);
            _ = LoadTrackArt(path);
            UpdateTrackLabels();
            UpdateStage(0);
            if (lyricError is not null) Notify(lyricError, 6);
        }
        catch (Exception ex) { Notify("Could not open this track: " + ex.Message, 6); }
    }

    private void SetLive(bool userChoice)
    {
        if (userChoice) pinned = true;
        if (mode != Mode.Live) ChangeMode(Mode.Live);
        ReadLiveTrack();
        if (live is null && userChoice) Notify("Start a track in Spotify or another Windows media app. Afterglow will pick it up.", 5);
    }

    private void MediaSessionChanged(TrackSnapshot? snapshot)
    {
        if (wasClosed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => MediaSessionChanged(snapshot)); return; }
        string oldKey = LiveKey(live);
        live = HoldSeek(snapshot, sameTrack: oldKey == LiveKey(snapshot));
        liveObserved = watch.Elapsed.TotalSeconds;
        if (mode != Mode.Live)
        {
            if (!pinned && mode == Mode.Demo && !playing && snapshot?.IsPlaying == true) SetLive(userChoice: false);
            return;
        }
        if (oldKey != LiveKey(snapshot)) ReadLiveTrack();
        else
        {
            RefreshLiveCover();
            UpdateTransport();
        }
    }

    /// <summary>Windows can report the old position for a couple of seconds after a player seeks.</summary>
    private TrackSnapshot? HoldSeek(TrackSnapshot? snapshot, bool sameTrack)
    {
        double expected = Position();
        if (snapshot is not null && sameTrack && mode == Mode.Live && watch.Elapsed.TotalSeconds < seekHoldUntil
            && Math.Abs(snapshot.Position.TotalSeconds - expected) > 1.5)
            return snapshot with { Position = TimeSpan.FromSeconds(expected) };
        seekHoldUntil = 0;
        return snapshot;
    }

    private static string LiveKey(TrackSnapshot? snapshot) => snapshot?.Identity.Key ?? "";
    private string TrackKey() => mode switch { Mode.Live => "live:" + LiveKey(live), Mode.Local => "local:" + mediaPath, _ => "demo" };

    private void ReadLiveTrack()
    {
        string key = TrackKey();
        if (lookupKey != key) { lyrics = Lyrics.Empty; lyricsAutomatic = false; lookupKey = key; resolvedKey = null; liveSeek = null; ClearCover(); }
        title = live?.Title ?? "Nothing playing";
        artist = live?.Artist ?? "";
        RefreshLiveCover();
        UpdateTrackLabels();
        UpdateStage(Position());
    }

    private void RefreshLiveCover()
    {
        var incoming = live?.Artwork;
        // A cover chosen by hand wins for this track, including when the OS publishes late.
        bool manual = coverArt is not null && !ReferenceEquals(coverArt, lastAutomaticArtwork?.Image);
        lastAutomaticArtwork = incoming;
        if (!manual && !ReferenceEquals(coverArt, incoming?.Image))
            SetCover(incoming?.Image, incoming?.Palette);
    }

    private void MediaOpened(object? sender, EventArgs e)
    {
        if (mode == Mode.Live) return;
        mediaReady = true;
        UpdateTransport();
    }

    private void MediaEnded(object? sender, EventArgs e)
    {
        if (mode == Mode.Live) return;
        playing = false;
        player.Pause();
        UpdateTransport();
    }

    private void MediaFailed(object? sender, ExceptionEventArgs e)
    {
        if (mode == Mode.Live) return;
        playbackError = e.ErrorException?.ToString();
        mediaReady = playing = false;
        UpdateTransport();
        Notify("Windows couldn't play this file. Try an MP3, WAV, or AAC file.", 6);
    }

    private void Frame(object? sender, EventArgs e)
    {
        double now = watch.Elapsed.TotalSeconds;
        bool onScreen = IsVisible && WindowState != WindowState.Minimized;
        // Follow the display closely, but ease off when only the mini player, or nothing, is showing.
        if (now - lastFrame < (onScreen || away is not null ? .012 : wallpaper is not null ? .030 : island?.IsVisible == true ? .033 : .25)) return;
        double elapsedFrame = Math.Clamp(now - lastFrame, 0, .1);
        lastFrame = now;
        ResolveLyrics(now);
        ListenAlong(now);
        KeepAwake(fullscreen && IsVisible && IsPlaying());
        if (liveSeek is double target && !Timeline.IsMouseCaptureWithin && Mouse.LeftButton == MouseButtonState.Released)
        {
            liveSeek = null;
            _ = SeekLive(target);
        }
        if (!onScreen && island?.IsVisible != true && !ambientOpen) { StepAmbient(now); return; }
        double seconds = Position(), duration = Duration();
        double level = scene.React && !scene.ReduceMotion && !preview ? output.ReadPeak() : 0;
        if (mode == Mode.Demo && IsPlaying() && !output.IsAvailable && scene.React && !scene.ReduceMotion)
            level = 0.15 + 0.50 * Math.Exp(-6 * (seconds % 0.625));
        lastEnergy = level;
        StepPulse(level, IsPlaying());
        StepStyle(seconds, elapsedFrame);
        StepAmbient(now);
        if (island?.IsVisible == true)
            island.Update(title, artist, seconds, duration, IsPlaying(), ShownArtwork, level, scene.ReduceMotion);
        UpdateEdges(level);
        if (Toast.Visibility == Visibility.Visible && now >= toastUntil) Toast.Visibility = Visibility.Collapsed;
        if (!onScreen) return;
        PresentBackdrop(level, IsPlaying(), now);
        if (nightfallActive) { RenderNightfall(seconds, IsPlaying(), now); return; }
        RenderStudio(now, IsPlaying());
        UpdateStage(seconds);
        if (duration > 0 && Math.Abs(Timeline.Maximum - duration) > 0.1) Timeline.Maximum = duration;
        if (!Timeline.IsMouseCaptureWithin && liveSeek is null && Math.Abs(Timeline.Value - seconds) > 0.03) UpdateTimeline(seconds);
        string elapsed = FormatTime(seconds), total = duration > 0 ? FormatTime(duration) : "";
        if (Elapsed.Text != elapsed) Elapsed.Text = elapsed;
        if (Total.Text != total) Total.Text = total;
        if (fullscreen && SettingsLayer.Visibility != Visibility.Visible && now - lastInput > 3.3) SetChrome(show: false);
    }

    private void UpdateTimeline(double seconds)
    {
        updatingTimeline = true;
        Timeline.Value = Math.Clamp(seconds, Timeline.Minimum, Timeline.Maximum);
        updatingTimeline = false;
    }

    private double Position()
    {
        if (mode == Mode.Live)
        {
            if (live is null || !live.HasTimeline) return 0;
            double delta = live.IsPlaying ? Math.Max(0, watch.Elapsed.TotalSeconds - liveObserved) * live.PlaybackRate : 0;
            return Math.Clamp(live.Position.TotalSeconds + delta, 0, live.Duration > TimeSpan.Zero ? live.Duration.TotalSeconds : double.MaxValue);
        }
        return mediaReady ? Math.Max(0, player.Position.TotalSeconds) : 0;
    }

    private double Duration() => mode switch
    {
        Mode.Live => Math.Max(0, live?.Duration.TotalSeconds ?? 0),
        Mode.Demo => nightfallDemo ? NightfallDemo.Length : DemoMusic.Length,
        _ => mediaReady && player.NaturalDuration.HasTimeSpan ? Math.Max(0, player.NaturalDuration.TimeSpan.TotalSeconds) : 0
    };

    private bool IsPlaying() => mode == Mode.Live ? live?.IsPlaying == true : playing;
    private static string FormatTime(double seconds)
    {
        long whole = (long)Math.Clamp(seconds, 0, 999_999);
        return whole >= 3600 ? $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}" : $"{whole / 60}:{whole % 60:00}";
    }

    private void UpdateTrackLabels()
    {
        if (!ready) return;
        TrackTitle.Text = title;
        string source = mode switch { Mode.Demo => "Demo", Mode.Local => "Local file", _ => live?.Source ?? "Windows media" };
        TrackArtist.Text = string.IsNullOrWhiteSpace(artist) ? source : artist + "  ·  " + source;
        TrackTitle.ToolTip = title;
        TrackArtist.ToolTip = TrackArtist.Text;
        LiveButton.IsCheckable = true;
        LiveButton.IsChecked = mode == Mode.Live;
        UpdateTransport();
    }

    private void UpdateTransport()
    {
        if (!ready) return;
        bool isPlaying = IsPlaying();
        PlayButton.Content = isPlaying ? "\uF8AE" : "\uF5B0";
        AutomationProperties.SetName(PlayButton, isPlaying ? "Pause" : "Play");
        bool seekable = CanSeek;
        Timeline.IsEnabled = seekable;
        Timeline.Opacity = mode == Mode.Live && live?.HasTimeline == true ? 0.82 : (seekable ? 1.0 : 0.45);
        BackButton.IsEnabled = CanStepBack;
        NextButton.IsEnabled = CanStepForward;
        bool skips = mode == Mode.Live;
        BackButton.Content = skips ? "\uF8AC" : "\uEB9E";
        NextButton.Content = skips ? "\uF8AD" : "\uEB9D";
        BackButton.ToolTip = skips ? "Previous track (P)" : "Back 10 seconds (Left Arrow)";
        NextButton.ToolTip = skips ? "Next track (N)" : "Forward 10 seconds (Right Arrow)";
        AutomationProperties.SetName(BackButton, skips ? "Previous track" : "Back ten seconds");
        AutomationProperties.SetName(NextButton, skips ? "Next track" : "Forward ten seconds");
        PlayButton.IsEnabled = mode != Mode.Live || live is not null;
        FindButton.IsEnabled = !loadingLookup && ((mode == Mode.Live && live is not null) || (mode == Mode.Local && !string.IsNullOrWhiteSpace(title)));
        EmptyFind.IsEnabled = FindButton.IsEnabled;
        FindButton.Header = loadingLookup ? "Looking up…" : "Find synced lyrics…";
        LrcButton.IsEnabled = mode != Mode.Live || live is not null;
        RemoveButton.IsEnabled = mode != Mode.Demo && lyrics.Cues.Count > 0;
        RefreshNightfallTransport();
    }

    private void UpdateStage(double seconds)
    {
        if (!ready) return;
        bool timed = HasTimedLyrics();
        LyricsHost.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        LyricsEmpty.Visibility = timed ? Visibility.Collapsed : Visibility.Visible;
        if (timed)
        {
            studioLyrics.CanSeek = CanSeek;
            studioLyrics.Update(lyrics, LyricTime(seconds), watch.Elapsed.TotalSeconds, scene.ReduceMotion);
            return;
        }
        bool waiting = mode == Mode.Live && live is null, untimed = mode == Mode.Live && live is { HasTimeline: false };
        string main = waiting ? "Nothing playing" : title;
        string note = waiting ? "Start a song in Spotify, your browser, or another media app."
            : untimed ? "This player doesn't share its position with Windows, so lyrics can't follow along."
            : resolving is not null || loadingLookup ? "Looking for lyrics…"
            : "No synced lyrics yet.";
        if (EmptyTitle.Text != main) EmptyTitle.Text = main;
        if (EmptyNote.Text != note) EmptyNote.Text = note;
        EmptyActions.Visibility = waiting || untimed ? Visibility.Collapsed : Visibility.Visible;
    }

    private void TimelineValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready || updatingTimeline || !CanSeek) return;
        if (Timeline.IsMouseCaptureWithin || Timeline.IsKeyboardFocusWithin || Mouse.LeftButton == MouseButtonState.Pressed)
            Seek(e.NewValue);
    }

    private bool CanSeek => Duration() > 0 && (mode == Mode.Live ? live?.CanSeek == true : mediaReady);
    private bool CanStepBack => mode == Mode.Live ? live?.CanSkipPrevious == true : CanSeek;
    private bool CanStepForward => mode == Mode.Live ? live?.CanSkipNext == true : CanSeek;

    // Another player's buttons change track; Afterglow's own playback steps ten seconds.
    private void StepBack() { if (mode == Mode.Live) _ = SkipLive(next: false); else Seek(Position() - 10); }
    private void StepForward() { if (mode == Mode.Live) _ = SkipLive(next: true); else Seek(Position() + 10); }

    private async Task SkipLive(bool next)
    {
        if (mode != Mode.Live || !(next ? CanStepForward : CanStepBack)) return;
        bool accepted = await (next ? windowsMedia.TrySkipNextAsync() : windowsMedia.TrySkipPreviousAsync());
        if (!accepted && !wasClosed) Notify("The player didn't change track.");
    }

    private async Task SeekLive(double seconds)
    {
        if (live is not { CanSeek: true } before) return;
        double observed = liveObserved;
        // Move the lyrics at once; the next reading from the player confirms or corrects this.
        live = before with { Position = TimeSpan.FromSeconds(seconds) };
        liveObserved = watch.Elapsed.TotalSeconds;
        seekHoldUntil = liveObserved + 4;
        var moved = live;
        if (await windowsMedia.TrySeekAsync(TimeSpan.FromSeconds(seconds)) || wasClosed) return;
        seekHoldUntil = 0;
        if (ReferenceEquals(live, moved)) { live = before; liveObserved = observed; }
        Notify("The player didn't accept that position.");
    }

    private void Seek(double seconds)
    {
        if (!CanSeek) return;
        seconds = Math.Clamp(seconds, 0, Duration());
        // A drag produces many values, so the other player only receives the last one.
        if (mode == Mode.Live) { liveSeek = seconds; return; }
        player.Position = TimeSpan.FromSeconds(seconds);
        UpdateTimeline(seconds);
        UpdateStage(seconds);
    }

    private async Task TogglePlay()
    {
        if (mode == Mode.Live)
        {
            if (live is null) return;
            try { if (!await windowsMedia.TryTogglePlayPauseAsync()) Notify("Use the original player to play or pause this track."); }
            catch { if (!wasClosed) Notify("Windows couldn't control this media session."); }
            return;
        }
        pinned = true;
        if (mediaPath is null && mode == Mode.Demo)
        {
            playing = !playing;
            UpdateTransport();
            return;
        }
        if (mediaPath is null) return;
        if (playing) player.Pause();
        else
        {
            double d = Duration();
            if (d > 0 && Position() >= d - 0.12) Seek(0);
            player.Play();
        }
        playing = !playing;
        UpdateTransport();
    }

    private void Notify(string text, double seconds = 3.7)
    {
        if (wasClosed) return;
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        toastUntil = watch.Elapsed.TotalSeconds + seconds;
    }

    private void OpenMedia(object sender, RoutedEventArgs e) => OpenMedia();
    private void OpenMedia()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open a local track",
            Filter = "Media files|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.wma;*.mp4;*.m4v|All files|*.*",
            CheckFileExists = true, Multiselect = false
        };
        if (dialog.ShowDialog(this) == true) SetLocal(dialog.FileName);
        Keyboard.Focus(RootGrid);
    }

    private void OpenLyrics(object sender, RoutedEventArgs e) => OpenLyrics();
    private void OpenLyrics()
    {
        var dialog = new OpenFileDialog { Title = "Load timed lyrics", Filter = "Timed lyrics (*.lrc)|*.lrc|All files|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) ImportLyrics(dialog.FileName);
        Keyboard.Focus(RootGrid);
    }

    private void ImportLyrics(string path)
    {
        if (mode == Mode.Live && live is null) { Notify("Start a track in Windows first."); return; }
        try
        {
            var parsed = Lyrics.Load(path);
            if (parsed.Cues.Count == 0 || !parsed.Cues.Any(cue => cue.Text.Length > 0))
            {
                Notify("No timed lyrics found. Use an .lrc with [mm:ss.xx] timestamps.", 5);
                return;
            }
            SetLyrics(parsed, automatic: false);
            RememberLyrics(File.ReadAllText(path));
            Notify("Loaded " + parsed.Cues.Count.ToString(CultureInfo.InvariantCulture) + " timed cues.");
        }
        catch (Exception ex) { Notify("Could not read lyrics: " + ex.Message, 6); }
    }

    private async void FindLyrics(object sender, RoutedEventArgs e)
    {
        if (loadingLookup || mode == Mode.Demo || (mode == Mode.Live && live is null)) return;
        string key = TrackKey();
        if (!scene.FindLyrics && MessageBox.Show(this, "Send this track's title, artist, and duration to the public LRCLIB service to look for synced lyrics?\n\nNo account is needed. Nothing is sent until you choose Yes.",
                "Find synced lyrics", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        string queryTitle = title, queryArtist = artist, queryAlbum = Album;
        if (key != TrackKey()) return;
        long revision = lyricRevision;
        loadingLookup = true;
        UpdateTransport();
        try
        {
            var raw = await LyricsLookup.FetchAsync(queryTitle, queryArtist, queryAlbum, TimeSpan.FromSeconds(Duration()), lifetime.Token);
            if (wasClosed || key != TrackKey() || revision != lyricRevision) return;
            if (string.IsNullOrWhiteSpace(raw)) { Notify("No synced lyrics found. You can load an .lrc file instead.", 5); return; }
            var parsed = Lyrics.Parse(raw);
            if (parsed.Cues.Count == 0 || !parsed.Cues.Any(cue => cue.Text.Length > 0))
            { Notify("Lyrics found, but no usable timings were available.", 5); return; }
            SetLyrics(parsed, automatic: false);
            RememberLyrics(raw);
            Notify("Synced lyrics found on LRCLIB.");
        }
        catch (OperationCanceledException) when (wasClosed) {}
        catch (Exception) { if (!wasClosed && key == TrackKey()) Notify("Couldn't reach LRCLIB. You can load a local .lrc instead.", 6); }
        finally
        {
            loadingLookup = false;
            if (!wasClosed) UpdateTransport();
        }
    }

    private static bool IsMedia(string s) => Path.GetExtension(s).ToLowerInvariant() is ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac" or ".wma" or ".mp4" or ".m4v";
    private static bool IsLrc(string s) => string.Equals(Path.GetExtension(s), ".lrc", StringComparison.OrdinalIgnoreCase);
    private void OnDrag(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Any(p => IsMedia(p) || IsLrc(p)) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        var track = paths.FirstOrDefault(IsMedia);
        var timing = paths.FirstOrDefault(IsLrc);
        if (track is not null) SetLocal(track);
        if (timing is not null) ImportLyrics(timing);
        Keyboard.Focus(RootGrid);
    }

    private void SettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        bool changedCoverTone = scene.CoverTone != (CoverToneToggle.IsChecked == true);
        scene.CoverTone = CoverToneToggle.IsChecked == true;
        if (changedCoverTone) ApplyPalette();
        scene.Intensity = BrightnessSlider.Value;
        scene.Volume = VolumeSlider.Value;
        scene.Sync = SyncSlider.Value;
        scene.React = ReactToggle.IsChecked == true;
        scene.Wallpaper = WallpaperToggle.IsChecked == true;
        scene.WhenAway = AwayToggle.IsChecked == true;
        if (scene.AutoStyle != (AutoStyleToggle.IsChecked == true))
        {
            scene.AutoStyle = !scene.AutoStyle;
            songStyle = null;
            ShowStyle();
        }
        scene.ReduceMotion = ReduceToggle.IsChecked == true;
        if (!scene.FindLyrics && AutoLyricsToggle.IsChecked == true) resolvedKey = null; // Look up the current track.
        scene.FindLyrics = AutoLyricsToggle.IsChecked == true;
        if (scene.MatchMusic != (MatchToggle.IsChecked == true))
        {
            scene.MatchMusic = !scene.MatchMusic;
            if (!scene.MatchMusic) StopListening();
            lyrics = Lyrics.From(plainLyrics.Cues); // Start again from the published timing.
        }
        player.Volume = scene.Volume;
        UpdateSettingsLabels();
        UpdateEdgePlacement();
    }

    private void UpdateSettingsLabels()
    {
        BrightnessValue.Text = scene.Intensity.ToString("P0", CultureInfo.InvariantCulture).Replace(" ", "");
        VolumeValue.Text = scene.Volume.ToString("P0", CultureInfo.InvariantCulture).Replace(" ", "");
        SyncValue.Text = scene.Sync.ToString("+0.00;−0.00;0.00", CultureInfo.InvariantCulture) + " s";
        AudioNote.Text = "Follows the drums and melody in the player's own sound, on this PC. Never your microphone.";
    }

    private void ApplyPalette()
    {
        var accent = new SolidColorBrush(SceneAccent);
        accent.Freeze();
        Resources["Accent"] = accent;
        Button[] buttons = [Palette0, Palette1, Palette2, Palette3];
        for (int i = 0; i < buttons.Length; i++)
        {
            bool selected = i == scene.Palette && !(scene.CoverTone && TrackPalette is not null);
            if (buttons[i].Background is not ImageBrush) buttons[i].Background = new ImageBrush(Glow.Art(i)) { Stretch = Stretch.UniformToFill };
            buttons[i].BorderBrush = selected ? Brushes.White : Brushes.Transparent;
            buttons[i].ToolTip = Glow.Palettes[i].Name;
            AutomationProperties.SetName(buttons[i], Glow.Palettes[i].Name + (selected ? ", selected" : ""));
        }
        UpdateTrackLabels();
    }

    private void PaletteClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string index } && int.TryParse(index, out var i))
        {
            scene.Palette = Math.Clamp(i, 0, 3);
            if (scene.CoverTone && TrackPalette is not null) CoverToneToggle.IsChecked = false;
            ApplyPalette();
        }
    }
    private void SelectLive(object sender, RoutedEventArgs e) { SetLive(userChoice: true); Keyboard.Focus(RootGrid); }
    private async void PlayClick(object sender, RoutedEventArgs e) { Keyboard.Focus(RootGrid); await TogglePlay(); }
    private void BackClick(object sender, RoutedEventArgs e) { StepBack(); Keyboard.Focus(RootGrid); }
    private void NextClick(object sender, RoutedEventArgs e) { StepForward(); Keyboard.Focus(RootGrid); }
    private async void DemoClick(object sender, RoutedEventArgs e) { ToggleSettings(false); await ActivateDemo(start: true, userChoice: true); }
    private void FullScreenClick(object sender, RoutedEventArgs e) { ToggleFullscreen(); Keyboard.Focus(RootGrid); }
    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void MonitorClick(object sender, RoutedEventArgs e) => NextDisplay();
    private void ToggleSettingsClick(object sender, RoutedEventArgs e) => ToggleSettings(SettingsLayer.Visibility != Visibility.Visible);
    private void DismissSettingsClick(object sender, MouseButtonEventArgs e) => ToggleSettings(false);

    private void ToggleSettings(bool show)
    {
        SettingsLayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TopChrome.IsEnabled = BottomChrome.IsEnabled = !show;
        if (show) Keyboard.Focus(CloseScene);
        else Keyboard.Focus(RootGrid);
        SetChrome(true);
    }

    private void TitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (fullscreen) return;
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else try { DragMove(); } catch (InvalidOperationException) {}
    }

    private void PointerMoved(object sender, MouseEventArgs e) => ShowPointer();
    private void ShowPointer() { lastInput = watch.Elapsed.TotalSeconds; if (pointerHidden) SetChrome(true); }
    private void SetChrome(bool show)
    {
        if (show == !pointerHidden) return;
        pointerHidden = !show;
        TopChrome.Opacity = BottomChrome.Opacity = show ? 1 : 0;
        TopChrome.IsHitTestVisible = BottomChrome.IsHitTestVisible = show;
        Cursor = show ? null : Cursors.None;
    }

    private async void Keys(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        ShowPointer();
        if (e.Key == Key.Escape)
        {
            if (SettingsLayer.Visibility == Visibility.Visible) ToggleSettings(false);
            else if (fullscreen) ToggleFullscreen();
            else return;
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (e.Key == Key.O) { OpenMedia(); e.Handled = true; }
            if (e.Key == Key.L && LrcButton.IsEnabled) { OpenLyrics(); e.Handled = true; }
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; return; }
        if (e.Key == Key.OemOpenBrackets) { NudgeLyrics(-.1); e.Handled = true; return; }
        if (e.Key == Key.OemCloseBrackets) { NudgeLyrics(.1); e.Handled = true; return; }
        if (e.Key is Key.N or Key.P && mode == Mode.Live) { e.Handled = true; await SkipLive(next: e.Key == Key.N); return; }
        if (e.Key == Key.M) { NextDisplay(); e.Handled = true; return; }
        if (e.Key == Key.S) { ToggleSettings(SettingsLayer.Visibility != Visibility.Visible); e.Handled = true; return; }
        if (e.Key == Key.I) { EnterIsland(); e.Handled = true; return; }
        if (e.Key == Key.V && SettingsLayer.Visibility != Visibility.Visible) { ApplyNightfall(!nightfallActive); e.Handled = true; return; }
        if (e.Key == Key.C && nightfallActive && Keyboard.Modifiers == ModifierKeys.None && SettingsLayer.Visibility != Visibility.Visible) { NextStyle(); e.Handled = true; return; }
        if (e.Key == Key.F && nightfallActive && Keyboard.Modifiers == ModifierKeys.None && SettingsLayer.Visibility != Visibility.Visible) { KeepStyle(null, null); e.Handled = true; return; }
        if (e.Key == Key.T && SettingsLayer.Visibility != Visibility.Visible) { if (nightfallActive) ApplyNightfall(false); ApplyView(true); e.Handled = true; return; }
        if (e.Key == Key.L && SettingsLayer.Visibility != Visibility.Visible) { if (nightfallActive) ApplyNightfall(false); ApplyView(false); e.Handled = true; return; }
        if (SettingsLayer.Visibility == Visibility.Visible || e.OriginalSource is Button or Slider or CheckBox) return;
        switch (e.Key)
        {
            case Key.Space: e.Handled = true; await TogglePlay(); break;
            case Key.Left: e.Handled = true; Seek(Position() - 10); break;
            case Key.Right: e.Handled = true; Seek(Position() + 10); break;
        }
    }

    private void ToggleFullscreen()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (!fullscreen)
        {
            previousState = WindowState;
            windowed = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            var monitor = Forms.Screen.FromHandle(handle);
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            fullscreen = true;
            MinButton.Visibility = NightfallMin.Visibility = Visibility.Collapsed;
            SetPhysicalBounds(handle, monitor.Bounds);
            Notify("Press Esc to leave fullscreen.", 3);
        }
        else
        {
            fullscreen = false;
            Cursor = null;
            ResizeMode = ResizeMode.CanResize;
            if (windowed.Width > 0 && !double.IsNaN(windowed.Left))
            {
                Left = windowed.Left; Top = windowed.Top; Width = windowed.Width; Height = windowed.Height;
            }
            WindowState = previousState == WindowState.Minimized ? WindowState.Normal : previousState;
            MinButton.Visibility = NightfallMin.Visibility = Visibility.Visible;
        }
        SetChrome(true);
        lastInput = watch.Elapsed.TotalSeconds;
        UpdateEdgePlacement();
    }

    private static void SetPhysicalBounds(IntPtr handle, System.Drawing.Rectangle bounds) =>
        SetWindowPos(handle, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0010 | 0x0004);

    private void NextDisplay()
    {
        var screens = Forms.Screen.AllScreens;
        if (screens.Length < 2) { Notify("Only one connected display was found."); return; }
        var handle = new WindowInteropHelper(this).Handle;
        string current = Forms.Screen.FromHandle(handle).DeviceName;
        var target = screens[(Array.FindIndex(screens, x => x.DeviceName == current) + 1) % screens.Length];
        if (fullscreen) SetPhysicalBounds(handle, target.Bounds);
        else
        {
            WindowState = WindowState.Normal;
            var a = target.WorkingArea;
            int width = Math.Min(a.Width, 1110), height = Math.Min(a.Height, 710);
            SetPhysicalBounds(handle, new System.Drawing.Rectangle(a.Left + (a.Width - width) / 2, a.Top + (a.Height - height) / 2, width, height));
        }
        UpdateEdgePlacement();
        Notify("Moved to the next display.");
    }

    /// <summary>Stops the display from sleeping during fullscreen playback.</summary>
    private void KeepAwake(bool keep)
    {
        if (keepingAwake == keep) return;
        keepingAwake = keep;
        // ES_CONTINUOUS, with ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED while listening.
        _ = SetThreadExecutionState(keep ? 0x80000003 : 0x80000000);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint state);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    internal async Task CheckPlayback()
    {
        // The actual WPF playback path, tested at silent volume.
        for (int i = 0; i < 110 && !mediaReady; i++) await Task.Delay(45);
        if (!mediaReady) throw new InvalidOperationException("Demo file did not open: " + (playbackError ?? "no MediaOpened event."));
        player.Volume = 0;
        await TogglePlay();
        await Task.Delay(500);
        if (Position() < 0.1 || !IsPlaying()) throw new InvalidOperationException("Playback did not advance.");
        Seek(15.25);
        await Task.Delay(180);
        if (Math.Abs(Position() - 15.25) > 1.3) throw new InvalidOperationException("Timeline seek did not take effect.");
        if (studioLyrics.ActiveText != "Every one a different view") throw new InvalidOperationException("Lyrics did not synchronize after seeking.");
        await TogglePlay();
        if (IsPlaying()) throw new InvalidOperationException("Playback did not pause.");
        Seek(17.1);
        if (studioLyrics.ActiveWord != "different")
            throw new InvalidOperationException("Word-level highlighting did not follow the measured timing.");
        #if EDGE_SUPPORT
        var testEdges = new EdgeOverlay();
        testEdges.SetVisible(true, this);
        testEdges.Update(Colors.Transparent, Colors.Transparent, 0, 0, true);
        if (!testEdges.IsVisible) throw new InvalidOperationException("Desktop edge lighting did not open.");
        testEdges.SetVisible(false, this);
        if (testEdges.IsVisible) throw new InvalidOperationException("Desktop edge lighting did not close.");
        testEdges.Dispose();
        EdgeToggle.IsChecked = true; // The real switch, while frames are being drawn.
        await System.Threading.Tasks.Task.Delay(400);
        if (!edges.IsVisible) throw new InvalidOperationException("Desktop edge switch did not work.");
        EdgeToggle.IsChecked = false;
        #endif
        scene.Palette = 2;
        ApplyPalette();
        if (((SolidColorBrush)FindResource("Accent")).Color != Glow.Palettes[2].Key)
            throw new InvalidOperationException("Palette selection did not update shared accent.");
        scene.Palette = 0;
        ApplyPalette();
        Seek(0);
    }

#if EDGE_SUPPORT
    private readonly EdgeOverlay edges = new();
#endif
    private void UpdateEdgePlacement()
    {
#if EDGE_SUPPORT
        if (IsLoaded) edges.SetVisible(EdgeToggle.IsChecked == true && IsVisible && WindowState != WindowState.Minimized, this);
#endif
    }
    private void UpdateEdges(double peak)
    {
#if EDGE_SUPPORT
        if (edges.IsVisible)
        {
            var pal = SceneColors;
            edges.Update(pal.A, pal.C, scene.Intensity, peak, scene.ReduceMotion);
        }
#endif
    }
    private void DisposeEdges()
    {
#if EDGE_SUPPORT
        edges.Dispose();
#endif
    }
}