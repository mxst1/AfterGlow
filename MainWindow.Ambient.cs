using System;
using System.Windows.Interop;

namespace Afterglow;

public partial class MainWindow
{
    private const double AwayAfter = 180; // Seconds without the mouse or keyboard.
    private readonly MusicPulse pulse = new();
    private AmbientWindow? wallpaper, away;
    private double ambientCheckAt, wallpaperDrawn, awaySince, pulseStep;
    private bool arrangingAmbient, screenTaken, desktopCovered;

    private bool ambientOpen => wallpaper is not null || away is not null;

    /// <summary>Keeps the player's sound coming while anything on screen can use it.</summary>
    private void StepPulse(double level, bool playingNow)
    {
        double clock = PlayerSound.Clock;
        bool wanted = !preview && playingNow && scene.React && !scene.ReduceMotion && (nightfallActive || ambientOpen) && (mode != Mode.Live || live is not null);
        if (wanted)
        {
            quietSince = 0;
            bool heard = HearPlayer(clock);
            if (!heard) pulseStep = clock;
            // Silent for a while: the sound may come from another copy of this player.
            else if (clock - Math.Max(pulseStep, pulse.LastSound) > 8)
            {
                soundTurn++;
                if (soundTurn % 8 == 0) soundRetryAt = clock + 30;
                StopListening();
            }
        }
        pulse.Update(sound, clock, level, playingNow);
    }

    private void StepAmbient(double now)
    {
        if (preview || arrangingAmbient || wasClosed) return;
        if (now >= ambientCheckAt)
        {
            ambientCheckAt = now + .5;
            arrangingAmbient = true; // Opening a window can draw a frame before it returns.
            try { ArrangeAmbient(now); }
            finally { arrangingAmbient = false; }
        }
        if (away is not null && now - awaySince > 1.5 && AmbientWindow.IdleSeconds < now - awaySince - .5) { CloseAmbient(ref away); return; }
        away?.Present(AmbientView(now));
        // The wallpaper needs fewer frames, and none while other windows hide it.
        if (wallpaper is not null && away is null && !desktopCovered && now - wallpaperDrawn > .030)
        {
            wallpaperDrawn = now;
            wallpaper.Present(AmbientView(now));
        }
    }

    private void ArrangeAmbient(double now)
    {
        if (wallpaper is not null && (!scene.Wallpaper || !wallpaper.Alive)) CloseAmbient(ref wallpaper);
        var near = new WindowInteropHelper(this).Handle;
        desktopCovered = !AmbientWindow.DesktopShows(wallpaper is null ? near : new WindowInteropHelper(wallpaper).Handle);
        screenTaken = desktopCovered && AmbientWindow.SomethingIsFullscreen;
        if (scene.Wallpaper && wallpaper is null && near != IntPtr.Zero)
        {
            wallpaper = AmbientWindow.Open(wallpaper: true, near);
            if (wallpaper is null)
            {
                scene.Wallpaper = false;
                WallpaperToggle.IsChecked = false;
                Notify("Windows didn't allow a live wallpaper on this desktop.", 5);
            }
            else wallpaper.Present(AmbientView(now)); // Never leave an empty first frame, even if it pauses right away.
        }
        if (away is not null && (!scene.WhenAway || !IsPlaying())) CloseAmbient(ref away);
        if (scene.WhenAway && away is null && IsPlaying() && !fullscreen && !screenTaken && AmbientWindow.IdleSeconds > AwayAfter)
        {
            away = AmbientWindow.Open(wallpaper: false, near);
            awaySince = now;
        }
    }

    private AmbientWindow.View AmbientView(double now)
    {
        bool words = HasTimedLyrics();
        double seconds = Position();
        return new(words ? lyrics : Lyrics.Empty, words, LyricTime(seconds), seconds, Duration(), IsPlaying(), now, lastEnergy, scene.Intensity, styleFade, ShownStyle, SceneAccent,
            BackdropArtwork, ShownArtwork, title, artist, pulse, scene.ReduceMotion);
    }

    private static void CloseAmbient(ref AmbientWindow? window)
    {
        var closing = window;
        window = null;
        try { closing?.Close(); } catch (InvalidOperationException) { }
    }

    private void EndAmbient()
    {
        CloseAmbient(ref wallpaper);
        CloseAmbient(ref away);
    }
}
