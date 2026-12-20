using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Afterglow;

public partial class MainWindow
{
    private readonly NightfallStage nightfallStage = new();
    private readonly NightfallIntro nightfallIntro = new();
    private readonly LyricFlow nightfallWords = new(immersive: true);
    private readonly WordScene nightfallScene = new();
    private bool nightfallActive;
    private bool nightfallDemo;
    private Task<string>? nightfallDemoTask;
    private double nightfallLastMotion;
    private double nightfallLastPosition;
    private double nightfallIntroAmount = 1;
    private bool nightfallChrome = true;
    private Lyrics? nightfallLyricProbe;
    private bool nightfallCueExists;

    private bool HasTimedLyrics()
    {
        if (!ReferenceEquals(lyrics, nightfallLyricProbe))
        {
            nightfallLyricProbe = lyrics;
            nightfallCueExists = lyrics.Cues.Any(c => !string.IsNullOrWhiteSpace(c.Text));
        }
        return nightfallCueExists && (mode != Mode.Live || live?.HasTimeline == true);
    }

    private void InitializeNightfall()
    {
        BackdropHost.Child = nightfallStage;
        NightfallHost.Children.Add(nightfallScene); // Behind the clock and song name, so those stay readable.
        NightfallHost.Children.Add(nightfallIntro);
        NightfallHost.Children.Add(nightfallWords);
        ShowStyle();
        NightfallHost.SizeChanged += (_, e) =>
        {
            double side = Math.Max(26, e.NewSize.Width * .045), unit = Math.Clamp(e.NewSize.Height / 760, .68, 1.7);
            nightfallWords.Margin = new Thickness(side, 24 * unit, side, side * .82 + 70 * unit);
        };
        nightfallIntro.PlayPauseRequested += () => _ = TogglePlay();
        nightfallIntro.PreviousRequested += () => StepBack();
        nightfallIntro.NextRequested += () => StepForward();
        nightfallIntro.SeekRequested += Seek;
    }

    private void ApplyNightfall(bool enabled, bool persist = true)
    {
        nightfallActive = enabled;
        if (persist) scene.Nightfall = enabled;
        NightfallLayer.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        Studio.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        lastInput = watch.Elapsed.TotalSeconds;
        nightfallLastMotion = lastInput;
        if (enabled)
        {
            nightfallIntroAmount = IsPlaying() && HasTimedLyrics() ? 0 : 1;
            SetNightfallChrome(true);
            if (ready) RenderNightfall(Position(), IsPlaying(), watch.Elapsed.TotalSeconds);
        }
        SetChrome(true);
        if (ready && IsActive) Keyboard.Focus(RootGrid);
    }

    private void NextStyle()
    {
        NightfallStyle[] order = [NightfallStyle.Rush, NightfallStyle.Constellation, NightfallStyle.Neon, NightfallStyle.Orbit, NightfallStyle.Embers, NightfallStyle.Rain, NightfallStyle.Skyline, NightfallStyle.Lines];
        var next = order[(Array.IndexOf(order, WantedStyle(Position())) + 1) % order.Length];
        SetStyle(next);
        if (!scene.ReduceMotion) Notify(next.ToString(), 1.2);
    }

