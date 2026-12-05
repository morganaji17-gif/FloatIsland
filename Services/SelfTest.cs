using FloatIsland.Models;
using FloatIsland.Overlay;

namespace FloatIsland.Services;

/// <summary>
/// Dependency-free assertions over the pure logic (LRC parsing, Spotify session matching).
/// Run with <c>--selftest</c>; exits non-zero on failure so CI can gate on it.
/// </summary>
internal static class SelfTest
{
    private static int _fail;

    public static int Run()
    {
        Log.Info("=== self-test ===");

        // ---- LRC parsing ---------------------------------------------------
        var l1 = LrclibProvider.ParseLrc("[00:12.34] Hello\n[00:15.00] World\n");
        Eq(l1.Count, 2, "lrc: line count");
        Eq(l1[0].Text, "Hello", "lrc: first text");
        Eq(Math.Round(l1[0].Time.TotalSeconds, 2), 12.34, "lrc: centiseconds");
        Eq(Math.Round(l1[1].Time.TotalSeconds, 2), 15.00, "lrc: seconds");

        var l2 = LrclibProvider.ParseLrc("[00:01.5] a\n[00:03.123] c");
        Eq(Math.Round(l2[0].Time.TotalSeconds, 2), 1.50, "lrc: tenths");
        Eq(Math.Round(l2[1].Time.TotalSeconds, 3), 3.123, "lrc: milliseconds");

        var l3 = LrclibProvider.ParseLrc("[00:01.00][00:05.00] hey");
        Eq(l3.Count, 2, "lrc: multi-timestamp expands");
        Eq(l3[1].Time.TotalSeconds, 5.0, "lrc: multi-timestamp time");

        var l4 = LrclibProvider.ParseLrc("[00:05.00] b\n[00:01.00] a");
        Eq(l4[0].Text, "a", "lrc: output sorted by time");

        Eq(LrclibProvider.ParseLrc("").Count, 0, "lrc: empty input");
        Eq(LrclibProvider.ParseLrc(null).Count, 0, "lrc: null input");
        Eq(LrclibProvider.ParseLrc("[00:01.00]   ").Count, 0, "lrc: blank text dropped");

        // ---- enhanced LRC (inline word timestamps) --------------------------
        var w1 = LrclibProvider.ParseLrc("[00:12.00]<00:12.00>Hello <00:12.60>world <00:13.40>again");
        Eq(w1.Count, 1, "lrc words: one line");
        Eq(w1[0].Text, "Hello world again", "lrc words: line text rebuilt from its words");
        Eq(w1[0].Words?.Count, 3, "lrc words: word count");
        Eq(Math.Round(w1[0].Words![1].Time.TotalSeconds, 2), 12.60, "lrc words: second word time");
        Check(LrclibProvider.ParseLrc("[00:12.00] plain line")[0].Words == null,
              "lrc words: a plain line carries none");

        // ---- word layout across a line window -------------------------------
        var plainLine = new LrcLine(TimeSpan.Zero, "And I'll tell you all about it");
        var estSpans = LrclibProvider.WordSpans(plainLine, TimeSpan.Zero, TimeSpan.FromSeconds(3));
        Eq(estSpans.Count, 7, "words: split on spaces");
        Eq(estSpans[0].From, 0f, "words: the first starts at 0");
        Eq(Math.Round(estSpans[^1].To, 3), 1f, "words: the last ends at 1");
        Check(estSpans[1].From >= estSpans[0].To, "words: spans run in order");
        var aboutSpan = estSpans.First(w => w.Text == "about");
        var itSpan = estSpans.First(w => w.Text == "it");
        Check(aboutSpan.To - aboutSpan.From > itSpan.To - itSpan.From,
              "words: a longer word is given more of the window");

        var realSpans = LrclibProvider.WordSpans(w1[0], TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(14));
        Eq(Math.Round((double)realSpans[1].From, 3), 0.3, "words: inline timestamp wins over the estimate");

        // ---- the line window (end estimate, interlude remainder) -------------
        var ws = TimeSpan.FromSeconds(10);
        var endEst = LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(12), "short line");
        Eq(Math.Round(endEst.TotalSeconds, 2), 11.41, "window: end estimated from the character count");
        var endTight = LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(10.5), "short line");
        Check(endTight <= TimeSpan.FromSeconds(10.5), "window: never runs into the next line");
        var endGap = LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(60), "short line");
        Check(endGap < TimeSpan.FromSeconds(12), "window: a long gap stays an interlude, not a slow line");
        var endWords = LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(60), "Hello world again",
                                                  TimeSpan.FromSeconds(13.4));
        Check(endWords > TimeSpan.FromSeconds(13.9) && endWords < TimeSpan.FromSeconds(14.1),
              "window: a real last-word time anchors the end");

        // ---- lyrics sheet selection ----------------------------------------
        // Two rows, identical declared run time, different edit: the sheet that runs past the
        // track must lose even though its duration looks like a perfect match. This is the
        // "starts in sync, drifts later" case (a video-timed sheet filed under the studio cut).
        const double track = 230.733;
        const string fits = "[00:07.19] first\n[03:45.16] last";     // ends 225.2 s
        const string video = "[00:57.03] first\n[04:47.61] last";    // ends 287.6 s
        Check(LrclibProvider.FitScore(231, fits, track) < 1, "lrc fit: matching sheet scores near zero");
        Check(LrclibProvider.FitScore(231, video, track) > 100, "lrc fit: longer-edit sheet penalised");
        Check(LrclibProvider.FitScore(231, video, track) > LrclibProvider.FitScore(231, fits, track),
              "lrc fit: fitting sheet wins a run-time tie");
        Check(LrclibProvider.FitScore(220, fits, track) > LrclibProvider.FitScore(231, fits, track),
              "lrc fit: declared duration still counts");
        Check(LrclibProvider.FitScore(231, fits, track, instrumental: true) >
              LrclibProvider.FitScore(231, fits, track),
              "lrc fit: vocal sheet preferred over a karaoke row");
        var stretchedSheet = LrclibProvider.Stretch(LrclibProvider.ParseLrc(video), track / 287.61);
        Eq(Math.Round(stretchedSheet[^1].Time.TotalSeconds, 1), Math.Round(track, 1),
           "lrc: stretched sheet ends on the track");

        Eq(IslandRenderer.LyricsStatusText(LyricsKind.None, true), "Loading lyrics…", "lyrics: loading message");
        Eq(IslandRenderer.LyricsStatusText(LyricsKind.None, false), "No lyrics found", "lyrics: not-found message");
        Eq(IslandRenderer.LyricsStatusText(LyricsKind.Instrumental, false), "Instrumental · no lyrics", "lyrics: instrumental message");
        Eq(IslandRenderer.LyricsSourceLabel(LyricsSource.Auto), "Auto", "lyrics source: auto label");
        Eq(IslandRenderer.LyricsSourceLabel(LyricsSource.Lrclib), "LRCLIB", "lyrics source: LRCLIB label");
        Eq(IslandRenderer.LyricsSourceLabel(LyricsSource.Local), "Local", "lyrics source: local label");
        Eq(IslandRenderer.LyricsSourceLabel(LyricsSource.None), "Off", "lyrics source: off label");

        // ---- settings normalization -----------------------------------------
        var settings = new AppSettings
        {
            UiScale = double.NaN,
            Opacity = 2.0,
            LyricsOffsetMs = 9000,
            MonitorIndex = -4,
            Accent = (AccentMode)999,
            LyricsSource = (LyricsSource)999,
            HorizontalAlign = (HorizontalAlign)999,
        };
        SettingsManager.NormalizeForTest(settings);
        Eq(settings.UiScale, 1.0, "settings: non-finite scale defaults");
        Eq(settings.Opacity, 1.0, "settings: opacity clamps");
        Eq(settings.LyricsOffsetMs, 5000, "settings: lyric offset clamps");
        Eq(settings.MonitorIndex, -1, "settings: monitor lower bound");
        Eq(settings.Accent, AccentMode.Album, "settings: invalid accent defaults");
        Eq(settings.LyricsSource, LyricsSource.Auto, "settings: invalid lyrics source defaults");
        Eq(settings.HorizontalAlign, HorizontalAlign.Center, "settings: invalid alignment defaults");

        // ---- Spotify session matching -------------------------------------
        Check(TrackInfo.IsSpotifyApp("Spotify.exe"), "spotify: Spotify.exe");
        Check(TrackInfo.IsSpotifyApp("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"), "spotify: package AUMID");
        Check(!TrackInfo.IsSpotifyApp("chrome.exe"), "spotify: reject chrome");
        Check(!TrackInfo.IsSpotifyApp(null), "spotify: reject null");

        Log.Info($"[selftest] {(_fail == 0 ? "ALL PASS" : "FAILURES: " + _fail)}");
        return _fail == 0 ? 0 : 1;
    }

    private static void Check(bool ok, string what)
    {
        Log.Info($"[selftest] {(ok ? "PASS" : "FAIL")}  {what}");
        if (!ok) _fail++;
    }

    private static void Eq<T>(T got, T want, string what) =>
        Check(EqualityComparer<T>.Default.Equals(got, want), $"{what} (got {got}, want {want})");
}
