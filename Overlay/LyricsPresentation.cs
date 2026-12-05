using FloatIsland.Services;

namespace FloatIsland.Overlay;

internal static class LyricsPresentation
{
    internal static string StatusText(LyricsKind kind, bool loading) => kind switch
    {
        LyricsKind.Synced or LyricsKind.Plain => "",
        LyricsKind.Instrumental => "Instrumental · no lyrics",
        _ => loading ? "Loading lyrics…" : "No lyrics found",
    };
}
