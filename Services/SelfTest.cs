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
        Eq(w1[0].Words![0].Text, "Hello ", "lrc words: preserve source separator");
        var cjk = TtmlParser.Parse("<tt xmlns='http://www.w3.org/ns/ttml'><body><p begin='00:00.0' end='00:01.0'><span begin='00:00.0' end='00:00.5'>夜</span><span begin='00:00.5' end='00:01.0'>に</span></p></body></tt>");
        Eq(cjk[0].Text, "夜に", "ttml: don't insert spaces into CJK spans");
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
        var aboutSpan = estSpans.First(w => w.Text.Trim() == "about");
        var itSpan = estSpans.First(w => w.Text.Trim() == "it");
        Check(aboutSpan.To - aboutSpan.From > itSpan.To - itSpan.From,
              "words: a longer word is given more of the window");

        var realSpans = LrclibProvider.WordSpans(w1[0], TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(14));
        Eq(Math.Round((double)realSpans[1].From, 3), 0.3, "words: inline timestamp wins over the estimate");
        var heldLine = new LrcLine(TimeSpan.Zero, "oh oh", new[]
        {
            new LrcWord("oh ", TimeSpan.Zero, TimeSpan.FromSeconds(1.5)),
            new LrcWord("oh", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)),
        }, TimeSpan.FromSeconds(2));
        var held = LrclibProvider.WordSpans(heldLine, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Check(held[0].To > held[0].From, "words: stated end can hold a note across the next start");

        var idx = AmllTtmlProvider.ParseIndex("""
            {"rawLyricFile":"a.ttml","metadata":[["musicName",["Song"]],["artists",["Singer"]]]}
            {"rawLyricFile":"broken.ttml","metadata":[}
            {"rawLyricFile":"b.ttml","metadata":[["musicName",["Song (Live)"]],["artists",["Other"]]]}
            """);
        Eq(idx.Count, 2, "amll index: malformed row is skipped");
        var spotifyIdx = AmllTtmlProvider.ParseSpotifyIndex("""
            {"rawLyricFile":"known.ttml","metadata":[["spotifyId",["7ajpbW6tBpqUI9foCtwlLw","1VoTe7qVyqyMNLgZpQeugO"]],["musicName",["Known Song"]],["artists",["Artist"]]]}
            {"rawLyricFile":"known.ttml","id":"7ajpbW6tBpqUI9foCtwlLw","metadata":[["spotifyId",["1VoTe7qVyqyMNLgZpQeugO"]],["musicName",["Known Song"]],["artists",["Artist"]]]}
            {"rawLyricFile":"broken.ttml","metadata":[]}
            """);
        Eq(spotifyIdx.Count, 2, "amll spotify index: Spotify ID aliases are indexed");
        Eq(spotifyIdx[0].Names[0], "Known Song", "amll spotify index: metadata retained");
        Check(spotifyIdx[1].PlatformIds["spotifyId"].Contains("1VoTe7qVyqyMNLgZpQeugO"),
              "amll spotify index: direct ID row retains metadata aliases");
        Eq(spotifyIdx[1].Names[0], "Known Song", "amll spotify index: id rows retain metadata");
        Check(spotifyIdx[1].PlatformIds["spotifyId"].Contains("7ajpbW6tBpqUI9foCtwlLw"),
              "amll spotify index: direct ID matches its track");
        Eq(AmllTtmlProvider.Find(spotifyIdx, "unmatched", "unmatched", "7ajpbW6tBpqUI9foCtwlLw", true)?.File,
           "known.ttml", "amll spotify index: direct ID row parsed");
        Eq(AmllTtmlProvider.Find(spotifyIdx, "unmatched title", "unmatched artist", "7ajpbW6tBpqUI9foCtwlLw", true)?.File,
           "known.ttml", "amll match: Spotify ID is authoritative");
        Eq(AmllTtmlProvider.Find(spotifyIdx, "unmatched title", "unmatched artist", "1VoTe7qVyqyMNLgZpQeugO", true)?.File,
           "known.ttml", "amll match: related ID points to same sheet");
        Eq(AmllTtmlProvider.Find(spotifyIdx, "Song", "Singer", "absent", true), null,
           "amll match: ID lookup does not fall back within ID catalog");
        var exact = AmllTtmlProvider.Find(idx,
            new LyricsQuery("Song", "Singer", null, TimeSpan.FromMinutes(3)));
        Eq(exact?.File, "a.ttml", "amll match: exact title and artist");
        var wrongArtist = AmllTtmlProvider.Find(idx,
            new LyricsQuery("Song", "Someone Else", null, TimeSpan.FromMinutes(3)));
        Check(wrongArtist?.File != "b.ttml", "amll match: unrelated artist does not win on title substring");
        Eq(AmllTtmlProvider.Normalize("Beyoncé — 夜に"), "beyonce 夜に", "amll match: accents and CJK");

        var spotifyWithoutTitle = new LyricsQuery(null, null, null, TimeSpan.Zero, "7ajpbW6tBpqUI9foCtwlLw");
        Eq(AmllTtmlProvider.Find(spotifyIdx, spotifyWithoutTitle)?.File, "known.ttml",
           "amll match: Spotify ID works without title metadata");

        // ---- SMTC track ID extraction boundary ------------------------------
        Eq(SMTCManager.SpotifyTrackId(null, "Spotify.exe"), null,
           "spotify ID: app executable name alone is not a track identifier");
        Eq(SMTCManager.SpotifyTrackId(null, "spotify:track:7ajpbW6tBpqUI9foCtwlLw"),
           "7ajpbW6tBpqUI9foCtwlLw", "spotify ID: canonical URI extraction");
        Eq(SMTCManager.SpotifyTrackId(null, "spotify:episode:7ajpbW6tBpqUI9foCtwlLw"), null,
           "spotify ID: episode is not used as a track ID");
        // A WinRT media-properties object cannot be built off-session, and Title/Subtitle go
        // through this same matcher, so the boundary is tested where it is pure.
        Eq(SMTCManager.MatchSpotifyId("Song Title"), null, "spotify ID: a plain title yields nothing");
        Eq(SMTCManager.MatchSpotifyId("spotify:track:7ajpbW6tBpqUI9foCtwlLw"),
           "7ajpbW6tBpqUI9foCtwlLw", "spotify ID: URI form");
        Eq(SMTCManager.MatchSpotifyId("open.spotify.com/track/7ajpbW6tBpqUI9foCtwlLw?si=abc"),
           "7ajpbW6tBpqUI9foCtwlLw", "spotify ID: web link with query string");
        Eq(SMTCManager.MatchSpotifyId("https://open.spotify.com/track/7ajpbW6tBpqUI9foCtwlLw/"),
           "7ajpbW6tBpqUI9foCtwlLw", "spotify ID: trailing slash after the id");
        Eq(SMTCManager.MatchSpotifyId("spotify:track:7ajpbW6tBpqUI9foCtwl"), null,
           "spotify ID: 21 characters is not an id");
        Eq(SMTCManager.MatchSpotifyId("spotify:track:7ajpbW6tBpqUI9foCtwlLwXYZ"), null,
           "spotify ID: an over-length run is not truncated into an id");
        Eq(SMTCManager.MatchSpotifyId("track/7ajpbW6tBpqUI9foCtwlLw"), null,
           "spotify ID: the URI prefix is required");

        // ---- TTML clock time and XML parse ----------------------------------
        Eq(TtmlParser.ParseTime("00:03.669"), TimeSpan.FromMilliseconds(3669), "ttml time: mm:ss.fff");
        Eq(TtmlParser.ParseTime("01:02:03.250"), new TimeSpan(0, 1, 2, 3, 250), "ttml time: hh:mm:ss.fff");
        Eq(TtmlParser.ParseTime("250ms"), TimeSpan.FromMilliseconds(250), "ttml time: milliseconds offset");
        Eq(TtmlParser.ParseTime("1.5h"), TimeSpan.FromMinutes(90), "ttml time: hours offset");
        Check(TtmlParser.ParseTime("25f") == null, "ttml time: frame-rate form is not guessed");

        const string ttml = """
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata">
              <body><div>
                <p begin="00:00.500" end="00:02.500">
                  <span begin="00:00.500" end="00:01.000">Hello </span><span begin="00:01.000" end="00:02.000">world</span>
                  <span ttm:role="x-translation" xml:lang="en">do not show</span>
                </p>
                <p begin="00:03.000" end="00:05.000"><span begin="00:03.000" end="00:04.000">Good</span><span begin="00:04.000" end="00:05.000">night</span><span ttm:role="x-bg"><span begin="00:04.000" end="00:04.500">(aside)</span></span><span ttm:role="x-roman">roman text</span></p>
                <p begin="00:06.000" end="00:07.000"/>
              </div></body>
            </tt>
            """;
        var ttmlLines = TtmlParser.Parse(ttml);
        Eq(ttmlLines.Count, 2, "ttml: parse lines, drop empty");
        Eq(ttmlLines[0].Text, "Hello world", "ttml: preserve the exact inter-word space");
        Eq(ttmlLines[0].Words?.Count, 2, "ttml: keep timed words");
        Eq(ttmlLines[0].Words![0].End, TimeSpan.FromSeconds(1), "ttml: preserve word end");
        Eq(ttmlLines[0].End, TimeSpan.FromMilliseconds(2500), "ttml: preserve line end");
        Eq(ttmlLines[1].Text, "Goodnight", "ttml: skip backing vocal, romanisation and translation");
        var heldSpans = LrclibProvider.WordSpans(ttmlLines[0], ttmlLines[0].Time, ttmlLines[0].End!.Value);
        Eq(Math.Round((double)heldSpans[0].From, 2), 0.0, "ttml spans: first word starts on line");
        Eq(Math.Round((double)heldSpans[0].To, 2), 0.25, "ttml spans: use its stated end, not the next start");
        var invalidTtml = TtmlParser.Parse("<tt><body><p begin='bad'>ignored</p></body></tt>");
        Eq(invalidTtml.Count, 0, "ttml: missing time is skipped");

        // The real AMLL sheets declare the default namespace on <tt> and then reset it with
        // <div xmlns=""> around the body. Both spellings must yield the same lines.
        const string amllStyle = """
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata"
                xmlns:itunes="http://music.apple.com/lyric-ttml-internal" xmlns:amll="http://www.example.com/ns/amll">
              <head><metadata xmlns=""><amll:meta key="spotifyId" value="7ajpbW6tBpqUI9foCtwlLw"/></metadata></head>
              <body dur="00:10.000"><div xmlns="" begin="00:00.500" end="00:10.000">
                <p begin="00:00.500" end="00:02.500" ttm:agent="v1" itunes:key="L1">
                  <span begin="00:00.500" end="00:01.000">Hello </span><span begin="00:01.000" end="00:02.000">world</span>
                  <span ttm:role="x-translation" xml:lang="en">do not show</span>
                </p>
              </div></body>
            </tt>
            """;
        var amllLines = TtmlParser.Parse(amllStyle);
        Eq(amllLines.Count, 1, "ttml: <div xmlns=\"\"> reset still yields the paragraph");
        Eq(amllLines[0].Text, "Hello world", "ttml: reset-format text matches the namespaced form");
        Eq(amllLines[0].Words?.Count, 2, "ttml: reset-format keeps timed words");
        Eq(amllLines[0].End, TimeSpan.FromMilliseconds(2500), "ttml: reset-format keeps the stated end");

        // English AMLL sheets separate words with a real text node between spans. Those
        // whitespace-only nodes must survive the XML parse, or every word glues together.
        const string spacedStyle = """
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata">
              <body><div xmlns="">
                <p begin="00:01.000" end="00:03.000"><span begin="00:01.000" end="00:01.500">It's</span> <span begin="00:01.500" end="00:02.500">a.m.</span> <span begin="00:02.500" end="00:03.000">again</span></p>
              </div></body>
            </tt>
            """;
        var spacedLines = TtmlParser.Parse(spacedStyle);
        Eq(spacedLines.Count, 1, "ttml: inter-span spacing yields the line");
        Eq(spacedLines[0].Text, "It's a.m. again", "ttml: inter-span whitespace is preserved between words");
        Eq(spacedLines[0].Words?.Count, 3, "ttml: spaced words stay distinct");
        Eq(spacedLines[0].Words![0].Text, "It's ", "ttml: separator folds onto the preceding word");
        Eq(spacedLines[0].Words![^1].Text, "again", "ttml: the final word is trimmed at the end");

        // ---- the line window (end estimate, interlude remainder) -------------
        var ws = TimeSpan.FromSeconds(10);
        var endEst = LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(12), "short line");
        Eq(Math.Round(endEst.TotalSeconds, 2), 11.41, "window: end estimated from the character count");
        var endTight = LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(10.5), "short line");
        Check(endTight <= TimeSpan.FromSeconds(10.5), "window: never runs into the next line");
        var endGap = LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(60), "short line");
        Check(endGap < TimeSpan.FromSeconds(12), "window: a long gap stays an interlude, not a slow line");
        var endWords = LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(60), "Hello world again",
                                                  null, TimeSpan.FromSeconds(13.4));
        Eq(LrclibProvider.WritableEnd(ws, TimeSpan.FromSeconds(60), "x", TimeSpan.FromSeconds(12)),
           TimeSpan.FromSeconds(12), "window: exact source end wins over estimates");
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
        Eq(IslandRenderer.LyricsSourceLabel(LyricsSource.Ttml), "TTML", "lyrics source: TTML label");
        Eq(IslandRenderer.LyricsSourceLabel(LyricsSource.None), "Off", "lyrics source: off label");
        Eq(IslandRenderer.LyricsSourceOrder.Length, 5, "lyrics source picker: five entries");
        Eq(IslandRenderer.SettingsHeightPx(true),
           IslandRenderer.SettingsHeightPx() + IslandRenderer.SettingsSourceListShift,
           "settings: the open source list grows the body by the rows it pushes down");
        Eq(SkiaMode.WindowHeightDipFor(Surface.Settings, true), IslandRenderer.SettingsHeightPx(true),
           "settings: the overlay window grows to the open source list");
        Check(SkiaMode.WindowHeightDipFor(Surface.Settings, false) >= IslandRenderer.SettingsHeightPx(false)
              && SkiaMode.WindowHeightDipFor(Surface.Settings, true) >= IslandRenderer.SettingsHeightPx(true),
              "settings: the window covers the whole settings body, Back row included");
        Eq(SkiaMode.WindowHeightDipFor(Surface.Music, false), 240d,
           "settings: ordinary surfaces keep the standard 240 DIP window");
        Check(IslandRenderer.MenuHeightPx(11) <= SkiaMode.WindowHeightDipFor(Surface.Menu, false),
              "settings: the tallest ordinary body (11-row menu) still fits the standard window");

        // The collapsed surface carries lyric words only when the current pill text is exactly
        // the active lyric line, not when it has fallen back to title/artist metadata.
        Check(SkiaMode.CollapsedUsesWordSweepForTest("lead line", "lead line"),
              "collapsed karaoke: active lyric line uses the spicy word sweep");
        Check(!SkiaMode.CollapsedUsesWordSweepForTest("track title - artist", "lead line"),
              "collapsed karaoke: title/artist fallback has no lyric word sweep");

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

        // ---- update install-path classification ----------------------------
        string defaultInstallDir = UpdateService.DefaultInstallDirForTest();
        Eq(UpdateService.InstalledDirForTest(defaultInstallDir, installLocation: null, hasUninstaller: true),
           Path.GetFullPath(defaultInstallDir).TrimEnd(Path.DirectorySeparatorChar),
           "update: default installer path recognized without registry metadata");
        Eq(UpdateService.InstalledDirForTest(defaultInstallDir, installLocation: null, hasUninstaller: false), null,
           "update: default path without installer marker remains portable");
        Eq(UpdateService.InstalledDirForTest(Path.Combine(Path.GetTempPath(), "FloatIslandPortable"),
               installLocation: null, hasUninstaller: true), null,
           "update: arbitrary portable folder is not mistaken for an install");
        string registeredInstallDir = Path.Combine(Path.GetTempPath(), "FloatIslandRegistered");
        Eq(UpdateService.InstalledDirForTest(registeredInstallDir, installLocation: registeredInstallDir,
               hasUninstaller: false), Path.GetFullPath(registeredInstallDir).TrimEnd(Path.DirectorySeparatorChar),
           "update: matching registry install is recognized outside default folder");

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
