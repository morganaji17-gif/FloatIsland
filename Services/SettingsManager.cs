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

    internal static void NormalizeForTest(AppSettings settings) => Normalize(settings);

    private static void Normalize(AppSettings settings)
    {
        settings.UiScale = Math.Clamp(double.IsFinite(settings.UiScale) ? settings.UiScale : 1.0, 0.8, 1.4);
        settings.Opacity = Math.Clamp(double.IsFinite(settings.Opacity) ? settings.Opacity : 1.0, 0.4, 1.0);
        settings.LyricsOffsetMs = Math.Clamp(settings.LyricsOffsetMs, -5000, 5000);
        settings.MonitorIndex = Math.Max(-1, settings.MonitorIndex);
        if (!Enum.IsDefined(settings.Accent)) settings.Accent = AccentMode.Album;
        if (!Enum.IsDefined(settings.LyricsSource)) settings.LyricsSource = LyricsSource.Auto;
        if (!Enum.IsDefined(settings.HorizontalAlign)) settings.HorizontalAlign = HorizontalAlign.Center;
        settings.LyricsFolder = settings.LyricsFolder?.Trim() ?? string.Empty;
    }
}
