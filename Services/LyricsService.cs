using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FloatIsland.Models;

namespace FloatIsland.Services;

public enum LyricsKind { None, Synced, Plain, Instrumental }

/// <summary>One word of a line. <see cref="Text"/> keeps whatever separator followed it in the
/// source, so a Japanese sheet with no spaces between its spans renders contiguous while an
/// English one still gets its spaces - the renderer never inserts one itself.
/// <see cref="End"/> is only populated by a word-timed source (TTML); everything else carries
/// a start and has its end inferred from the next word.</summary>
public sealed record LrcWord(string Text, TimeSpan Time, TimeSpan? End = null);

/// <summary>One lyric line. <see cref="Words"/> is populated when the sheet carries word
/// timing - TTML always, enhanced LRC (<c>&lt;mm:ss.xx&gt;</c>) when present. <see cref="End"/>
/// is set when the source states where the line stops sounding (TTML); LRC leaves it null and
/// the renderer estimates it.</summary>
public sealed record LrcLine(TimeSpan Time, string Text, IReadOnlyList<LrcWord>? Words = null,
                             TimeSpan? End = null);

/// <summary>A word placed inside its line, as a 0..1 fraction of the line's window.
/// <see cref="From"/> and <see cref="To"/> are what the renderer sweeps between.</summary>
public readonly record struct LyricWordSpan(string Text, float From, float To);

public sealed record LyricsQuery(string? Title, string? Artist, string? Album, TimeSpan Duration,
                                 string? SourceId = null);

public sealed record LyricsResult(LyricsKind Kind, IReadOnlyList<LrcLine>? Lines, string? Plain)
{
    public static readonly LyricsResult NotFound = new(LyricsKind.None, null, null);
    public static readonly LyricsResult Instrumental = new(LyricsKind.Instrumental, null, null);
}

/// <summary>
/// A source of lyrics. Implementations must only use legitimate/authorised
/// sources. The abstraction exists so a properly licensed provider (Musixmatch,
/// LyricFind, …) can be dropped in without touching the UI.
/// </summary>
public interface ILyricsProvider
{
    string Name { get; }
    Task<LyricsResult?> GetAsync(LyricsQuery query, CancellationToken ct);
}

/// <summary>
/// Orchestrates the configured lyrics providers. Never fabricates lyrics: when a
/// source is unavailable the caller gets <see cref="LyricsResult.NotFound"/>.
/// </summary>
public sealed class LyricsService : IDisposable
{
    private readonly LyricsCache _cache = new();

