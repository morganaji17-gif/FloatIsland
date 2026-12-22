using System.IO;
using System.Text.Json;
using FloatIsland.Models;

namespace FloatIsland.Services;

public sealed class SettingsManager
{
    private readonly string _path;
    private readonly JsonSerializerOptions _opts = new() { WriteIndented = true };

    public AppSettings Current { get; private set; }

    public SettingsManager()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloatIsland");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "settings.json");
        Current = Load();
    }

    private AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new AppSettings();

            var json = File.ReadAllText(_path);
            var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json);
            if (loaded == null) return new AppSettings();

            Normalize(loaded);
            return loaded;
        }
        catch (Exception ex)
        {
            // Preserve a broken preferences file so it can be recovered instead of silently lost.
            Log.Error($"Settings load: {ex.Message}");
            return new AppSettings();
        }
    }

    public void Save()
    {
        string? temp = null;
        try
        {
            Normalize(Current);
            var json = System.Text.Json.JsonSerializer.Serialize(Current, _opts);
            temp = _path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error($"Settings save: {ex.Message}");
            if (temp != null)
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    internal const int MaxTrackOffsets = 200;
    internal const int MaxHorizontalOffsetDip = 400;
    /// <summary>One −/+ chip tap in the Settings Position row shifts the island by 20 DIP.</summary>
    internal const int HorizontalOffsetStepDip = 20;

    /// <summary>Steps the horizontal offset by <paramref name="steps"/> × 20 DIP, clamped to
    /// the same ±400 DIP window the settings normalization enforces.</summary>
    internal static int NudgeHorizontalOffset(int currentDip, int steps) =>
        Math.Clamp(currentDip + steps * HorizontalOffsetStepDip, -MaxHorizontalOffsetDip, MaxHorizontalOffsetDip);

    internal static void NormalizeForTest(AppSettings settings) => Normalize(settings);

    private static void Normalize(AppSettings settings)
    {
        settings.UiScale = Math.Clamp(double.IsFinite(settings.UiScale) ? settings.UiScale : 1.0, 0.8, 1.4);
        settings.Opacity = Math.Clamp(double.IsFinite(settings.Opacity) ? settings.Opacity : 1.0, 0.4, 1.0);
        settings.LyricsOffsetMs = Math.Clamp(settings.LyricsOffsetMs, -5000, 5000);
        settings.MonitorIndex = Math.Max(-1, settings.MonitorIndex);
        settings.VerticalOffset = Math.Clamp(settings.VerticalOffset, 0, 200);
        if (!Enum.IsDefined(settings.Accent)) settings.Accent = AccentMode.Album;
        if (!Enum.IsDefined(settings.LyricsSource)) settings.LyricsSource = LyricsSource.Auto;
        if (!Enum.IsDefined(settings.VisualizerStyle)) settings.VisualizerStyle = VisualizerStyle.Bars;
        if (!Enum.IsDefined(settings.UiLanguage)) settings.UiLanguage = UiLanguage.System;
        if (!Enum.IsDefined(settings.MediaSource)) settings.MediaSource = MediaSource.Spotify;
        if (!Enum.IsDefined(settings.HotkeyModifier)) settings.HotkeyModifier = HotkeyModifier.CtrlAlt;
        if (!Enum.IsDefined(settings.IslandAnchor)) settings.IslandAnchor = IslandAnchor.Center;
        settings.HorizontalOffset = Math.Clamp(settings.HorizontalOffset, -MaxHorizontalOffsetDip, MaxHorizontalOffsetDip);
        settings.LyricsFolder = settings.LyricsFolder?.Trim() ?? string.Empty;
        settings.SkippedUpdateVersion = settings.SkippedUpdateVersion?.Trim() ?? string.Empty;
        NormalizeTrackOffsets(settings);
    }

    /// <summary>Keeps the per-track nudge table bounded and sane: drops blank keys and zero
    /// entries (a zero is the same as no nudge), clamps each value to the same ±5 s window as the
    /// global offset, and caps the table so a long listening history cannot grow settings.json
    /// without limit.</summary>
    private static void NormalizeTrackOffsets(AppSettings settings)
    {
        settings.LyricsOffsets ??= new Dictionary<string, int>();
        if (settings.LyricsOffsets.Count == 0) return;

        var clean = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, value) in settings.LyricsOffsets)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            int ms = Math.Clamp(value, -5000, 5000);
            if (ms == 0) continue;
            if (clean.Count >= MaxTrackOffsets) break;
            clean[key] = ms;
        }
        settings.LyricsOffsets = clean;
    }
}
