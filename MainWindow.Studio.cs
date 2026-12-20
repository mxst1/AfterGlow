using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Afterglow;

public partial class MainWindow
{
    private readonly VinylDeck deck = new();
    private readonly CoverView coverView = new();
    private readonly LyricFlow studioLyrics = new(immersive: false);
    private static readonly Brush SelectedTab = Sleeve.Ink(255, 255, 255, 46);
    private MiniIsland? island;
    private bool collapsedToIsland;
    private bool turntableView;
    private bool compactStudio;
    private BitmapSource? coverArt;
    private ArtworkPalette? coverPalette;
    private long coverRevision;
    private double lastEnergy;
    private bool ShowsDemoCover => coverArt is null && mode == Mode.Demo && nightfallDemo;
    private BitmapSource? TrackArtwork => coverArt ?? (ShowsDemoCover ? NightfallStage.DemoArtwork : null);
    private ArtworkPalette? TrackPalette => ShowsDemoCover ? NightfallStage.DemoArtworkPalette : coverPalette;
    // A track without a cover gets the mood's abstract art, never the previous track's cover.
    private BitmapSource ShownArtwork => TrackArtwork ?? Glow.Art(scene.Palette);
    private BitmapSource BackdropArtwork => scene.CoverTone && TrackArtwork is BitmapSource art ? art : Glow.Art(scene.Palette);
    private int AmbientPalette => scene.CoverTone && TrackPalette is ArtworkPalette colors ? NearestMood(colors.Accent) : scene.Palette;
    private Color SceneAccent => scene.CoverTone && TrackPalette is ArtworkPalette colors ? LiftCoverAccent(colors.Accent) : Glow.Palettes[scene.Palette].Key;
    private GlowPalette SceneColors => Glow.Palettes[AmbientPalette];

    private void InitializeStudio()
    {
        DeckHost.Child = deck;
        CoverHost.Child = coverView;
        LyricsHost.Child = studioLyrics;
        studioLyrics.SeekRequested += at => Seek(at - scene.Sync + shift + .01);
        SizeChanged += (_, _) => ChangeStudioSpacing();
        CoverToneToggle.IsChecked = scene.CoverTone;
        ApplyView(turntable: false);
    }

    private static Color LiftCoverAccent(Color accent)
    {
        // Keep vivid cover artwork while lifting lyric/label ink when the source color is too dark.
        static double Linear(byte c)
        {
            double v = c / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        static double Relative(Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        double room = Relative(Color.FromRgb(48, 35, 45));
        Color ink = accent;
        for (double mix = .09; (Relative(ink) + .05) / (room + .05) < 4.78 && mix <= 0.72; mix += .09)
            ink = Color.FromRgb((byte)Math.Round(accent.R + (252 - accent.R) * mix),
                                (byte)Math.Round(accent.G + (246 - accent.G) * mix),
                                (byte)Math.Round(accent.B + (249 - accent.B) * mix));
        return ink;
    }

    private static int NearestMood(Color accent)
    {
        int bestAt = 0;
        int best = int.MaxValue;
        for (int i = 0; i < Glow.Palettes.Length; i++)
        {
            var color = Glow.Palettes[i].Key;
            int dr = accent.R - color.R, dg = accent.G - color.G, db = accent.B - color.B;
            int distance = dr * dr + dg * dg + db * db;
            if (distance < best) { best = distance; bestAt = i; }
        }
        return bestAt;
    }

    private void ApplyView(bool turntable)
    {
        turntableView = turntable;
        LyricsView.Visibility = turntable ? Visibility.Collapsed : Visibility.Visible;
        DeckHost.Visibility = turntable ? Visibility.Visible : Visibility.Collapsed;
        LyricsViewButton.Background = turntable ? Brushes.Transparent : SelectedTab;
        TurntableViewButton.Background = turntable ? SelectedTab : Brushes.Transparent;
        AutomationProperties.SetName(LyricsViewButton, turntable ? "Lyrics view" : "Lyrics view, selected");
        AutomationProperties.SetName(TurntableViewButton, turntable ? "Turntable view, selected" : "Turntable view");
    }

    private void ChangeStudioSpacing()
    {
        bool tight = ActualWidth < 880;
        if (compactStudio == tight) return;
        compactStudio = tight;
        Studio.Margin = new Thickness(tight ? 22 : 36, 0, tight ? 22 : 36, 0);
        LyricsHost.Margin = LyricsEmpty.Margin = new Thickness(tight ? 28 : 64, 0, 0, 0);
    }

    private void LyricsViewClick(object sender, RoutedEventArgs e) { ApplyView(false); Keyboard.Focus(RootGrid); }
    private void TurntableViewClick(object sender, RoutedEventArgs e) { ApplyView(true); Keyboard.Focus(RootGrid); }

    private void OpenButtonMenu(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is ContextMenu menu)
        {
            menu.PlacementTarget = button;
            menu.Placement = nightfallActive ? PlacementMode.Bottom : PlacementMode.Top;
            menu.IsOpen = true;
        }
    }

    private void RenderStudio(double now, bool isPlaying)
    {
        if (turntableView) deck.SetFrame(now, isPlaying, scene.ReduceMotion, ShownArtwork);
        else coverView.SetFrame(now, isPlaying, scene.ReduceMotion, ShownArtwork);
    }

    private void MiniClick(object sender, RoutedEventArgs e) => EnterIsland();
    private void EnterIsland()
    {
        if (wasClosed) return;
        island ??= new MiniIsland(this,
            () => _ = TogglePlay(),
            RestoreFromIsland,
            () => { if (!wasClosed && collapsedToIsland) RestoreFromIsland(); });
        island.Open();
        island.Update(title, artist, Position(), Duration(), IsPlaying(), ShownArtwork, lastEnergy, scene.ReduceMotion);
        if (!island.IsVisible) { Notify("Couldn't open the mini player."); return; }
        collapsedToIsland = true;
        Hide();
        UpdateEdgePlacement();
    }

    private void RestoreFromIsland()
    {
        if (wasClosed) return;
        collapsedToIsland = false;
        if (island?.IsVisible == true) island.Hide();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!preview) Activate();
        Keyboard.Focus(RootGrid);
        UpdateEdgePlacement();
    }

