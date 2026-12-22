using System.Text.Json.Serialization;

namespace FloatIsland.Models;

public sealed class AppSettings
{
    /// <summary>Hide the island while a fullscreen app (game, fullscreen video) is in the foreground.</summary>
    [JsonPropertyName("hideWhenFullscreen")]
    public bool HideWhenFullscreen { get; set; } = true;

    [JsonPropertyName("hideWhenMusicStops")]
    public bool HideWhenMusicStops { get; set; } = true;

    /// <summary>Spring animation for geometry, lyric rows and the show/hide fade. Still yields to
    /// Windows' own "Show animations" setting - see <c>SkiaMode</c>.</summary>
    [JsonPropertyName("enableAnimations")]
    public bool EnableAnimations { get; set; } = true;

    /// <summary>Pixels the island hangs below the top of the display. 0 → flush against the edge.</summary>
    [JsonPropertyName("verticalOffset")]
    public int VerticalOffset { get; set; }

    /// <summary>Drive the equaliser bars from process-loopback capture. Off also skips the capture.</summary>
    [JsonPropertyName("visualizerEnabled")]
    public bool VisualizerEnabled { get; set; } = true;

    /// <summary>Visualizer rendering style: equaliser Bars, Dots, or a Pulse ring.</summary>
    [JsonPropertyName("visualizerStyle")]
    public VisualizerStyle VisualizerStyle { get; set; } = VisualizerStyle.Bars;

    [JsonPropertyName("lyricsSource")]
    public LyricsSource LyricsSource { get; set; } = LyricsSource.Auto;

    /// <summary>Folder scanned for user-supplied .ttml / .lrc / .txt lyrics.</summary>
    [JsonPropertyName("lyricsFolder")]
    public string LyricsFolder { get; set; } = string.Empty;

    /// <summary>Nudge for lyric timing, in ms. Positive shows lines later (delay), negative earlier.</summary>
    [JsonPropertyName("lyricsOffsetMs")]
    public int LyricsOffsetMs { get; set; }

    /// <summary>Per-track timing nudges, in ms, keyed by the track's stable key
    /// (thumbnail cache key or <c>SourceAppId|Title|Artist</c>). The effective offset for a
    /// track is <see cref="LyricsOffsetMs"/> plus its entry here; zero entries are not stored.</summary>
    [JsonPropertyName("lyricsOffsets")]
    public Dictionary<string, int> LyricsOffsets { get; set; } = new();

    /// <summary>Global media hotkeys: Ctrl+Alt+Space (play/pause), Ctrl+Alt+Left/Right (prev/next).</summary>
    [JsonPropertyName("mediaHotkeys")]
    public bool MediaHotkeys { get; set; } = true;

    /// <summary>Overall size multiplier for the island (0.8 - 1.4). 1.0 = the designed size.</summary>
    [JsonPropertyName("uiScale")]
    public double UiScale { get; set; } = 1.0;

    /// <summary>Whole-island opacity (0.4 - 1.0).</summary>
    [JsonPropertyName("opacity")]
    public double Opacity { get; set; } = 1.0;

    /// <summary>Accent colour override; <see cref="AccentMode.Album"/> follows the cover art.</summary>
    [JsonPropertyName("accent")]
    public AccentMode Accent { get; set; } = AccentMode.Album;

    /// <summary>Monitor to sit on: -1 follows the pointer, otherwise a 0-based monitor index.</summary>
    [JsonPropertyName("monitorIndex")]
    public int MonitorIndex { get; set; } = -1;

    /// <summary>Release version the user chose to skip in the update prompt (e.g. "2.2.22"),
    /// or empty. Auto-checks stay silent for this version and anything older; a manual check
    /// clears it.</summary>
    [JsonPropertyName("skippedUpdateVersion")]
    public string SkippedUpdateVersion { get; set; } = string.Empty;

    /// <summary>UI language: System follows Windows' display language, otherwise forced.</summary>
    [JsonPropertyName("uiLanguage")]
    public UiLanguage UiLanguage { get; set; } = UiLanguage.System;

    /// <summary>Which SMTC sessions the island follows: Spotify only, or any player.</summary>
    [JsonPropertyName("mediaSource")]
    public MediaSource MediaSource { get; set; } = MediaSource.Spotify;

    /// <summary>Modifier pair for the global media hotkeys and Ctrl+Alt+I show/hide.</summary>
    [JsonPropertyName("hotkeyModifier")]
    public HotkeyModifier HotkeyModifier { get; set; } = HotkeyModifier.CtrlAlt;

    /// <summary>Horizontal anchor on the work area: centre, left edge, or right edge.</summary>
    [JsonPropertyName("islandAnchor")]
    public IslandAnchor IslandAnchor { get; set; } = IslandAnchor.Center;

    /// <summary>Horizontal shift in DIP from the chosen anchor, negative = left, positive = right.</summary>
    [JsonPropertyName("horizontalOffset")]
    public int HorizontalOffset { get; set; }

    /// <summary>Show the island for a few seconds at launch even when nothing is playing.</summary>
    [JsonPropertyName("peekOnStartup")]
    public bool PeekOnStartup { get; set; } = true;
}

public enum AccentMode { Album = 0, Green = 1, Blue = 2, Pink = 3, Amber = 4, Mono = 5 }

public enum UiLanguage { System = 0, English = 1, Indonesian = 2 }

public enum MediaSource { Spotify = 0, AnyPlayer = 1 }

public enum HotkeyModifier { CtrlAlt = 0, CtrlShift = 1 }

public enum IslandAnchor { Center = 0, Left = 1, Right = 2 }

public enum VisualizerStyle { Bars = 0, Dots = 1, Pulse = 2 }

/// <summary>Where lyrics come from. Values are persisted as numbers, so new sources are appended
/// rather than inserted - renumbering would turn a saved "Off" into something else.
/// <c>Ttml</c> is 4 and <c>Spicy</c> is 5, preserving stored values for existing settings.</summary>
public enum LyricsSource { Auto = 0, Lrclib = 1, Local = 2, None = 3, Ttml = 4, Spicy = 5 }