    public async Task<LyricsResult> GetAsync(LyricsQuery query, AppSettings settings, CancellationToken ct)
    {
        string cacheKey = LyricsCache.KeyOf(query, settings.LyricsSource);
        if (_cache.TryGet(cacheKey, Environment.TickCount64, out var cached) && cached != null)
        {
            Log.Debug($"Lyrics: '{query.Title}' cache hit → {cached.Kind}");
            return cached;
        }

        bool transportFailed = false;
        try
        {
            foreach (var provider in BuildChain(settings))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var result = await provider.GetAsync(query, ct);
                    if (result is { Kind: LyricsKind.Synced or LyricsKind.Plain or LyricsKind.Instrumental })
                    {
                        Log.Info($"Lyrics: '{query.Title}' via {provider.Name} → {result.Kind}");
                        _cache.Set(cacheKey, result, Environment.TickCount64);
                        return result;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    transportFailed = true;
                    Log.Warn($"Lyrics: {provider.Name}: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            transportFailed = true;
            Log.Warn($"Lyrics: {ex.Message}");
        }

        // Only a clean "no provider had it" is cached; a transport failure must be retried.
        if (!transportFailed)
            _cache.Set(cacheKey, LyricsResult.NotFound, Environment.TickCount64);
        return LyricsResult.NotFound;
    }

    private static IEnumerable<ILyricsProvider> BuildChain(AppSettings s)
    {
        switch (s.LyricsSource)
        {
            case LyricsSource.None:
                yield break;
            case LyricsSource.Local:
                yield return new LocalLrcProvider(s.LyricsFolder);
                yield break;
            case LyricsSource.Lrclib:
                yield return new LrclibProvider();
                yield break;
            case LyricsSource.Ttml:
                yield return new AmllTtmlProvider();
                yield break;
            case LyricsSource.Spicy:
                yield return new SpicyLyricsProvider();
                yield return new LyricsPlusProvider();
                yield break;
            default: // Auto - local files, Spicy Lyrics API, LyricsPlus (Apple/Musixmatch syllable sync), AMLL, then LRCLIB
                if (!string.IsNullOrWhiteSpace(s.LyricsFolder))
                    yield return new LocalLrcProvider(s.LyricsFolder);
                yield return new SpicyLyricsProvider();
                yield return new LyricsPlusProvider();
                yield return new AmllTtmlProvider();
                yield return new LrclibProvider();
                yield break;
        }
    }

    public void Dispose() => _cache.Clear();
}

/// <summary>Free, no-API-key community lyrics database (https://lrclib.net).</summary>
public sealed class LrclibProvider : ILyricsProvider
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    // LRCLIB is community data: some rows carry null (or string) numerics, so every
    // numeric field must be nullable or one malformed row kills the whole response.
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
    };

    public string Name => "LRCLIB";