    private void EndStudio()
    {
        collapsedToIsland = false;
        island?.Dispose();
        island = null;
    }

    private void ClearCover()
    {
        coverRevision++;
        coverArt = null;
        coverPalette = null;
        ApplyPalette();
    }

    private async Task LoadTrackArt(string path)
    {
        long revision = coverRevision;
        try
        {
            var cover = await Task.Run(() =>
            {
                var image = Artwork.FindForTrack(path);
                return (image, Artwork.Extract(image));
            });
            if (wasClosed || revision != coverRevision || mode != Mode.Local || !string.Equals(path, mediaPath, StringComparison.OrdinalIgnoreCase)) return;
            SetCover(cover.image, cover.Item2);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { }
    }

    private void SetCover(BitmapSource? bitmap, ArtworkPalette? palette)
    {
        coverArt = bitmap;
        coverPalette = palette;
        ApplyPalette();
    }

    private async void ChooseArtworkClick(object sender, RoutedEventArgs e)
    {
        if (mode == Mode.Live && live is null) { Notify("Start a track before choosing its cover."); return; }
        string key = TrackKey();
        var picker = new OpenFileDialog
        {
            Title = "Choose this track's cover",
            Filter = "Cover image|*.png;*.jpg;*.jpeg",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true || key != TrackKey()) return;
        long revision = ++coverRevision;
        try
        {
            var cover = await Task.Run(() =>
            {
                var image = Artwork.LoadFile(picker.FileName);
                return (image, Artwork.Extract(image));
            });
            if (wasClosed || key != TrackKey() || revision != coverRevision) return;
            if (cover.image is null) { Notify("Couldn't use that image. Try a PNG or JPEG."); return; }
            SetCover(cover.image, cover.Item2);
            Notify("Cover set for this track.");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        { if (!wasClosed) Notify("Couldn't open that cover image."); }
        if (!wasClosed) Keyboard.Focus(RootGrid);
    }

    private void ResetArtworkClick(object sender, RoutedEventArgs e)
    {
        ClearCover();
        if (mode == Mode.Local && mediaPath is not null) _ = LoadTrackArt(mediaPath);
        Keyboard.Focus(RootGrid);
    }

    internal void CheckStudio()
    {
        ApplyView(true);
        if (LyricsView.Visibility != Visibility.Collapsed || DeckHost.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Turntable view failed.");

        ApplyView(false);
        if (LyricsView.Visibility != Visibility.Visible || DeckHost.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Lyric view failed.");

        // Real island opens invisibly so the unattended test doesn't interrupt the desktop.
        island = new MiniIsland(this, () => _ = TogglePlay(), RestoreFromIsland, () => { }) { Opacity = 0 };
        EnterIsland();
        if (IsVisible || !island.IsVisible || !collapsedToIsland)
            throw new InvalidOperationException("Mini did not collapse and stay open.");
        RestoreFromIsland();
        if (!IsVisible || island.IsVisible || collapsedToIsland)
            throw new InvalidOperationException("Mini did not restore the visible studio.");
    }

    internal void PreviewStudio(string mode, double seconds)
    {
        ApplyNightfall(false, persist: false);
        ApplyView(mode == "turntable");
        if (mode == "scene") ToggleSettings(true);
        if (mode == "blue") { scene.Palette = 2; CoverToneToggle.IsChecked = false; ApplyPalette(); }
        if (mode == "empty") lyrics = Lyrics.Empty;
        UpdateTrackLabels();
        UpdateLayout();
        double now = watch.Elapsed.TotalSeconds;
        PresentBackdrop(0, false, now);
        nightfallStage.Pose(seconds * 3, .3);
        RenderStudio(now, true);
        deck.Pose(1, 18);
        studioLyrics.Settle();
        UpdateStage(seconds);
        Timeline.Maximum = Duration();
        UpdateTimeline(seconds);
        Elapsed.Text = FormatTime(seconds);
        Total.Text = FormatTime(Duration());
    }
}
