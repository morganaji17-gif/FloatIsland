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
        Eq(IslandRenderer.LyricsSourceLabel(LyricsSource.Spicy), "Spicy API", "lyrics source: Spicy label");
        Eq(IslandRenderer.LyricsSourceLabel(LyricsSource.None), "Off", "lyrics source: off label");
        Eq(IslandRenderer.LyricsSourceOrder.Length, 6, "lyrics source picker: six entries");
        Eq(IslandRenderer.LyricsSourceOrder[2], LyricsSource.Spicy, "lyrics source picker: Spicy option order");
        Eq(IslandRenderer.SettingsSourceListShift, 128f, "settings: six source rows fit without overlap");
        Eq(IslandRenderer.SettingsHeightPx(false), 404f, "settings: closed body includes language/source/position/hotkeys/visualizer rows");
        Eq(IslandRenderer.SettingsHeightPx(true),
           IslandRenderer.SettingsHeightPx() + IslandRenderer.SettingsSourceListShift,
           "settings: the open source list grows the body by the rows it pushes down");
        Eq(IslandRenderer.VisualizerStyleLabel(VisualizerStyle.Bars), "Bars", "visualizer: Bars label");
        Eq(IslandRenderer.VisualizerStyleLabel(VisualizerStyle.Dots), "Dots", "visualizer: Dots label");
        Eq(IslandRenderer.VisualizerStyleLabel(VisualizerStyle.Pulse), "Pulse", "visualizer: Pulse label");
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
            VisualizerStyle = (VisualizerStyle)999,
            SkippedUpdateVersion = "  v2.2.23  ",
        };
        SettingsManager.NormalizeForTest(settings);
        Eq(settings.UiScale, 1.0, "settings: non-finite scale defaults");
        Eq(settings.Opacity, 1.0, "settings: opacity clamps");
        Eq(settings.LyricsOffsetMs, 5000, "settings: lyric offset clamps");
        Eq(settings.MonitorIndex, -1, "settings: monitor lower bound");
        Eq(settings.Accent, AccentMode.Album, "settings: invalid accent defaults");
        Eq(settings.LyricsSource, LyricsSource.Auto, "settings: invalid lyrics source defaults");
        Eq(settings.VisualizerStyle, VisualizerStyle.Bars, "settings: invalid visualizer style defaults");
        Eq(settings.SkippedUpdateVersion, "v2.2.23", "settings: skipped update version is trimmed");

        // ---- extended settings: vertical offset + per-track lyric nudges -----
        var ext = new AppSettings
        {
            VerticalOffset = 999,
            LyricsOffsets = new Dictionary<string, int>
            {
                ["a"] = 0,
                [" "] = 250,
                ["big"] = 9999,
                ["neg"] = -9999,
            },
        };
        SettingsManager.NormalizeForTest(ext);
        Eq(ext.VerticalOffset, 200, "settings: vertical offset clamps to 200 DIP");
        Eq(ext.LyricsOffsets.Count, 2, "settings: zero and blank track offsets dropped");
        Eq(ext.LyricsOffsets["big"], 5000, "settings: track offset clamps high");
        Eq(ext.LyricsOffsets["neg"], -5000, "settings: track offset clamps low");

        var negVert = new AppSettings { VerticalOffset = -10 };
        SettingsManager.NormalizeForTest(negVert);
        Eq(negVert.VerticalOffset, 0, "settings: vertical offset floors at 0");

        var many = new AppSettings();
        for (int i = 0; i < 260; i++) many.LyricsOffsets[$"k{i}"] = 100;
        SettingsManager.NormalizeForTest(many);
        Eq(many.LyricsOffsets.Count, SettingsManager.MaxTrackOffsets,
           "settings: per-track offset table capped");

        var nullOffsets = new AppSettings { LyricsOffsets = null! };
        SettingsManager.NormalizeForTest(nullOffsets);
        Check(nullOffsets.LyricsOffsets != null && nullOffsets.LyricsOffsets.Count == 0,
              "settings: null per-track table becomes empty");

        // ---- karaoke spans: normalized line positions map to the active word cleanly ----
        var karaokeWords = LrclibProvider.WordSpans(
            new LrcLine(TimeSpan.FromSeconds(10), "one two", new[]
            {
                new LrcWord("one ", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10.5)),
                new LrcWord("two", TimeSpan.FromSeconds(10.5), TimeSpan.FromSeconds(11)),
            }, TimeSpan.FromSeconds(11)), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(11));
        Eq(karaokeWords.Count, 2, "karaoke: source word timestamps produce two spans");
        Eq(karaokeWords[0].From, 0f, "karaoke: first source word begins at line origin");
        Eq(karaokeWords[0].To, 0.5f, "karaoke: first source word ends at its source time");
        Eq(IslandRenderer.WordReveal(0.25f, karaokeWords[0]), 0.5f,
           "karaoke: current word reveal interpolates on its own interval");
        Eq(IslandRenderer.WordReveal(0.5f, karaokeWords[0]), 1f,
           "karaoke: previous word stays filled at the next word boundary");
        Eq(IslandRenderer.WordReveal(0.5f, karaokeWords[1]), 0f,
           "karaoke: next word starts dim at its exact source time");
        Eq(IslandRenderer.WordReveal(0.75f, karaokeWords[1]), 0.5f,
           "karaoke: next word reveal interpolates on source timing");
        Eq(SkiaMode.WordKaraokeProgressAt(TimeSpan.FromMilliseconds(250),
              (TimeSpan.Zero, TimeSpan.FromSeconds(1)), karaokeWords), 0.25f,
           "karaoke: word playhead normalized to whole line window");
        Eq(SkiaMode.WordKaraokeProgressAt(TimeSpan.FromMilliseconds(750),
              (TimeSpan.Zero, TimeSpan.FromSeconds(1)), karaokeWords), 0.75f,
           "karaoke: playhead advances smoothly between word boundaries");
        var shortBeatWord = LrclibProvider.WordSpans(
            new LrcLine(TimeSpan.Zero, "a beat", new[]
            {
                new LrcWord("a ", TimeSpan.Zero, TimeSpan.FromMilliseconds(80)),
                new LrcWord("beat", TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(400)),
            }, TimeSpan.FromMilliseconds(400)), TimeSpan.Zero, TimeSpan.FromMilliseconds(400));
        Eq(shortBeatWord[0].To, 0.2f, "karaoke: short source word is not stretched to default minimum");
        var clippedWord = LrclibProvider.WordSpans(
            new LrcLine(TimeSpan.Zero, "one two", new[]
            {
                new LrcWord("one ", TimeSpan.Zero, TimeSpan.FromSeconds(3)),
                new LrcWord("two", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)),
            }, TimeSpan.FromSeconds(2)), TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Eq(clippedWord[0].To, clippedWord[1].From, "karaoke: overlapping word ends clipped at next start");
        Eq(clippedWord[1].To, 1f, "karaoke: word end clipped to stated line end");

        Eq(LrclibProvider.WritableEnd(TimeSpan.Zero, TimeSpan.FromSeconds(1), "short source line",
              TimeSpan.FromMilliseconds(350)), TimeSpan.FromMilliseconds(350),
           "karaoke: stated source line end is not forced to estimated minimum");

        Eq(SkiaMode.CorrectTimelinePosition(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)),
           TimeSpan.FromSeconds(10), "karaoke clock: unchanged SMTC sample does not twitch");
        Eq(SkiaMode.CorrectTimelinePosition(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(9)),
           TimeSpan.FromSeconds(10), "karaoke clock: stale sample cannot reverse word sweep");
        Eq(SkiaMode.CorrectTimelinePosition(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10.2)),
           TimeSpan.FromMilliseconds(10070), "karaoke clock: small forward error is eased");
        Eq(SkiaMode.CorrectTimelinePosition(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)),
           TimeSpan.FromMilliseconds(10350), "karaoke clock: large error is bounded per correction");

        // Bidirectional Spicy-style clock sync
        Eq(SkiaMode.SyncTimelinePosition(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(10040)),
           TimeSpan.FromSeconds(10), "sync clock: tiny jitter inside 60ms deadband ignored");
        Check(SkiaMode.SyncTimelinePosition(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(9800)) < TimeSpan.FromSeconds(10),
              "sync clock: moderate backward drift eases back smoothly");
        Eq(SkiaMode.SyncTimelinePosition(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12)),
           TimeSpan.FromSeconds(12), "sync clock: forward seek >= 500ms resyncs immediately");
        Eq(SkiaMode.SyncTimelinePosition(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(8)),
           TimeSpan.FromSeconds(8), "sync clock: backward seek >= 500ms resyncs immediately");

        // LyricsPlus syllable-synced JSON parsing
        var lpJson = System.Text.Encoding.UTF8.GetBytes("""
            {"type":"Word","metadata":{"source":"Apple"},"lyrics":[
              {"time":1000,"duration":1500,"text":"Di sebuah","syllabus":[
                {"time":1000,"duration":400,"text":"Di "},
                {"time":1400,"duration":400,"text":"se"},
                {"time":1800,"duration":700,"text":"buah "}
              ],"element":{"isBackground":false}},
              {"time":2600,"duration":500,"text":"(bg)","element":{"isBackground":true}}
            ]}
            """);
        var lpRes = LyricsPlusProvider.ParseResponse(lpJson, TimeSpan.FromSeconds(180));
        Check(lpRes is { Kind: LyricsKind.Synced, Lines.Count: 1 }, "lyricsplus: parses synced lines and skips background vocals");
        Eq(lpRes!.Lines![0].Text, "Di sebuah", "lyricsplus: joins split syllables cleanly without phantom spaces");
        Eq(lpRes.Lines[0].Words?.Count, 3, "lyricsplus: preserves individual syllable timings");
        Eq(lpRes.Lines[0].Words![1].End, TimeSpan.FromMilliseconds(1800), "lyricsplus: preserves exact syllable end");

        // Multi-language CJK/non-Latin word estimation & font fallback
        var jpEst = LrclibProvider.EstimateWords("夜に駆ける", TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Check(jpEst.Count >= 2, "multilang: space-free Japanese line splits into smooth karaoke chunks");
        Eq(string.Concat(jpEst.Select(w => w.Text)), "夜に駆ける", "multilang: Japanese chunks reconstruct exact text");
        using (var fb = new TextFallback())
        {
            var fontPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "PlusJakartaSans-Bold.ttf");
            using var primary = File.Exists(fontPath) ? SkiaSharp.SKTypeface.FromFile(fontPath) : SkiaSharp.SKTypeface.Default;
            Check(TextFallback.PrimaryCoversAll(primary, "Hello Indonesia 123"), "multilang: Latin hits fast path");
            Check(!TextFallback.PrimaryCoversAll(primary, "夜に駆ける"), "multilang: Japanese triggers font fallback");
            var mixedRuns = fb.SplitRuns(primary, "Hello 夜に駆ける 사랑해 Привет");
            Check(mixedRuns.Count >= 3, "multilang: mixed Latin/JP/KR/Cyrillic splits into script runs");
            using var p = new SkiaSharp.SKPaint { Typeface = primary, TextSize = 16, IsAntialias = true };
            Check(fb.MeasureText(p, "夜に駆ける 사랑해 告白气球 مرحبا") > 50f, "multilang: fallback measurement produces non-zero width");
        }

        Eq(Math.Round(IslandRenderer.LineGlowAt(0f), 5), 0f, "karaoke glow: begins at zero");
        Eq(Math.Round(IslandRenderer.LineGlowAt(0.5f), 5), 1f, "karaoke glow: peaks at line midpoint");
        Eq(Math.Round(IslandRenderer.LineGlowAt(1f), 5), 0f, "karaoke glow: fades at line end");

        // ---- Spicy Lyrics analytical spring & curve physics -----------------
        var sp = new SpicySpring(0f, 1.45f, 0.52f, 1f);
        for (int k = 0; k < 180; k++) sp.Step(1f / 60f, animate: true);
        Check(MathF.Abs(sp.Position - 1f) < 0.01f, "spicy spring: underdamped settles to goal");

        var spCrit = new SpicySpring(0f, 1.65f, 1.0f, 1f);
        for (int k = 0; k < 120; k++) spCrit.Step(1f / 60f, animate: true);
        Check(MathF.Abs(spCrit.Position - 1f) < 0.005f, "spicy spring: critically damped settles cleanly");

        var spSnap = new SpicySpring(0f, 1.0f, 0.5f, 1f);
        Eq(spSnap.Step(1f / 60f, animate: false), 1f, "spicy spring: reduced motion snaps immediately");

        Eq(Math.Round(SpicyCurves.ScaleAt(0f), 3), 0.95, "spicy curve: unsung word rests at 0.95 scale");
        Check(SpicyCurves.ScaleAt(0.7f) > 1.03f, "spicy curve: active word pops above 1.0 at peak");
        Eq(Math.Round(SpicyCurves.ScaleAt(1f), 3), 1.0, "spicy curve: sung word settles at 1.0 scale");
        Check(SpicyCurves.ScaleAt(0.7f, emphasized: true) > SpicyCurves.ScaleAt(0.7f, emphasized: false),
              "spicy curve: held/emphasized word gets stronger scale pop");
        Check(SpicyCurves.YOffsetAt(0.8f) < 0f, "spicy curve: active word lifts upward");
        Eq(Math.Round(SpicyCurves.GlowAt(0f), 3), 0.0, "spicy curve: glow starts at 0");
        Eq(Math.Round(SpicyCurves.GlowAt(0.35f), 3), 1.0, "spicy curve: glow holds at 1 through mid-word");
        Eq(Math.Round(SpicyCurves.GlowAt(1f), 3), 0.0, "spicy curve: glow fades to 0 at word end");

        // ---- Spicy Lyrics API response parsing -----------------------------
        using (var searchDoc = System.Text.Json.JsonDocument.Parse("""
            [{"tier":"exact","ids":{"spotify":"7ajpbW6tBpqUI9foCtwlLw"}},
             {"tier":"fuzzy","ids":{"spotify":"1VoTe7qVyqyMNLgZpQeugO"}}]
            """))
        {
            Eq(SpicyLyricsProvider.SelectExactSpotifyId(searchDoc.RootElement), "7ajpbW6tBpqUI9foCtwlLw",
               "Spicy API search: exact tier returns Spotify ID");
        }
        using (var fuzzyDoc = System.Text.Json.JsonDocument.Parse("""
            [{"tier":"close","ids":{"spotify":"7ajpbW6tBpqUI9foCtwlLw"}}]
            """))
            Eq(SpicyLyricsProvider.SelectExactSpotifyId(fuzzyDoc.RootElement), null,
               "Spicy API search: non-exact tier rejected to avoid wrong-version timings");
        using (var spicyDoc = System.Text.Json.JsonDocument.Parse("""
            [{"StartTime":1.0,"EndTime":2.0,"Lead":{"StartTime":1.0,"EndTime":2.0,"Syllables":[
              {"Text":"hel","StartTime":1.0,"EndTime":1.4,"IsPartOfWord":false},
              {"Text":"lo ","StartTime":1.4,"EndTime":1.6,"IsPartOfWord":true},
              {"Text":"world","StartTime":1.6,"EndTime":2.0,"IsPartOfWord":false}
            ]}}]
            """))
        {
            var spicyLines = SpicyLyricsProvider.ParseContent(spicyDoc.RootElement);
            Eq(spicyLines.Count, 1, "Spicy API: one timed line parsed");
            Eq(spicyLines[0].Text, "hello world", "Spicy API: syllables rejoined into words and separators preserved");
            Eq(spicyLines[0].Words?.Count, 2, "Spicy API: word boundaries retained");
            Eq(Math.Round(spicyLines[0].Words![0].Time.TotalSeconds, 2), 1.0, "Spicy API: source word start retained");
            Eq(Math.Round(spicyLines[0].Words![0].End!.Value.TotalSeconds, 2), 1.6, "Spicy API: source word end retained");
            Eq(Math.Round(spicyLines[0].Words![1].Time.TotalSeconds, 2), 1.6, "Spicy API: next source word starts exactly at its cue");
            Eq(Math.Round(spicyLines[0].Words![1].End!.Value.TotalSeconds, 2), 2.0, "Spicy API: final word end retained");
            Eq(Math.Round(spicyLines[0].End!.Value.TotalSeconds, 2), 2.0, "Spicy API: source line end retained");
            Eq(LrclibProvider.WritableEnd(spicyLines[0].Time, TimeSpan.FromSeconds(4), spicyLines[0].Text,
                  spicyLines[0].End, spicyLines[0].Words![^1].Time), spicyLines[0].End!.Value,
               "Spicy API karaoke: API line end is kept exactly");
            var spicySpans = LrclibProvider.WordSpans(spicyLines[0], spicyLines[0].Time, spicyLines[0].End!.Value);
            Eq(spicySpans[0].From, 0f, "Spicy API karaoke: first word maps to line-relative zero");
            Eq(spicySpans[0].To, 0.6f, "Spicy API karaoke: first word source end normalized correctly");
            Eq(IslandRenderer.WordReveal(0.3f, spicySpans[0]), 0.5f,
               "Spicy API karaoke: source word animates halfway through its source timing");
            Eq(IslandRenderer.WordReveal(0.6f, spicySpans[1]), 0f,
               "Spicy API karaoke: following word stays dim at its boundary");
            Eq(Math.Round(IslandRenderer.WordReveal(0.9f, spicySpans[1]), 2), 0.75,
               "Spicy API karaoke: final word uses its actual cue end, not a stretched endpoint");
            Eq(SkiaMode.WordKaraokeProgressAt(spicyLines[0].Time + TimeSpan.FromMilliseconds(300),
                  (spicyLines[0].Time, spicyLines[0].End!.Value), spicySpans), 0.3f,
               "Spicy API karaoke: absolute API time maps to relative line playhead");
            Eq(IslandRenderer.LineGlowAt(SkiaMode.WordKaraokeProgressAt(
                   spicyLines[0].Time + TimeSpan.FromMilliseconds(500),
                   (spicyLines[0].Time, spicyLines[0].End!.Value), spicySpans)), 1f,
               "Spicy API karaoke: line glow peaks at actual source midpoint");
        }
        using (var creditDoc = System.Text.Json.JsonDocument.Parse("""
            {"UploadAttribution":{"Uploader":{"username":"sync-maker","url":"spicylyrics.org/uid/123"},"Maker":{"username":"author","url":"https://spicylyrics.org/uid/456"}}}
            """))
        {
            string credit = SpicyLyricsProvider.FormatAttribution("spicy_lyrics", creditDoc.RootElement);
            Check(credit.Contains("Spicy Lyrics community sync", StringComparison.Ordinal) &&
                  credit.Contains("uploaded by sync-maker", StringComparison.Ordinal) &&
                  credit.Contains("made by author", StringComparison.Ordinal) &&
                  credit.Contains("https://spicylyrics.org/uid/123", StringComparison.Ordinal),
                  "Spicy API: provider and community attribution retained");
            Eq(SpicyLyricsProvider.FormatAttribution("apple_music", creditDoc.RootElement), "Apple Music",
               "Spicy API: commercial provider attribution");
            var syncedFrame = new IslandFrame { Surface = Surface.Lyrics, LyricsKind = LyricsKind.Synced,
                Lines = new List<string> { "hello world" }, LyricIndex = 0, LyricsCredit = credit };
            Check(IslandRenderer.ContainsLyricsCredit(syncedFrame), "Spicy API: synced lyric frame exposes source credit to renderer");
            Check(!IslandRenderer.ContainsLyricsCredit(new IslandFrame { LyricsKind = LyricsKind.Synced }),
                  "Spicy API: no empty synced-source credit is rendered");
            var plainFrame = new IslandFrame { Surface = Surface.Lyrics, LyricsKind = LyricsKind.Plain,
                LyricsCredit = credit };
            Check(!IslandRenderer.ContainsLyricsCredit(plainFrame),
                  "Spicy API: synced-source footer is not drawn for plain lyrics");
        }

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

        // ---- IslandTiming: offsets, drift bleed, projection, sliders ---------
        Eq(IslandTiming.ResolveOffsetMs(250, null), 250, "timing: global offset alone");
        Eq(IslandTiming.ResolveOffsetMs(350, 150), 500, "timing: per-track nudge adds to global");
        Eq(IslandTiming.ResolveOffsetMs(-400, -300), -700, "timing: negative nudges add");
        Eq(IslandTiming.ResolveOffsetMs(4800, 900), 5000, "timing: effective offset clamps high");
        Eq(IslandTiming.ResolveOffsetMs(-4800, -900), -5000, "timing: effective offset clamps low");
        Eq(IslandTiming.ResolveOffsetMs(250, 0), 250, "timing: zero track nudge is inert");

        Eq(IslandTiming.DriftBleedStep(100, 0), 0d, "timing: zero dt bleeds nothing");
        Eq(Math.Round(IslandTiming.DriftBleedStep(100, 0.30), 3), 63.212,
           "timing: drift bleeds by 1-e^-1 over 300ms");
        Check(IslandTiming.DriftBleedStep(-100, 0.016) < 0, "timing: negative drift bleeds negative");
        Check(IslandTiming.DriftBleedStep(100, 0.016) > 0 && IslandTiming.DriftBleedStep(100, 0.016) < 100,
              "timing: partial bleed is bounded by the pending drift");
        Check(IslandTiming.DriftBleedStep(100, 100) is > 99 and <= 100,
              "timing: long frame leaves only the tail");

        Eq(IslandTiming.Project(TimeSpan.FromSeconds(10), 5, true, 7), TimeSpan.FromSeconds(12),
           "timing: playing clock projects from its anchor");
        Eq(IslandTiming.Project(TimeSpan.FromSeconds(10), 5, false, 7), TimeSpan.FromSeconds(10),
           "timing: paused clock stays on its anchor");
        Eq(IslandTiming.Project(TimeSpan.FromSeconds(10), 0, true, 7), TimeSpan.FromSeconds(10),
           "timing: unanchored clock does not project");
        Eq(IslandTiming.Project(TimeSpan.FromSeconds(10), 9, true, 7), TimeSpan.FromSeconds(10),
           "timing: stale anchor never projects backward");

        Eq(IslandTiming.SliderFraction(10, 10, 100, 5), 0f, "slider: left knob maps to 0");
        Eq(IslandTiming.SliderFraction(105, 10, 100, 5), 1f, "slider: right knob maps to 1");
        Eq(IslandTiming.SliderFraction(60, 10, 100, 5), 0.5f, "slider: midpoint maps to 0.5");
        Eq(IslandTiming.SliderFraction(-100, 10, 100, 5), 0f, "slider: drag past left clamps");
        Eq(IslandTiming.SliderFraction(999, 10, 100, 5), 1f, "slider: drag past right clamps");
        Eq(IslandTiming.SliderFraction(50, 10, 8, 5), 0f, "slider: degenerate track yields 0");
        Eq(IslandTiming.SliderValue(0, 0.8, 1.4, 0.05), 0.8, "slider: scale min");
        Eq(IslandTiming.SliderValue(1, 0.8, 1.4, 0.05), 1.4, "slider: scale max");
        Eq(Math.Round(IslandTiming.SliderValue(0.5, 0.8, 1.4, 0.05), 2), 1.10, "slider: scale midpoint snaps to step");
        Eq(Math.Round(IslandTiming.SliderValue(0.5, 0.4, 1.0, 0.05), 2), 0.70, "slider: opacity midpoint snaps to step");
        Eq(Math.Round(IslandTiming.SliderValue(0.33, 0.4, 1.0, 0.05), 2), 0.60, "slider: opacity quantises to 0.05");

        // ---- wheel volume, idle cadence, visualizer cycling -----------------
        Eq(Math.Round(IslandTiming.WheelVolume(0.5f, 120), 3), 0.54, "wheel: one notch up adds 4%");
        Eq(Math.Round(IslandTiming.WheelVolume(0.5f, -120), 3), 0.46, "wheel: one notch down removes 4%");
        Eq(IslandTiming.WheelVolume(0.98f, 120), 1f, "wheel: volume clamps at max");
        Eq(IslandTiming.WheelVolume(0.02f, -120), 0f, "wheel: volume clamps at min");
        Eq(IslandTiming.WheelVolume(0.5f, 0), 0.5f, "wheel: zero delta leaves volume unchanged");
        Check(IslandTiming.WheelVolume(0.5f, 60) > 0.5f && IslandTiming.WheelVolume(0.5f, 60) < 0.54f,
              "wheel: high-resolution partial delta scales proportionally");

        Eq(IslandTiming.FrameIntervalMs(false, true, false), IslandTiming.IdleFrameMs,
           "cadence: paused, settled and untouched takes the idle tick");
        Eq(IslandTiming.FrameIntervalMs(true, true, false), IslandTiming.FastFrameMs,
           "cadence: playing stays on the fast tick");
        Eq(IslandTiming.FrameIntervalMs(false, false, false), IslandTiming.FastFrameMs,
           "cadence: an unsettled spring stays on the fast tick");
        Eq(IslandTiming.FrameIntervalMs(false, true, true), IslandTiming.FastFrameMs,
           "cadence: interaction stays on the fast tick");
        Eq(IslandTiming.FastFrameMs, 8, "cadence: fast tick is 8 ms");
        Eq(IslandTiming.IdleFrameMs, 50, "cadence: idle tick is 50 ms");

        Eq(IslandTiming.NextVisualizerStyle(VisualizerStyle.Bars), VisualizerStyle.Dots,
           "visualizer cycle: Bars -> Dots");
        Eq(IslandTiming.NextVisualizerStyle(VisualizerStyle.Dots), VisualizerStyle.Pulse,
           "visualizer cycle: Dots -> Pulse");
        Eq(IslandTiming.NextVisualizerStyle(VisualizerStyle.Pulse), VisualizerStyle.Bars,
           "visualizer cycle: Pulse -> Bars");

        // ---- lyrics cache --------------------------------------------------
        var baseQ = new LyricsQuery("Hello World", "Artist", "Album", TimeSpan.FromSeconds(180.2), "sp1");
        var sameQ = new LyricsQuery("  hello world ", "ARTIST", " album ", TimeSpan.FromSeconds(179.8), "SP1");
        Eq(LyricsCache.KeyOf(baseQ, LyricsSource.Auto), LyricsCache.KeyOf(sameQ, LyricsSource.Auto),
           "cache: key normalizes case, whitespace and rounded duration");
        Check(LyricsCache.KeyOf(baseQ, LyricsSource.Auto) != LyricsCache.KeyOf(baseQ, LyricsSource.Lrclib),
              "cache: key includes the source");
        Check(LyricsCache.KeyOf(baseQ, LyricsSource.Auto) !=
              LyricsCache.KeyOf(baseQ with { SourceId = "sp2" }, LyricsSource.Auto),
              "cache: key includes the source id");
        Check(LyricsCache.KeyOf(baseQ, LyricsSource.Auto) !=
              LyricsCache.KeyOf(baseQ with { Duration = TimeSpan.FromSeconds(200) }, LyricsSource.Auto),
              "cache: key includes duration");

        var cache = new LyricsCache();
        var synced = new LyricsResult(LyricsKind.Synced, new[] { new LrcLine(TimeSpan.Zero, "hi") }, null);
        long t0 = 1_000_000;
        cache.Set("hit", synced, t0);
        Check(cache.TryGet("hit", t0 + 1000, out var gotHit) && ReferenceEquals(gotHit, synced),
              "cache: hit returns the stored result inside its TTL");
        Check(cache.TryGet("hit", t0 + LyricsCache.HitTtlMs - 1, out _),
              "cache: hit still valid just before 24h");
        Check(!cache.TryGet("hit", t0 + LyricsCache.HitTtlMs + 1, out _),
              "cache: hit expires after 24h");
        Check(cache.Count == 0, "cache: expired entry removed on lookup");

        cache.Set("miss", LyricsResult.NotFound, t0);
        Check(cache.TryGet("miss", t0 + LyricsCache.MissTtlMs - 1, out var gotMiss) &&
              gotMiss == LyricsResult.NotFound, "cache: miss cached for retry window");
        Check(!cache.TryGet("miss", t0 + LyricsCache.MissTtlMs + 1, out _),
              "cache: miss expires after 10 minutes");

        var lru = new LyricsCache();
        for (int i = 0; i < LyricsCache.Capacity; i++) lru.Set($"k{i}", synced, t0 + i);
        Check(lru.TryGet("k0", t0 + 500, out _), "cache: oldest entry reachable before overflow");
        lru.Set("overflow", synced, t0 + 600);
        Eq(lru.Count, LyricsCache.Capacity, "cache: capacity stays fixed on overflow");
        Check(lru.TryGet("k0", t0 + 601, out _), "cache: recently touched entry survives overflow");
        Check(!lru.TryGet("k1", t0 + 601, out _), "cache: least recently used entry evicted");
        Check(lru.TryGet("overflow", t0 + 601, out _), "cache: new entry stored on overflow");
        lru.Clear();
        Eq(lru.Count, 0, "cache: clear empties the table");

        // ---- updater checksum verification ---------------------------------
        const string abcSha = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        string sums = $"{abcSha.ToUpperInvariant()}  FloatIsland.Setup.exe\r\n" +
                      "0000000000000000000000000000000000000000000000000000000000000000  FloatIsland-win-x64.zip\r\n";
        Eq(UpdateService.ParseSumsFor(sums, "FloatIsland.Setup.exe"), abcSha,
           "update: SHA256SUMS line matches asset and lowercases digest");
        Eq(UpdateService.ParseSumsFor(sums, "floatisland.setup.exe"), abcSha,
           "update: SHA256SUMS filename match is case-insensitive");
        Eq(UpdateService.ParseSumsFor(sums, "FloatIsland-win-x64.zip"), new string('0', 64),
           "update: picks the requested asset among several lines");
        Eq(UpdateService.ParseSumsFor(sums, "other.exe"), null,
           "update: missing asset yields null (refused)");
        Eq(UpdateService.ParseSumsFor($"{abcSha} *FloatIsland.Setup.exe\n", "FloatIsland.Setup.exe"), abcSha,
           "update: binary-mode * marker accepted");
        Eq(UpdateService.ParseSumsFor("nothex  FloatIsland.Setup.exe\n", "FloatIsland.Setup.exe"), null,
           "update: malformed digest rejected");
        Eq(UpdateService.ParseSumsFor("abc  FloatIsland.Setup.exe\n", "FloatIsland.Setup.exe"), null,
           "update: short digest rejected");
        Eq(UpdateService.ParseSumsFor("", "FloatIsland.Setup.exe"), null, "update: empty sums yields null");

        string hashFile = Path.Combine(Path.GetTempPath(), $"fi-sha-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllText(hashFile, "abc");
            Eq(UpdateService.Sha256HexAsync(hashFile, CancellationToken.None).GetAwaiter().GetResult(), abcSha,
               "update: file SHA-256 matches known vector");
        }
        finally { try { File.Delete(hashFile); } catch { } }

        Eq(UpdateService.PercentOf(0, 1000), 0, "update: progress starts at 0%");
        Eq(UpdateService.PercentOf(500, 1000), 50, "update: progress reports halfway");
        Eq(UpdateService.PercentOf(1000, 1000), 100, "update: progress reaches 100%");
        Eq(UpdateService.PercentOf(1500, 1000), 100, "update: overshoot clamps at 100%");
        Eq(UpdateService.PercentOf(10, 0), -1, "update: unknown total is indeterminate");
        Eq(UpdateService.PercentOf(10, -1), -1, "update: negative total is indeterminate");
        Eq(UpdateService.PercentOf(1, 1000), 0, "update: below one percent floors at 0");

        Check(UpdateService.IsVersionSkipped(new Version(2, 2, 22), "2.2.22"),
              "update skip: exact version is skipped");
        Check(UpdateService.IsVersionSkipped(new Version(2, 2, 22), "v2.2.22"),
              "update skip: leading v is accepted");
        Check(UpdateService.IsVersionSkipped(new Version(2, 2, 22), " 2.2.23 "),
              "update skip: skipping a newer version also skips older offers");
        Check(!UpdateService.IsVersionSkipped(new Version(2, 2, 23), "2.2.22"),
              "update skip: a newer release than the skipped one is offered again");
        Check(!UpdateService.IsVersionSkipped(new Version(2, 2, 22), ""),
              "update skip: empty stored version skips nothing");
        Check(!UpdateService.IsVersionSkipped(new Version(2, 2, 22), null),
              "update skip: null stored version skips nothing");
        Check(!UpdateService.IsVersionSkipped(new Version(2, 2, 22), "not-a-version"),
              "update skip: malformed stored version is ignored");

        // ---- AMLL sheet cache path + local listing cache -------------------
        string ttmlCacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloatIsland", "cache", "ttml");
        string cacheRootPrefix = Path.GetFullPath(ttmlCacheRoot).TrimEnd(Path.DirectorySeparatorChar)
                                 + Path.DirectorySeparatorChar;
        string p1 = AmllTtmlProvider.SheetCachePath("raw-lyrics/a.ttml");
        string p2 = AmllTtmlProvider.SheetCachePath("../../../etc/passwd");
        Check(Path.GetFullPath(p1).StartsWith(cacheRootPrefix, StringComparison.OrdinalIgnoreCase),
              "amll cache: sheet path stays under the ttml cache directory");
        Check(Path.GetFullPath(p2).StartsWith(cacheRootPrefix, StringComparison.OrdinalIgnoreCase),
              "amll cache: traversal-shaped sheet name is hashed into the cache directory");
        Check(p1.EndsWith(".ttml", StringComparison.Ordinal) && p1 != p2,
              "amll cache: distinct sheets get distinct hashed names");
        Eq(AmllTtmlProvider.SheetCachePath("raw-lyrics/a.ttml"), p1, "amll cache: sheet path is deterministic");

        string dirLrc = Path.Combine(Path.GetTempPath(), $"fi-lrc-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dirLrc);
            File.WriteAllText(Path.Combine(dirLrc, "Song One.lrc"), "[00:01.00] hi");
            var first = LocalLrcProvider.ListFiles(dirLrc, "*.lrc");
            Eq(first.Length, 1, "local lyrics: directory listing finds the lrc file");
            File.WriteAllText(Path.Combine(dirLrc, "Song Two.lrc"), "[00:02.00] yo");
            var second = LocalLrcProvider.ListFiles(dirLrc, "*.lrc");
            Eq(second.Length, 1, "local lyrics: listing cache serves repeats inside the TTL");
        }
        finally { try { Directory.Delete(dirLrc, true); } catch { } }

        // ---- click-through around the island -------------------------------
        // A layered window hit-tests by its alpha channel, so the shadow/glow halo (alpha > 0)
        // used to swallow clicks aimed at the app underneath. The window stays interactive only
        // while the pointer is over the body (or a drag is in progress).
        Check(!OverlayWindow.WantsClickThrough(dragging: false, insideBody: true),
              "click-through: pointer on the body keeps the window interactive");
        Check(OverlayWindow.WantsClickThrough(dragging: false, insideBody: false),
              "click-through: pointer in the shadow/glow halo lets clicks through");
        Check(!OverlayWindow.WantsClickThrough(dragging: true, insideBody: false),
              "click-through: an active drag keeps the window interactive");

        var pointerIn = OverlayWindow.ClientPoint(1100, 40, left: 1000, top: 0, width: 720, height: 240);
        Check(pointerIn.InWindow && pointerIn.X == 100 && pointerIn.Y == 40,
              "click-through: screen pointer maps into client pixels");
        var pointerLeft = OverlayWindow.ClientPoint(999, 40, left: 1000, top: 0, width: 720, height: 240);
        Check(!pointerLeft.InWindow && pointerLeft.X == -1,
              "click-through: pointer left of the window is outside");
        var pointerBelow = OverlayWindow.ClientPoint(1100, 240, left: 1000, top: 0, width: 720, height: 240);
        Check(!pointerBelow.InWindow, "click-through: pointer below the window is outside");
        var pointerRight = OverlayWindow.ClientPoint(1720, 40, left: 1000, top: 0, width: 720, height: 240);
        Check(!pointerRight.InWindow, "click-through: pointer on the far edge is outside");

        // ---- wheel delta + per-monitor fullscreen gating --------------------
        Eq(OverlayWindow.WheelDelta(120L << 16), 120, "wheel: positive notch delta decodes");
        Eq(OverlayWindow.WheelDelta(0xFF880000L), -120, "wheel: negative notch delta decodes sign-extended");
        Eq(OverlayWindow.WheelDelta(0), 0, "wheel: zero delta decodes to zero");

        Check(!OverlayWindow.ShouldHideForForeground(new IntPtr(1), new IntPtr(2), true),
              "fullscreen: foreground on another monitor does not hide the island");
        Check(OverlayWindow.ShouldHideForForeground(new IntPtr(1), new IntPtr(1), true),
              "fullscreen: same-monitor full coverage hides the island");
        Check(!OverlayWindow.ShouldHideForForeground(new IntPtr(1), new IntPtr(1), false),
              "fullscreen: same-monitor windowed app does not hide the island");
        Check(!OverlayWindow.ShouldHideForForeground(IntPtr.Zero, new IntPtr(1), true),
              "fullscreen: missing monitor handle never hides");
        Check(OverlayWindow.CoversMonitor(0, 0, 1920, 1080, 0, 0, 1920, 1080),
              "fullscreen: exact monitor rect counts as covering");
        Check(OverlayWindow.CoversMonitor(-2, -2, 1922, 1082, 0, 0, 1920, 1080),
              "fullscreen: 2px borderless slack still counts");
        Check(!OverlayWindow.CoversMonitor(100, 0, 1920, 1080, 0, 0, 1920, 1080),
              "fullscreen: a partial strip does not cover the monitor");
        Check(!OverlayWindow.CoversMonitor(0, 0, 1920, 900, 0, 0, 1920, 1080),
              "fullscreen: windowed height does not cover the monitor");

        // ---- Spotify session matching -------------------------------------
        Check(TrackInfo.IsSpotifyApp("Spotify.exe"), "spotify: Spotify.exe");
        Check(TrackInfo.IsSpotifyApp("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"), "spotify: package AUMID");
        Check(!TrackInfo.IsSpotifyApp("chrome.exe"), "spotify: reject chrome");
        Check(!TrackInfo.IsSpotifyApp(null), "spotify: reject null");

        // ---- v2.2.23 settings, localization, anchor, hotkeys ---------------
        var v23 = new AppSettings
        {
            UiLanguage = (UiLanguage)99,
            MediaSource = (MediaSource)99,
            HotkeyModifier = (HotkeyModifier)99,
            IslandAnchor = (IslandAnchor)99,
            HorizontalOffset = 9999,
        };
        SettingsManager.NormalizeForTest(v23);
        Eq(v23.UiLanguage, UiLanguage.System, "settings: invalid language defaults to System");
        Eq(v23.MediaSource, MediaSource.Spotify, "settings: invalid player source defaults to Spotify");
        Eq(v23.HotkeyModifier, HotkeyModifier.CtrlAlt, "settings: invalid hotkey modifier defaults to Ctrl+Alt");
        Eq(v23.IslandAnchor, IslandAnchor.Center, "settings: invalid anchor defaults to Center");
        Eq(v23.HorizontalOffset, 400, "settings: horizontal offset clamps high");
        var v23neg = new AppSettings { HorizontalOffset = -9999 };
        SettingsManager.NormalizeForTest(v23neg);
        Eq(v23neg.HorizontalOffset, -400, "settings: horizontal offset clamps low");

        Eq(SettingsManager.NudgeHorizontalOffset(0, 1), 20, "offset: + chip moves 20 DIP");
        Eq(SettingsManager.NudgeHorizontalOffset(0, -1), -20, "offset: - chip moves -20 DIP");
        Eq(SettingsManager.NudgeHorizontalOffset(390, 1), 400, "offset: + chip clamps at +400 DIP");
        Eq(SettingsManager.NudgeHorizontalOffset(-390, -1), -400, "offset: - chip clamps at -400 DIP");

        Eq(Strings.Resolve(UiLanguage.System, "id"), UiLanguage.Indonesian,
           "strings: System + id resolves Indonesian");
        Eq(Strings.Resolve(UiLanguage.System, "en"), UiLanguage.English,
           "strings: System + en resolves English");
        Eq(Strings.Resolve(UiLanguage.English, "id"), UiLanguage.English,
           "strings: explicit English ignores the OS language");
        Eq(Strings.Resolve(UiLanguage.Indonesian, "en"), UiLanguage.Indonesian,
           "strings: explicit Indonesian ignores the OS language");
        Strings.Configure(UiLanguage.English);
        Eq(Strings.Resolved, UiLanguage.English, "strings: Configure applies English");
        Eq(Strings.T("Settings"), "Settings", "strings: English returns the canonical label");
        Eq(Strings.T("Settings", "Pengaturan"), "Settings", "strings: two-literal picker follows English");
        Strings.Configure(UiLanguage.Indonesian);
        Eq(Strings.Resolved, UiLanguage.Indonesian, "strings: Configure applies Indonesian");
        Check(Strings.IsIndonesian, "strings: IsIndonesian follows the resolved language");
        Eq(Strings.T("Settings"), "Pengaturan", "strings: Indonesian translates a known label");
        Eq(Strings.T("unknown-key"), "unknown-key", "strings: unknown key falls back to English");
        Eq(Strings.T("Settings", "Pengaturan"), "Pengaturan", "strings: two-literal picker follows Indonesian");
        Strings.Configure(UiLanguage.English);
        Eq(Strings.T("Settings"), "Settings", "strings: English restored after the Indonesian pass");

        Eq(OverlayWindow.AnchorX(0, 1920, 720, IslandAnchor.Center, 0), 600,
           "anchor: centre sits in the middle of the work area");
        Eq(OverlayWindow.AnchorX(0, 1920, 720, IslandAnchor.Left, 0), 0,
           "anchor: left pins to the work-area left edge");
        Eq(OverlayWindow.AnchorX(0, 1920, 720, IslandAnchor.Right, 0), 1200,
           "anchor: right pins to the work-area right edge");
        Eq(OverlayWindow.AnchorX(0, 1920, 720, IslandAnchor.Center, 40), 640,
           "anchor: horizontal offset shifts right");
        Eq(OverlayWindow.AnchorX(0, 1920, 720, IslandAnchor.Center, -9999), 0,
           "anchor: offset clamps to the work-area left edge");
        Eq(OverlayWindow.AnchorX(0, 1920, 720, IslandAnchor.Center, 9999), 1200,
           "anchor: offset clamps to the work-area right edge");

        uint modCtrlAlt = OverlayWindow.ModifiersFor(HotkeyModifier.CtrlAlt);
        uint modCtrlShift = OverlayWindow.ModifiersFor(HotkeyModifier.CtrlShift);
        Check((modCtrlAlt & 0x0002) != 0 && (modCtrlAlt & 0x0001) != 0,
              "hotkeys: Ctrl+Alt carries MOD_CONTROL | MOD_ALT");
        Check((modCtrlShift & 0x0002) != 0 && (modCtrlShift & 0x0004) != 0,
              "hotkeys: Ctrl+Shift carries MOD_CONTROL | MOD_SHIFT");
        Check(modCtrlAlt != modCtrlShift, "hotkeys: the two modifier pairs differ");

        Eq(IslandTiming.WheelNudgeMs(0), 0, "timing wheel: zero delta yields no nudge");
        Eq(IslandTiming.WheelNudgeMs(120), 100, "timing wheel: one notch later = +100 ms");
        Eq(IslandTiming.WheelNudgeMs(-120), -100, "timing wheel: one notch earlier = -100 ms");
        Eq(IslandTiming.WheelNudgeMs(240), 200, "timing wheel: two notches = +200 ms");
        Eq(IslandTiming.WheelNudgeMs(-360), -300, "timing wheel: three notches earlier = -300 ms");
        Eq(IslandTiming.NudgeOffset(4950, 100), 5000, "timing nudge: clamps at +5 s");
        Eq(IslandTiming.NudgeOffset(-4950, -100), -5000, "timing nudge: clamps at -5 s");
        Eq(IslandTiming.NudgeOffset(0, -100), -100, "timing nudge: negative step from zero");

        Eq(IslandTiming.NextEnum(UiLanguage.System), UiLanguage.English,
           "enum cycle: System -> English");
        Eq(IslandTiming.NextEnum(UiLanguage.Indonesian), UiLanguage.System,
           "enum cycle: Indonesian wraps to System");
        Eq(IslandTiming.NextEnum(MediaSource.Spotify), MediaSource.AnyPlayer,
           "enum cycle: Spotify -> Any player");
        Eq(IslandTiming.NextEnum(MediaSource.AnyPlayer), MediaSource.Spotify,
           "enum cycle: Any player wraps to Spotify");
        Eq(IslandTiming.NextEnum(HotkeyModifier.CtrlAlt), HotkeyModifier.CtrlShift,
           "enum cycle: Ctrl+Alt -> Ctrl+Shift");
        Eq(IslandTiming.NextEnum(HotkeyModifier.CtrlShift), HotkeyModifier.CtrlAlt,
           "enum cycle: Ctrl+Shift wraps to Ctrl+Alt");
        Eq(IslandTiming.NextEnum(IslandAnchor.Center), IslandAnchor.Left,
           "enum cycle: Center -> Left");
        Eq(IslandTiming.NextEnum(IslandAnchor.Left), IslandAnchor.Right,
           "enum cycle: Left -> Right");
        Eq(IslandTiming.NextEnum(IslandAnchor.Right), IslandAnchor.Center,
           "enum cycle: Right wraps to Center");

        Eq(IslandRenderer.LanguageLabel(UiLanguage.System), "System", "settings: System language label");
        Eq(IslandRenderer.LanguageLabel(UiLanguage.English), "English", "settings: English language label");
        Eq(IslandRenderer.LanguageLabel(UiLanguage.Indonesian), "Indonesian", "settings: Indonesian language label");
        Eq(IslandRenderer.MediaSourceLabel(MediaSource.Spotify), "Spotify only", "settings: Spotify-only label");
        Eq(IslandRenderer.MediaSourceLabel(MediaSource.AnyPlayer), "Any player", "settings: any-player label");
        Eq(IslandRenderer.AnchorLabel(IslandAnchor.Center), "Center", "settings: center anchor label");
        Eq(IslandRenderer.AnchorLabel(IslandAnchor.Left), "Left", "settings: left anchor label");
        Eq(IslandRenderer.AnchorLabel(IslandAnchor.Right), "Right", "settings: right anchor label");
        Eq(IslandRenderer.HotkeyModifierLabel(HotkeyModifier.CtrlAlt), "Ctrl+Alt",
           "settings: Ctrl+Alt modifier label");
        Eq(IslandRenderer.HotkeyModifierLabel(HotkeyModifier.CtrlShift), "Ctrl+Shift",
           "settings: Ctrl+Shift modifier label");

        Eq(IslandRenderer.NoPlayerLabel(MediaSource.Spotify), "Spotify isn't running \u2014 Open",
           "collapsed: no-player Spotify prompt");
        Eq(IslandRenderer.NoPlayerLabel(MediaSource.AnyPlayer), "No media player \u2014 Retry",
           "collapsed: no-player any-player prompt");
        Eq(IslandRenderer.WaitingLabel(MediaSource.Spotify), "Waiting for Spotify\u2026",
           "collapsed: waiting Spotify fallback");
        Eq(IslandRenderer.WaitingLabel(MediaSource.AnyPlayer), "Waiting for a player\u2026",
           "collapsed: waiting any-player fallback");
        Eq(IslandRenderer.OffsetDipLabel(0), "0 dip", "settings: zero horizontal offset label");
        Eq(IslandRenderer.OffsetDipLabel(20), "+20 dip", "settings: positive horizontal offset label");
        Eq(IslandRenderer.OffsetDipLabel(-40), "\u221240 dip", "settings: negative horizontal offset label");
        Eq(IslandRenderer.SyncOsdText(0), "0 ms", "sync OSD: zero offset text");
        Eq(IslandRenderer.SyncOsdText(300), "+300 ms", "sync OSD: positive offset text");
        Eq(IslandRenderer.SyncOsdText(-250), "\u2212250 ms", "sync OSD: negative offset text");

        // ---- any-player session selection ----------------------------------
        Eq(SMTCManager.SelectSessionIndex(Array.Empty<SMTCManager.SessionCandidate>(), MediaSource.Spotify), -1,
           "smtc: empty session list yields none");
        var sChrome = new[] { new SMTCManager.SessionCandidate("chrome.exe", false, true, false) };
        Eq(SMTCManager.SelectSessionIndex(sChrome, MediaSource.Spotify), -1,
           "smtc: Spotify mode rejects a non-Spotify session");
        Eq(SMTCManager.SelectSessionIndex(sChrome, MediaSource.AnyPlayer), 0,
           "smtc: any-player mode accepts any playing session");
        var sSpot = new[]
        {
            new SMTCManager.SessionCandidate("chrome.exe", false, true, false),
            new SMTCManager.SessionCandidate("Spotify.exe", true, false, false),
        };
        Eq(SMTCManager.SelectSessionIndex(sSpot, MediaSource.Spotify), 1,
           "smtc: Spotify mode picks the Spotify session");
        var sTie = new[]
        {
            new SMTCManager.SessionCandidate("chrome.exe", false, true, true),
            new SMTCManager.SessionCandidate("Spotify.exe", true, true, false),
        };
        Eq(SMTCManager.SelectSessionIndex(sTie, MediaSource.AnyPlayer), 1,
           "smtc: playing tie prefers Spotify");
        var sPausedVsPlaying = new[]
        {
            new SMTCManager.SessionCandidate("chrome.exe", false, false, true),
            new SMTCManager.SessionCandidate("vlc.exe", false, true, false),
        };
        Eq(SMTCManager.SelectSessionIndex(sPausedVsPlaying, MediaSource.AnyPlayer), 1,
           "smtc: a paused current session loses to a playing one");
        var sCurrent = new[]
        {
            new SMTCManager.SessionCandidate("vlc.exe", false, false, false),
            new SMTCManager.SessionCandidate("chrome.exe", false, false, true),
        };
        Eq(SMTCManager.SelectSessionIndex(sCurrent, MediaSource.AnyPlayer), 1,
           "smtc: nobody playing falls back to the current session");
        var sIdle = new[]
        {
            new SMTCManager.SessionCandidate("vlc.exe", false, false, false),
            new SMTCManager.SessionCandidate("Spotify.exe", true, false, false),
        };
        Eq(SMTCManager.SelectSessionIndex(sIdle, MediaSource.AnyPlayer), 1,
           "smtc: idle sessions fall back to Spotify");

        // ---- support diagnostics block -------------------------------------
        Strings.Configure(UiLanguage.English);
        var diagSettings = new AppSettings
        {
            UiLanguage = UiLanguage.English,
            MediaSource = MediaSource.AnyPlayer,
            HotkeyModifier = HotkeyModifier.CtrlShift,
            IslandAnchor = IslandAnchor.Right,
            HorizontalOffset = 40,
            PeekOnStartup = false,
        };
        string report = SupportReport.Build("2.2.23", "Windows 11", diagSettings, true, false, null,
            @"C:\logs\floatisland.log", @"C:\Program Files\FloatIsland");
        Check(report.Contains("version: 2.2.23"), "support report: carries the version");
        Check(report.Contains("player source: Any player"), "support report: names the player source");
        Check(report.Contains("session active: True"), "support report: records session state");
        Check(report.Contains("spotify process: not running"), "support report: records Spotify process state");
        Check(report.Contains("audio output: (default)"), "support report: blank output device reads as default");
        Check(report.Contains("anchor: Right, h-offset: 40 dip"), "support report: carries anchor and offset");
        Check(report.Contains("hotkeys: Ctrl+Shift"), "support report: carries the hotkey modifier");
        Check(report.Contains("peek on startup: False"), "support report: carries the startup peek toggle");
        Check(report.Contains(@"C:\logs\floatisland.log"), "support report: includes the log path");
        Check(report.Contains(@"C:\Program Files\FloatIsland"), "support report: includes the running directory");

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