    public async Task<LyricsResult?> GetAsync(LyricsQuery q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q.Title)) return null;

        var query = Uri.EscapeDataString($"{q.Title} {q.Artist}".Trim());
        var json = await Http.GetStringAsync($"https://lrclib.net/api/search?q={query}", ct);
        var candidates = JsonSerializer.Deserialize<List<LrcTrack>>(json, JsonOpts);
        if (candidates == null || candidates.Count == 0) return null;

        // Run time alone is not a fit test. LRCLIB carries community rows whose declared
        // duration matches the studio cut while their timestamps are keyed to a different
        // edit - the official video, an extended mix - so the first line lands on the vocal
        // and every line after it drifts. That is exactly "in sync at the start, slides off
        // later". Rank on run time *and* on where the sheet's own last timestamp falls.
        double target = q.Duration.TotalSeconds;
        LrcTrack? best = null;

        if (target > 0)
        {
            best = candidates
                .Where(c => (c.Duration ?? 0) > 0 && Math.Abs((c.Duration ?? 0) - target) <= 6)
                .OrderBy(c => FitScore(c.Duration, c.SyncedLyrics, target, c.Instrumental))
                .FirstOrDefault();
        }
        if (best == null && !string.IsNullOrWhiteSpace(q.Artist))
        {
            best = candidates
                .Where(c => c.ArtistName != null &&
                            c.ArtistName.Contains(q.Artist!, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => target > 0 ? FitScore(c.Duration, c.SyncedLyrics, target, c.Instrumental) : 0)
                .FirstOrDefault();
        }
        if (best == null)
            best = target > 0
                ? candidates.OrderBy(c => FitScore(c.Duration, c.SyncedLyrics, target, c.Instrumental)).First()
                : candidates[0];

        var detail = best.Id is > 0 ? await GetAsync(best.Id!.Value, ct) ?? best : best;
        if (detail.Instrumental) return LyricsResult.Instrumental;

        var synced = ParseLrc(detail.SyncedLyrics);
        if (synced.Count > 0)
        {
            double last = synced[^1].Time.TotalSeconds;
            // Last resort: every candidate available is timed for a longer edit. Stretching
            // the sheet onto the real run time is wrong in detail but tracks the vocal, where
            // leaving it alone is a guaranteed, growing offset.
            if (target > 0 && last > target * 1.08 && last > target + 6)
            {
                double k = target / last;
                synced = Stretch(synced, k);
                Log.Info($"LRCLIB: only sheet available ran to {last:F1}s on a {target:F1}s track " +
                         $"- stretched by {k:F3}x");
            }
            Log.Info($"LRCLIB: pick id={detail.Id} dur={(detail.Duration ?? 0):F0}s lines={synced.Count} " +
                     $"first={synced[0].Time:hh\\:mm\\:ss\\.ff} last={synced[^1].Time:hh\\:mm\\:ss\\.ff} " +
                     $"target={target:F1}s instrumental={detail.Instrumental}");
            return new LyricsResult(LyricsKind.Synced, synced, detail.PlainLyrics);
        }
        if (!string.IsNullOrWhiteSpace(detail.PlainLyrics))
            return new LyricsResult(LyricsKind.Plain, null, detail.PlainLyrics);
        return null;
    }

    /// <summary>How badly a search hit fits the playing track - lower is better. First term is
    /// the declared-duration error; second is how far the sheet's last timestamp overshoots
    /// the track. A sheet that simply ends early (outro, instrumental tail) is barely
    /// penalised; a sheet that keeps going past the end is what a lyrics sheet for a longer
    /// edit looks like, and playing it guarantees drift. Karaoke/instrumental rows carry a
    /// small constant penalty so a vocal sheet at roughly the same fit is preferred, while a
    /// genuinely instrumental track still resolves to its own row.</summary>
    internal static double FitScore(double? durationSec, string? syncedLyrics, double targetSec,
                                    bool instrumental = false)
    {
        double score = Math.Abs((durationSec ?? 0) - targetSec);
        if (instrumental) score += 8;

        var lines = ParseLrc(syncedLyrics);
        if (lines.Count < 2) return score;

        double over = lines[^1].Time.TotalSeconds - targetSec;
        if (over > 6) score += over * 3;                    // runs past the audio: wrong edit
        else if (over < -45) score += (-over - 45) * 0.25;  // stops far too early: probably too
        return score;
    }

    /// <summary>Scales every timestamp by <paramref name="k"/>. Used only when no correctly
    /// timed sheet exists for the track.</summary>
    internal static List<LrcLine> Stretch(List<LrcLine> lines, double k) =>
        lines.Select(l => l with
        {
            Time = TimeSpan.FromMilliseconds(l.Time.TotalMilliseconds * k),
            End = l.End is { } le ? TimeSpan.FromMilliseconds(le.TotalMilliseconds * k) : null,
            Words = l.Words?.Select(w => w with
            {
                Time = TimeSpan.FromMilliseconds(w.Time.TotalMilliseconds * k),
                End = w.End is { } we ? TimeSpan.FromMilliseconds(we.TotalMilliseconds * k) : null
            }).ToList()
        }).ToList();

    private static async Task<LrcTrack?> GetAsync(int id, CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync($"https://lrclib.net/api/get/{id}", ct);
            return JsonSerializer.Deserialize<LrcTrack>(json, JsonOpts);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Debug($"LRCLIB get: {ex.Message}"); return null; }
    }

    private sealed class LrcTrack
    {
        [JsonPropertyName("id")] public int? Id { get; set; }
        [JsonPropertyName("trackName")] public string? TrackName { get; set; }
        [JsonPropertyName("artistName")] public string? ArtistName { get; set; }
        [JsonPropertyName("duration")] public double? Duration { get; set; }
        [JsonPropertyName("instrumental")] public bool Instrumental { get; set; }
        [JsonPropertyName("plainLyrics")] public string? PlainLyrics { get; set; }
        [JsonPropertyName("syncedLyrics")] public string? SyncedLyrics { get; set; }
    }

    internal static List<LrcLine> ParseLrc(string? lrc)
    {
        var result = new List<LrcLine>();
        if (string.IsNullOrWhiteSpace(lrc)) return result;

        foreach (var raw in lrc.Split('\n'))
        {
            var matches = LrcTimeRx.Matches(raw);
            if (matches.Count == 0) continue;
            var body = LrcTimeRx.Replace(raw, string.Empty).Trim();
            if (body.Length == 0) continue;

            var words = ParseWords(body);
            var text = words.Count > 0 ? string.Concat(words.Select(w => w.Text)).Trim() : body;

            foreach (Match m in matches)
                result.Add(new LrcLine(TimeOf(m), text, words.Count > 0 ? words : null));
        }
        return result.OrderBy(l => l.Time).ToList();
    }

    // `[mm:ss.xx]` line tags and `<mm:ss.xx>` inline word tags. Both take `.` or `:` before the
    // fraction and 1-3 fractional digits (tenths / centiseconds / milliseconds).
    internal static readonly Regex LrcTimeRx = new(@"\[(\d{1,2}):(\d{2})(?:[.:](\d{1,3}))?\]");
    internal static readonly Regex LrcWordRx = new(@"<(\d{1,2}):(\d{2})(?:[.:](\d{1,3}))?>");

    private static TimeSpan TimeOf(Match m)
    {
        int min = int.Parse(m.Groups[1].Value);
        int sec = int.Parse(m.Groups[2].Value);
        int ms = 0;
        if (m.Groups[3].Success)
        {
            var frac = m.Groups[3].Value;
            ms = frac.Length switch { 1 => int.Parse(frac) * 100, 2 => int.Parse(frac) * 10, _ => int.Parse(frac) };
        }
        return new TimeSpan(0, 0, min, sec, ms);
    }

    /// <summary>Splits an enhanced-LRC body on its inline word timestamps. Returns an empty list
    /// when there are none, so a plain line is stored exactly as written. Each word keeps the
    /// whitespace that followed it in the source, which is what lets a space-free CJK line and a
    /// space-separated Latin one render from the same code path.</summary>
    internal static List<LrcWord> ParseWords(string body)
    {
        var words = new List<LrcWord>();
        var tags = LrcWordRx.Matches(body);
        if (tags.Count == 0) return words;

        // Anything before the first inline tag belongs to the line, not to a word.
        string lead = body[..tags[0].Index].TrimStart();
        for (int i = 0; i < tags.Count; i++)
        {
            int start = tags[i].Index + tags[i].Length;
            int end = i + 1 < tags.Count ? tags[i + 1].Index : body.Length;
            string w = body[start..end];
            if (w.Length == 0) continue;
            if (words.Count == 0 && lead.Length > 0) w = lead + w;
            words.Add(new LrcWord(w, TimeOf(tags[i])));
        }
        // a separator trailing the last word would widen it for nothing
        if (words.Count > 0) words[^1] = words[^1] with { Text = words[^1].Text.TrimEnd() };
        return words;
    }

    /// <summary>The point at which a line's last word stops sounding. A word-timed source (TTML)
    /// states it, and <paramref name="knownEnd"/> carries that: real word ends and a real line
    /// end. LRC carries line starts only, so the gap to the next line is all we have - and a long
    /// gap is an interlude, not a slow line. Estimating the end is what keeps the sweep from
    /// crawling across a 30 s break; the rest of the gap is where the interlude dots live.</summary>
    internal static TimeSpan WritableEnd(TimeSpan start, TimeSpan next, string text,
                                         TimeSpan? knownEnd = null, TimeSpan? lastWordStart = null)
    {
        if (knownEnd is { } stated && stated > start)
        {
            var end = stated;
            if (next > start + TimeSpan.FromMilliseconds(120) && end > next - TimeSpan.FromMilliseconds(120))
                end = next - TimeSpan.FromMilliseconds(120);
            return end > start ? end : stated;
        }

        var estimatedEnd = lastWordStart is { } last && last > start
            ? last + TimeSpan.FromMilliseconds(520)
            : start + TimeSpan.FromMilliseconds(420 + text.Count(c => !char.IsWhiteSpace(c)) * 110);
        var ceiling = next - TimeSpan.FromMilliseconds(120);
        if (next > start && estimatedEnd > ceiling) estimatedEnd = ceiling;
        if (estimatedEnd < start + TimeSpan.FromMilliseconds(400))
            estimatedEnd = start + TimeSpan.FromMilliseconds(400);
        return estimatedEnd;
    }

    /// <summary>Word placement across a line's window. Inline timestamps win; without them the
    /// only signal an LRC sheet carries is character count. A word's own end (TTML) takes
    /// precedence over the next word's start, which is what turns a held note into a hold
    /// instead of a linear fill.</summary>
    internal static List<LyricWordSpan> WordSpans(LrcLine line, TimeSpan start, TimeSpan end)
    {
        var spans = new List<LyricWordSpan>();
        double span = (end - start).TotalMilliseconds;
        if (span <= 1) return spans;

        var words = line.Words is { Count: > 0 } sourceWords
            ? sourceWords : EstimateWords(line.Text, start, end);
        for (int i = 0; i < words.Count; i++)
        {
            var wordStart = words[i].Time;
            // Some community sheets have stale or overlapping word endpoints. Keep their stated
            // start times, but clip each word to its own start and the next word/line boundary.
            var wordEnd = words[i].End is { } own && own > wordStart ? own
                        : i + 1 < words.Count ? words[i + 1].Time
                        : end;
            if (i + 1 < words.Count && wordEnd > words[i + 1].Time)
                wordEnd = words[i + 1].Time;
            if (wordEnd > end) wordEnd = end;
            if (wordEnd < wordStart) wordEnd = wordStart;

            float from01 = (float)Math.Clamp((wordStart - start).TotalMilliseconds / span, 0, 1);
            float to01 = (float)Math.Clamp((wordEnd - start).TotalMilliseconds / span, from01, 1);
            spans.Add(new LyricWordSpan(words[i].Text, from01, to01));
        }
        return spans;
    }

    /// <summary>Character-weighted guess at word timing: a word's width plus a constant for the
    /// breath after it is the whole model - LRC has nothing else to give. The trailing space goes
    /// into the word's own text so the layout does not need to know which source produced it.</summary>
    internal static List<LrcWord> EstimateWords(string text, TimeSpan start, TimeSpan end)
    {
        var words = new List<LrcWord>();
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return words;
        double span = Math.Max(1, (end - start).TotalMilliseconds);

        // Space-free scripts (Japanese, Chinese, Thai, etc.): a single space-less line would
        // otherwise collapse into one monolithic block. Split into smooth 2-character runs so
        // plain-LRC non-Latin lines still sweep smoothly across the line.
        if (parts.Length == 1 && parts[0].Length >= 4 && ContainsSpaceFreeScript(parts[0]))
        {
            string s = parts[0];
            var chunks = new List<string>();
            for (int i = 0; i < s.Length; i += 2)
                chunks.Add(s.Substring(i, Math.Min(2, s.Length - i)));
            double totalChars = s.Length;
            double accChars = 0;
            foreach (var ch in chunks)
            {
                words.Add(new LrcWord(ch, start + TimeSpan.FromMilliseconds(accChars / totalChars * span)));
                accChars += ch.Length;
            }
            return words;
        }

        double total = parts.Sum(p => p.Length + 1.6);
        double acc = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            words.Add(new LrcWord(i + 1 < parts.Length ? parts[i] + " " : parts[i],
                                  start + TimeSpan.FromMilliseconds(acc / total * span)));
            acc += parts[i].Length + 1.6;
        }
        return words;
    }

    private static bool ContainsSpaceFreeScript(string text)
    {
        foreach (char c in text)
        {
            if ((c >= '\u3040' && c <= '\u30FF') || // Hiragana & Katakana
                (c >= '\u4E00' && c <= '\u9FFF') || // CJK Unified Ideographs
                (c >= '\u0E00' && c <= '\u0E7F'))   // Thai
                return true;
        }
        return false;
    }
}