    private void StyleClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse(tag, out NightfallStyle style)) SetStyle(style);
    }

    private void ShowStyle()
    {
        foreach (var (button, item, style) in new[]
        {
            (StyleRush, NightfallRush, NightfallStyle.Rush), (StyleConstellation, NightfallConstellation, NightfallStyle.Constellation),
            (StyleNeon, NightfallNeon, NightfallStyle.Neon), (StyleOrbit, NightfallOrbit, NightfallStyle.Orbit),
            (StyleEmbers, NightfallEmbers, NightfallStyle.Embers), (StyleRain, NightfallRain, NightfallStyle.Rain),
            (StyleSkyline, NightfallSkyline, NightfallStyle.Skyline), (StyleLines, NightfallLines, NightfallStyle.Lines)
        })
            button.IsChecked = item.IsChecked = WantedStyle(Position()) == style;
        NightfallKeep.IsChecked = mode != Mode.Demo && scene.SongStyles.ContainsKey(SongKey(title, artist));
        if (AutoStyleToggle.IsChecked != scene.AutoStyle) AutoStyleToggle.IsChecked = scene.AutoStyle;
    }

    private void NightfallViewClick(object sender, RoutedEventArgs e) => ApplyNightfall(true);
    private void StudioViewClick(object sender, RoutedEventArgs e) => ApplyNightfall(false);

    private async void NightfallClick(object sender, MouseButtonEventArgs e)
    {
        if (!nightfallActive || SettingsLayer.Visibility == Visibility.Visible || e.Handled) return;
        // A bare scene click plays or pauses; the intro capsule owns its own buttons.
        if (ReferenceEquals(e.OriginalSource, NightfallHost))
        {
            e.Handled = true;
            Keyboard.Focus(RootGrid);
            await TogglePlay();
        }
    }

    private async void NightfallDemoClick(object sender, RoutedEventArgs e)
    {
        ToggleSettings(false);
        ApplyNightfall(true);
        await ActivateDemo(start: true, userChoice: true, useNightfall: true);
    }

    private void SetNightfallChrome(bool show)
    {
        if (nightfallChrome != show)
        {
            nightfallChrome = show;
            NightfallTopChrome.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        NightfallTopChrome.IsHitTestVisible = show;
        if (nightfallActive) Cursor = !show && fullscreen ? Cursors.None : null;
    }

    private void PresentBackdrop(double level, bool playingNow, double now)
    {
        bool words = nightfallActive && nightfallIntroAmount < .5;
        nightfallStage.SetLook(words && ShownStyle == NightfallStyle.Rush ? 1 : 0, words && ShownStyle is not (NightfallStyle.Rush or NightfallStyle.Lines) ? 1 : 0, !nightfallActive ? 0 : words && ShownStyle == NightfallStyle.Skyline ? 0 : words && ShownStyle == NightfallStyle.Rain ? .45 : 1);
        nightfallStage.Impact = words && playingNow ? Math.Max(nightfallScene.Impact, pulse.Kick * .6) : 0;
        nightfallStage.SetArtwork(BackdropArtwork, SceneAccent, immediate: scene.ReduceMotion);
        nightfallStage.SetFrame(now, scene.React ? level : 0, playingNow, scene.ReduceMotion, scene.Intensity);
    }

    private void RenderNightfall(double seconds, bool playingNow, double now)
    {
        nightfallLastPosition = seconds;
        double elapsed = Math.Clamp(now - nightfallLastMotion, 0, 0.10);
        nightfallLastMotion = now;
        // Without lyrics the scene plays to the music. Lines has nothing to show then, so the cover and transport stay.
        bool lyricScene = playingNow && (HasTimedLyrics() || ShownStyle != NightfallStyle.Lines);
        if (scene.ReduceMotion) nightfallIntroAmount = lyricScene ? 0 : 1;
        else nightfallIntroAmount = Math.Clamp(nightfallIntroAmount + elapsed * (lyricScene ? -2.3 : 2.6), 0, 1);

        PresentNightfall(seconds, playingNow, now, nightfallIntroAmount, DateTime.Now);
        bool openMenu = SettingsLayer.Visibility == Visibility.Visible || NightfallSourceMenu.IsOpen
            || NightfallLyricsMenu.IsOpen || NightfallTopChrome.IsKeyboardFocusWithin;
        SetNightfallChrome(openMenu || now - lastInput < (fullscreen ? 1.8 : 2.4));
        // While a song without words plays, say whether they are on the way.
        string finding = playingNow && !HasTimedLyrics() ? LyricStatus(now) : "";
        NightfallHelp.Visibility = (!playingNow || finding.Length > 0) && SettingsLayer.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        string tip = finding.Length > 0 ? finding : mode == Mode.Live && live is null ? "Start a song in any player" : "Space to play  ·  F11 for fullscreen";
        if (NightfallHelp.Text != tip) NightfallHelp.Text = tip;
    }

    private void PresentNightfall(double seconds, bool playingNow, double now, double introAmount, DateTime clock)
    {
        nightfallIntro.ClockStays = ShownStyle != NightfallStyle.Lines;
        nightfallIntro.Update(ShownArtwork, title, artist, seconds, Duration(), playingNow, introAmount,
            mode != Mode.Live || live is not null, CanSeek, mode == Mode.Live, CanStepBack, CanStepForward, clock);
        bool hasWords = HasTimedLyrics();
        bool lines = ShownStyle == NightfallStyle.Lines;
        double wordsOpacity = !hasWords && lines || introAmount > 0.52 ? 0 : Math.Clamp(1 - introAmount * 1.85, 0, 1) * styleFade;
        nightfallWords.Opacity = lines ? wordsOpacity : 0;
        nightfallScene.Opacity = lines ? 0 : wordsOpacity;
        nightfallScene.Pulse = pulse;
        nightfallScene.Cover = nightfallStage.SourceArtwork;
        if (wordsOpacity > 0 && !lines) nightfallScene.Update(hasWords ? lyrics : Lyrics.Empty, hasWords ? LyricTime(seconds) : now, ShownStyle, SceneAccent, nightfallStage.Energy);
        if (wordsOpacity > 0 && lines) nightfallWords.Update(lyrics, LyricTime(seconds), now, scene.ReduceMotion);
    }

    private void RefreshNightfallTransport()
    {
        NightfallWindowsAudio.IsCheckable = true;
        NightfallWindowsAudio.IsChecked = mode == Mode.Live;
        NightfallFind.IsEnabled = FindButton.IsEnabled;
        NightfallFind.Header = loadingLookup ? "Looking up…" : "Find synced lyrics…";
        NightfallLrc.IsEnabled = LrcButton.IsEnabled;
        NightfallRemove.IsEnabled = RemoveButton.IsEnabled;
    }

    internal void ChooseStyle(NightfallStyle style, bool instrumental = false)
    {
        if (instrumental) lyrics = Lyrics.Empty;
        SetStyle(style);
    }

    internal void PreviewNightfall(double seconds, bool intro)
    {
        ApplyNightfall(true, persist: false);
        SetNightfallChrome(false);
        NightfallHelp.Visibility = Visibility.Collapsed;
        DateTime clock = new(2026, 12, 19, 23, 47, 0, DateTimeKind.Local);
        UpdateLayout();
        double now = watch.Elapsed.TotalSeconds;
        nightfallIntroAmount = intro ? 1 : 0;
        PresentBackdrop(0, false, now);
        nightfallStage.Pose(seconds * 3, intro ? 0 : .38);
        pulse.Pose(seconds);
        styleFade = 1;
        nightfallWords.Settle();
        PresentNightfall(seconds, !intro, now, intro ? 1 : 0, clock);
        nightfallStage.Impact = intro ? 0 : nightfallScene.Impact;
    }

    internal async Task CheckNightfallPlayback()
    {
        if (!nightfallActive || NightfallLayer.Visibility != Visibility.Visible || Studio.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Nightfall is not the fresh default.");
        ToggleSettings(true);
        UpdateLayout();
        if (SettingsScroll.ActualHeight < 80) throw new InvalidOperationException("Scene settings collapsed in Nightfall.");
        ToggleSettings(false);
        for (int i = 0; i < 125 && !mediaReady; i++) await Task.Delay(48);
        if (!mediaReady || !nightfallDemo) throw new InvalidOperationException("Nightfall audio did not open: " + playbackError);
        if (Math.Abs(Duration() - NightfallDemo.Length) > 0.1 || lyrics.Cues.Count < 4
            || !lyrics.Cues.Any(c => c.Words?.Length >= 2)) throw new InvalidOperationException("Original Nightfall audio/word demo is incomplete.");

        PresentBackdrop(0, false, watch.Elapsed.TotalSeconds);
        PresentNightfall(0, false, watch.Elapsed.TotalSeconds, 1, DateTime.Now);
        if (!nightfallStage.HasBlurredArtwork || !ReferenceEquals(nightfallStage.SourceArtwork, NightfallStage.DemoArtwork)
            || !ReferenceEquals(nightfallIntro.SourceArtwork, nightfallStage.SourceArtwork))
            throw new InvalidOperationException("Nightfall demo cover and backdrop don't share the same original image.");

        player.Volume = 0;
        await TogglePlay();
        await Task.Delay(535);
        if (!IsPlaying() || Position() < .1 || nightfallIntroAmount > 0.15)
            throw new InvalidOperationException("Nightfall playback did not clear the capsule.");
        Seek(8.25);
        await Task.Delay(160);
        if (Math.Abs(nightfallLastPosition - 8.25) > 1.1 || Math.Max(nightfallWords.Opacity, nightfallScene.Opacity) < .89)
            throw new InvalidOperationException("Nightfall renderer did not follow the seek.");
        foreach (var style in Enum.GetValues<NightfallStyle>())
        {
            SetStyle(style);
            await Task.Delay(450);
            bool lines = style == NightfallStyle.Lines;
            if (!scene.ReduceMotion && (nightfallWords.Opacity > .5 != lines || nightfallScene.Opacity > .5 == lines))
                throw new InvalidOperationException("Nightfall did not switch to the " + style + " style.");
        }
        SetStyle(NightfallStyle.Rush);
        if (nightfallScene.WordCount < 40) throw new InvalidOperationException("The demo's words did not reach the word scene.");
        await TogglePlay();
        await Task.Delay(410);
        if (IsPlaying() || nightfallIntroAmount < .91) throw new InvalidOperationException("Pausing did not restore Nightfall transport.");
        ApplyNightfall(false, persist: false);
        if (Studio.Visibility != Visibility.Visible || NightfallLayer.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Studio switch failed.");
        await ActivateDemo(start: false, userChoice: false, useNightfall: false);
    }
}