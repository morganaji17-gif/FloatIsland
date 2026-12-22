using FloatIsland.Services;

namespace FloatIsland.Overlay;

internal static class LyricsPresentation
{
    internal static string StatusText(LyricsKind kind, bool loading) => kind switch
    {
        LyricsKind.Synced or LyricsKind.Plain => "",
        LyricsKind.Instrumental => Strings.T("Instrumental · no lyrics"),
        _ => Strings.T(loading ? "Loading lyrics…" : "No lyrics found"),
    };
}