/// <summary>User-supplied .ttml / .lrc / .txt files from a local folder. A .ttml of the same
/// name wins: it is the only one of the three that carries word timing.</summary>
public sealed class LocalLrcProvider : ILyricsProvider
{
    private readonly string _folder;
    public LocalLrcProvider(string? folder) => _folder = folder ?? string.Empty;
    public string Name => "Local";

    // Directory listings cached for a minute per folder: each lookup scans three patterns
    // (.ttml, .lrc, .txt), and a large hand-curated folder re-scanned on every skip adds up.
    // A minute is short enough that a newly dropped .lrc still appears without a restart.
    private const long ListingTtlMs = 60_000;
    private static readonly object ListingGate = new();
    private static readonly Dictionary<string, (long AtMs, string[] Files)> Listings =
        new(StringComparer.OrdinalIgnoreCase);

    internal static string[] ListFiles(string folder, string pattern)
    {
        string key = folder + "|" + pattern;
        long now = Environment.TickCount64;
        lock (ListingGate)
        {
            if (Listings.TryGetValue(key, out var cached) && now - cached.AtMs < ListingTtlMs)
                return cached.Files;
        }
        string[] files;
        try { files = Directory.GetFiles(folder, pattern, SearchOption.TopDirectoryOnly); }
        catch { files = Array.Empty<string>(); }
        lock (ListingGate)
        {
            if (Listings.Count > 32) Listings.Clear();
            Listings[key] = (now, files);
        }
        return files;
    }

