using System;
using System.IO;
using System.Text.Json;

namespace Afterglow;

internal sealed class SceneSettings
{
    public int Palette { get; set; } = 1;
    public double Intensity { get; set; } = 0.77;
    public double Sync { get; set; }
    public bool React { get; set; } = true;
    public bool CoverTone { get; set; } = true;
    public bool Nightfall { get; set; } = true;
    public bool ReduceMotion { get; set; }
    public NightfallStyle Style { get; set; } = NightfallStyle.Rush;
    /// <summary>Looks up each new track on LRCLIB. Named apart from the old AutoLyrics, which was saved as off by default.</summary>
    public bool FindLyrics { get; set; } = true;
    /// <summary>Listens to the player's own sound, on this PC, to line lyrics up with the singing.</summary>
    public bool MatchMusic { get; set; } = true;
    /// <summary>Chooses a Nightfall style for each song, and another for its chorus.</summary>
    public bool AutoStyle { get; set; } = true;
    /// <summary>Styles kept for particular songs, by a hash of title and artist.</summary>
    public System.Collections.Generic.Dictionary<string, NightfallStyle> SongStyles { get; set; } = [];
    public bool Wallpaper { get; set; }
    public bool WhenAway { get; set; }
    public double Volume { get; set; } = 0.48;
    public static string DataPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Afterglow");
    private static string SettingsPath => Path.Combine(DataPath, "scene.json");
    public static SceneSettings Read()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new();
            var value = JsonSerializer.Deserialize<SceneSettings>(File.ReadAllText(SettingsPath)) ?? new();
            value.Palette = Math.Clamp(value.Palette, 0, 3);
            if (!Enum.IsDefined(value.Style)) value.Style = NightfallStyle.Rush;
            value.SongStyles ??= [];
            foreach (var (song, style) in new System.Collections.Generic.Dictionary<string, NightfallStyle>(value.SongStyles)) if (!Enum.IsDefined(style)) value.SongStyles.Remove(song);
            value.Intensity = Math.Clamp(value.Intensity, 0, 1);
            value.Sync = Math.Clamp(value.Sync, -3, 3);
            value.Volume = Math.Clamp(value.Volume, 0, 1);
            return value;
        }
        catch { return new(); }
    }
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataPath);
            var temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, SettingsPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}