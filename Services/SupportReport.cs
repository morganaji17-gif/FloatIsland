using System.Text;
using FloatIsland.Models;

namespace FloatIsland.Services;

/// <summary>Builds the plain-text diagnostics block the tray "Copy diagnostics" row puts on
/// the clipboard. Pure so --selftest can pin its content without touching the clipboard.</summary>
internal static class SupportReport
{
    internal static string SourceLabel(MediaSource source) =>
        source == MediaSource.AnyPlayer ? "Any player" : "Spotify only";

    internal static string LanguageLabel(UiLanguage setting) => setting switch
    {
        UiLanguage.English => "English",
        UiLanguage.Indonesian => "Indonesian",
        _ => "System",
    };

    internal static string AnchorLabel(IslandAnchor anchor) => anchor switch
    {
        IslandAnchor.Left => "Left",
        IslandAnchor.Right => "Right",
        _ => "Center",
    };

    internal static string HotkeyLabel(HotkeyModifier modifier) =>
        modifier == HotkeyModifier.CtrlShift ? "Ctrl+Shift" : "Ctrl+Alt";

    public static string Build(string version, string osVersion, AppSettings s,
        bool sessionActive, bool spotifyRunning, string? outputDevice, string logPath,
        string runningDir)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Float Island diagnostics");
        sb.AppendLine("version: " + version);
        sb.AppendLine("os: " + osVersion);
        sb.AppendLine("running: " + runningDir);
        sb.AppendLine("log: " + logPath);
        sb.AppendLine("language: " + LanguageLabel(s.UiLanguage) + " (" + Strings.Resolved + ")");
        sb.AppendLine("player source: " + SourceLabel(s.MediaSource));
        sb.AppendLine("session active: " + sessionActive);
        sb.AppendLine("spotify process: " + (spotifyRunning ? "running" : "not running"));
        sb.AppendLine("audio output: " + (string.IsNullOrWhiteSpace(outputDevice) ? "(default)" : outputDevice));
        sb.AppendLine("scale: " + s.UiScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                      + ", opacity: " + s.Opacity.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        sb.AppendLine("anchor: " + AnchorLabel(s.IslandAnchor) + ", h-offset: " + s.HorizontalOffset
                      + " dip, v-offset: " + s.VerticalOffset + " dip");
        sb.AppendLine("monitor: " + (s.MonitorIndex < 0 ? "follow pointer" : (s.MonitorIndex + 1).ToString()));
        sb.AppendLine("lyrics source: " + s.LyricsSource + ", offset: " + s.LyricsOffsetMs
                      + " ms, track overrides: " + s.LyricsOffsets.Count);
        sb.AppendLine("visualizer: " + s.VisualizerEnabled + " (" + s.VisualizerStyle + ")");
        sb.AppendLine("hotkeys: " + HotkeyLabel(s.HotkeyModifier) + " (media " + (s.MediaHotkeys ? "on" : "off") + ")");
        sb.AppendLine("animations: " + s.EnableAnimations + ", fullscreen hide: " + s.HideWhenFullscreen
                      + ", hide when stopped: " + s.HideWhenMusicStops);
        sb.AppendLine("peek on startup: " + s.PeekOnStartup);
        return sb.ToString();
    }
}