    public Task<LyricsResult?> GetAsync(LyricsQuery q, CancellationToken ct)
    {
        return Task.Run<LyricsResult?>(() =>
        {
            if (string.IsNullOrWhiteSpace(_folder) || !Directory.Exists(_folder) || string.IsNullOrWhiteSpace(q.Title))
                return null;

            string title = Sanitize(q.Title!);
            string artist = Sanitize(q.Artist ?? "");

            // TTML first: exact word timing beats anything LRC can offer.
            var ttml = Pick("*.ttml", title, artist, ct);
            if (ttml != null)
            {
                var lines = TtmlParser.Parse(File.ReadAllText(ttml));
                if (lines.Count > 0) return new LyricsResult(LyricsKind.Synced, lines, null);
            }

            var lrc = Pick("*.lrc", title, artist, ct);
            if (lrc != null)
            {
                var lines = LrclibProvider.ParseLrc(File.ReadAllText(lrc));
                if (lines.Count > 0) return new LyricsResult(LyricsKind.Synced, lines, null);
            }

            // Plain .txt fallback
            try
            {
                foreach (var file in ListFiles(_folder, "*.txt"))
                {
                    var name = Sanitize(Path.GetFileNameWithoutExtension(file));
                    if (!name.Contains(title, StringComparison.OrdinalIgnoreCase)) continue;
                    var text = File.ReadAllText(file).Trim();
                    if (text.Length > 0) return new LyricsResult(LyricsKind.Plain, null, text);
                }
            }
            catch { }

            return null;
        }, ct);
    }

    /// <summary>Best-matching file of one extension: title must appear in the name, and a name
    /// that also carries the artist wins.</summary>
    private string? Pick(string pattern, string title, string artist, CancellationToken ct)
    {
        string[] files = ListFiles(_folder, pattern);

        string? best = null; int bestScore = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var name = Sanitize(Path.GetFileNameWithoutExtension(file));
            if (!name.Contains(title, StringComparison.OrdinalIgnoreCase)) continue;
            int score = 1 + (artist.Length > 0 && name.Contains(artist, StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            if (score > bestScore) { bestScore = score; best = file; }
        }
        return best;
    }

    private static string Sanitize(string s)
    {
        var chars = s.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray();
        return new string(chars).Trim();
    }
}
