using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FloatIsland.Services;

/// <summary>
/// Word-by-word lyrics from the AMLL TTML Database - a community, CC0 repository of TTML sheets
/// (github.com/amll-dev/amll-ttml-db) whose spans carry a real <c>begin</c> and <c>end</c> per
/// word. That is the difference this provider buys: the lyrics page stops estimating word timing
/// and starts stating it.
///
/// Lookup is two steps. The repository's metadata index (3496 sheets, ~1.7 MB of JSONL) is
/// downloaded once and cached under <c>%APPDATA%\FloatIsland\cache</c>; every search after that
/// is a local scan of it, so a track the database does not have costs nothing but a few
/// milliseconds. A hit then fetches exactly one raw sheet.
/// </summary>
public sealed class AmllTtmlProvider : ILyricsProvider
{
    public string Name => "AMLL TTML";

    private const string IndexUrl =
        "https://raw.githubusercontent.com/amll-dev/amll-ttml-db/refs/heads/main/metadata/raw-lyrics-index.jsonl";
    private const string SpotifyIndexUrl =
        "https://raw.githubusercontent.com/amll-dev/amll-ttml-db/refs/heads/main/spotify-lyrics/index.jsonl";
    private const string SheetUrl =
        "https://raw.githubusercontent.com/amll-dev/amll-ttml-db/refs/heads/main/raw-lyrics/";

    private static readonly TimeSpan IndexMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(10);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly SemaphoreSlim SpotifyGate = new(1, 1);

    private static List<Entry>? _index;
    private static List<Entry>? _spotifyIndex;
    private static DateTime _indexLoadedUtc;
    private static DateTime _spotifyIndexLoadedUtc;
    private static long _lastAttempt;
    private static long _lastSpotifyAttempt;
    private static readonly object CacheWriteGate = new();
    private const int MinimumValidIndexEntries = 100;

    public async Task<LyricsResult?> GetAsync(LyricsQuery q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q.Title) && string.IsNullOrWhiteSpace(q.SourceId)) return null;

        Entry? hit = null;
        if (!string.IsNullOrWhiteSpace(q.SourceId))
        {
            var spotifyIndex = await LoadSpotifyIndexAsync(ct);
            if (spotifyIndex is { Count: > 0 })
                hit = Find(spotifyIndex, q, requirePlatformId: true);
        }

        // The metadata catalog may not carry Spotify IDs for every sheet. Fall back to the full
        // index and conservative title+artist matching rather than treating an ID miss as a miss.
        if (hit == null)
        {
            var index = await LoadIndexAsync(ct);
            if (index == null || index.Count == 0) return null;
            hit = Find(index, q);
        }
        if (hit == null) return null;

        var xml = await GetSheetAsync(hit.File, ct);
        if (xml == null) return null;

        var lines = TtmlParser.Parse(xml);
        if (lines.Count == 0) return null;

        int words = lines.Count(l => l.Words is { Count: > 0 });
        Log.Info($"AMLL TTML: '{q.Title}' → {hit.File} lines={lines.Count} word-timed={words} " +
                 $"first={lines[0].Time:hh\\:mm\\:ss\\.ff} lastEnd={(lines[^1].End?.ToString(@"hh\:mm\:ss\.ff") ?? "-")}");
        return new LyricsResult(LyricsKind.Synced, lines, null);
    }

    /// <summary>The index as a local file, refreshed at most once a week. A failed download leaves
    /// the cached copy in place and backs off, so being offline does not turn into a fetch attempt
    /// on every track change.</summary>
    private static async Task<List<Entry>?> LoadIndexAsync(CancellationToken ct)
    {
        if (_index != null && DateTime.UtcNow - _indexLoadedUtc <= IndexMaxAge) return _index;

        await Gate.WaitAsync(ct);
        try
        {
            if (_index != null && DateTime.UtcNow - _indexLoadedUtc <= IndexMaxAge) return _index;

            var path = IndexPath();
            var stale = !File.Exists(path) ||
                        DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > IndexMaxAge;
            if (stale && Environment.TickCount64 - _lastAttempt > RetryAfterFailure.TotalMilliseconds)
            {
                _lastAttempt = Environment.TickCount64;
                var json = await GetAsync(IndexUrl, ct);
                if (json != null)
                {
                    try
                    {
                        if (TryWriteIndex(path, json))
                            Log.Info($"AMLL TTML: index refreshed ({json.Length / 1024} KB)");
                    }
                    catch (Exception ex) { Log.Debug($"AMLL TTML: index cache {ex.Message}"); }
                }
                else Log.Warn("AMLL TTML: index unavailable (offline?) - keeping the cached copy, if any");
            }

            if (!File.Exists(path)) return null;

            string text;
            try { text = await File.ReadAllTextAsync(path, ct); }
            catch (Exception ex) { Log.Warn($"AMLL TTML: index read {ex.Message}"); return null; }

            var parsed = ParseIndex(text);
            if (parsed.Count > 0)
            {
                _index = parsed;
                _indexLoadedUtc = DateTime.UtcNow;
            }
            else if (_index is { Count: > 0 }) parsed = _index;
            Log.Info($"AMLL TTML: index {parsed.Count} sheets");
            return parsed.Count > 0 ? parsed : null;
        }
        finally { Gate.Release(); }
    }

    private static async Task<List<Entry>?> LoadSpotifyIndexAsync(CancellationToken ct)
    {
        if (_spotifyIndex != null && DateTime.UtcNow - _spotifyIndexLoadedUtc <= IndexMaxAge) return _spotifyIndex;
        await SpotifyGate.WaitAsync(ct);
        try
        {
            if (_spotifyIndex != null && DateTime.UtcNow - _spotifyIndexLoadedUtc <= IndexMaxAge) return _spotifyIndex;
            var path = SpotifyIndexPath();
            bool stale = !File.Exists(path) ||
                         DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > IndexMaxAge;
            if (stale && Environment.TickCount64 - _lastSpotifyAttempt > RetryAfterFailure.TotalMilliseconds)
            {
                _lastSpotifyAttempt = Environment.TickCount64;
                var json = await GetAsync(SpotifyIndexUrl, ct);
                if (json != null)
                {
                    try
                    {
                        if (TryWriteIndex(path, json, spotifyIndex: true))
                            Log.Info($"AMLL TTML: Spotify index refreshed ({json.Length / 1024} KB)");
                    }
                    catch (Exception ex) { Log.Debug($"AMLL TTML: Spotify index cache {ex.Message}"); }
                }
                else Log.Warn("AMLL TTML: Spotify index unavailable; will use metadata matching");
            }
            if (!File.Exists(path)) return null;
            try
            {
                string text = await File.ReadAllTextAsync(path, ct);
                var parsed = ParseSpotifyIndex(text);
                if (parsed.Count > 0)
                {
                    _spotifyIndex = parsed;
                    _spotifyIndexLoadedUtc = DateTime.UtcNow;
                }
                else if (_spotifyIndex is { Count: > 0 }) parsed = _spotifyIndex;
                Log.Info($"AMLL TTML: Spotify index {parsed.Count} sheets");
                return parsed.Count > 0 ? parsed : null;
            }
            catch (Exception ex) { Log.Warn($"AMLL TTML: Spotify index read {ex.Message}"); return null; }
        }
        finally { SpotifyGate.Release(); }
    }

    private const int MaxSheetCacheFiles = 500;
    private static readonly long SheetPruneIntervalMs = (long)TimeSpan.FromMinutes(5).TotalMilliseconds;
    private static long _lastSheetPruneMs;

    /// <summary>Cache file for one raw sheet. The name is a hash of the repository path, so a
    /// malformed or hostile <c>hit.File</c> can never escape the cache directory.</summary>
    internal static string SheetCachePath(string file)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(file));
        var name = Convert.ToHexString(hash).ToLowerInvariant()[..32];
        return Path.Combine(CacheDirectory(), "ttml", name + ".ttml");
    }

    /// <summary>Fetches one raw sheet, reusing the on-disk copy when present. Sheets are
    /// immutable in the repository (a correction changes the index entry), so a cached copy
    /// is served forever; the folder is pruned to the newest <see cref="MaxSheetCacheFiles"/>.</summary>
    private static async Task<string?> GetSheetAsync(string file, CancellationToken ct)
    {
        var path = SheetCachePath(file);
        try
        {
            if (File.Exists(path))
            {
                var cached = await File.ReadAllTextAsync(path, ct);
                if (!string.IsNullOrWhiteSpace(cached)) return cached;
            }
        }
        catch (Exception ex) { Log.Debug($"AMLL TTML: sheet cache read {ex.Message}"); }

        var xml = await GetAsync(SheetUrl + file, ct);
        if (xml == null) return null;
        TryWriteSheet(path, xml);
        return xml;
    }

    private static void TryWriteSheet(string path, string xml)
    {
        lock (CacheWriteGate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllText(temp, xml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    File.Move(temp, path, overwrite: true);
                }
                finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
            }
            catch (Exception ex) { Log.Debug($"AMLL TTML: sheet cache write {ex.Message}"); }
        }
        MaybePruneSheets();
    }

    private static void MaybePruneSheets()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastSheetPruneMs) < SheetPruneIntervalMs) return;
        Interlocked.Exchange(ref _lastSheetPruneMs, now);
        try
        {
            var dir = new DirectoryInfo(Path.Combine(CacheDirectory(), "ttml"));
            if (!dir.Exists) return;
            var files = dir.GetFiles("*.ttml");
            int excess = files.Length - MaxSheetCacheFiles;
            if (excess <= 0) return;
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc).Take(excess))
            {
                try { f.Delete(); } catch { }
            }
        }
        catch (Exception ex) { Log.Debug($"AMLL TTML: sheet cache prune {ex.Message}"); }
    }

    private static bool TryWriteIndex(string path, string json, bool spotifyIndex = false)
    {
        int validEntries = (spotifyIndex ? ParseSpotifyIndex(json) : ParseIndex(json)).Count;
        if (validEntries < MinimumValidIndexEntries) return false;
        lock (CacheWriteGate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    if (File.Exists(path)) File.Move(temp, path, overwrite: true);
                    else File.Move(temp, path);
                    return true;
                }
                finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
            }
            catch (Exception ex) { Log.Debug($"AMLL TTML: index cache {ex.Message}"); return false; }
        }
    }

    private static string IndexPath() => Path.Combine(CacheDirectory(), "amll-ttml-index.jsonl");
    private static string SpotifyIndexPath() => Path.Combine(CacheDirectory(), "amll-ttml-spotify-index.jsonl");
    private static string CacheDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloatIsland", "cache");

    private static string[] ReadSpotifyMetadata(JsonElement root)
    {
        if (!root.TryGetProperty("metadata", out var meta) || meta.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        foreach (var kv in meta.EnumerateArray())
        {
            if (kv.ValueKind != JsonValueKind.Array || kv.GetArrayLength() < 2 ||
                !string.Equals(kv[0].GetString(), "spotifyId", StringComparison.OrdinalIgnoreCase) ||
                kv[1].ValueKind != JsonValueKind.Array) continue;
            return kv[1].EnumerateArray()
                .Select(value => value.GetString())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!)
                .ToArray();
        }
        return Array.Empty<string>();
    }

    internal static List<Entry> ParseSpotifyIndex(string jsonl)
    {
        var list = new List<Entry>();
        foreach (var row in jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(row);
                var root = doc.RootElement;
                if (!root.TryGetProperty("rawLyricFile", out var fileEl) || fileEl.GetString() is not { Length: > 0 } file)
                    continue;
                string? directId = root.TryGetProperty("id", out var idEl) && idEl.GetString() is { Length: > 0 } id
                    ? id
                    : null;
                if (!root.TryGetProperty("metadata", out var meta) || meta.ValueKind != JsonValueKind.Array)
                    continue;
                var ids = new List<string>();
                var names = new List<string>();
                var artists = new List<string>();
                foreach (var kv in meta.EnumerateArray())
                {
                    if (kv.ValueKind != JsonValueKind.Array || kv.GetArrayLength() < 2 ||
                        kv[1].ValueKind != JsonValueKind.Array) continue;
                    string? key = kv[0].GetString();
                    if (key == null) continue;
                    var target = key.Equals("spotifyId", StringComparison.OrdinalIgnoreCase) ? ids
                               : key.Equals("musicName", StringComparison.OrdinalIgnoreCase) ? names
                               : key.Equals("artists", StringComparison.OrdinalIgnoreCase) ? artists : null;
                    if (target == null) continue;
                    foreach (var value in kv[1].EnumerateArray())
                        if (value.GetString() is { Length: > 0 } text) target.Add(text);
                }
                if (ids.Count == 0) ids.AddRange(ReadSpotifyMetadata(root));
                if (directId != null && !ids.Contains(directId, StringComparer.OrdinalIgnoreCase)) ids.Add(directId);
                if (ids.Count == 0) continue;
                list.Add(new Entry(file, names.ToArray(), artists.ToArray(),
                    new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["spotifyId"] = ids.ToArray() }));
            }
            catch { }
        }
        return list;
    }

    internal static List<Entry> ParseIndex(string jsonl)
    {
        var list = new List<Entry>(4096);
        foreach (var line in jsonl.Split('\n'))
        {
            if (line.Length == 0) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("rawLyricFile", out var fileEl) ||
                    fileEl.GetString() is not { Length: > 0 } file) continue;
                if (!root.TryGetProperty("metadata", out var meta) ||
                    meta.ValueKind != JsonValueKind.Array) continue;

                var names = new List<string>();
                var artists = new List<string>();
                var platformIds = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in meta.EnumerateArray())
                {
                    if (kv.ValueKind != JsonValueKind.Array || kv.GetArrayLength() < 2) continue;
                    string? key = kv[0].GetString();
                    var target = key?.ToLowerInvariant() switch
                    {
                        "musicname" => names,
                        "artists" => artists,
                        _ => null,
                    };
                    if (key == null || kv[1].ValueKind != JsonValueKind.Array) continue;
                    foreach (var v in kv[1].EnumerateArray())
                    {
                        if (v.GetString() is not { Length: > 0 } s) continue;
                        if (target != null) target.Add(s);
                        else if (key.EndsWith("Id", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!platformIds.TryGetValue(key, out var ids)) platformIds[key] = ids = new();
                            ids.Add(s);
                        }
                    }
                }

                if (names.Count == 0) continue;
                list.Add(new Entry(file, names.ToArray(), artists.ToArray(),
                    platformIds.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.OrdinalIgnoreCase)));
            }
            catch { }   // one malformed row must not cost the whole index
        }
        return list;
    }

    /// <summary>Best sheet for the track. A title that only *appears* in a candidate's name is
    /// not enough on its own - it has to be the whole title, or be backed by the artist - because
    /// a substring match alone happily hands back a remix under the wrong artist.</summary>
    internal static Entry? Find(List<Entry> index, LyricsQuery q) => Find(index, q.Title, q.Artist, q.SourceId);

    internal static Entry? Find(List<Entry> index, LyricsQuery q, bool requirePlatformId) =>
        Find(index, q.Title, q.Artist, q.SourceId, requirePlatformId);

    internal static Entry? Find(List<Entry> index, string? titleValue, string? artistValue,
                                string? sourceId = null, bool requirePlatformId = false)
    {
        if (!string.IsNullOrWhiteSpace(sourceId))
        {
            string id = Normalize(sourceId);
            foreach (var e in index)
                if (e.PlatformIds.TryGetValue("spotifyId", out var ids) && ids.Any(v => Normalize(v) == id))
                    return e;
        }
        if (requirePlatformId) return null;
        string title = Normalize(titleValue ?? "");
        string artist = Normalize(artistValue ?? "");
        if (title.Length == 0) return null;

        Entry? best = null;
        int bestScore = 0;
        foreach (var e in index)
        {
            int score = 0;
            foreach (var name in e.Names)
            {
                var n = Normalize(name);
                if (n.Length == 0) continue;
                score = Math.Max(score, n == title ? 100
                    : n.StartsWith(title, StringComparison.Ordinal) || title.StartsWith(n, StringComparison.Ordinal) ? 70
                    : n.Contains(title, StringComparison.Ordinal) ? 45 : 0);
            }
            if (score == 0) continue;

            bool artistHit = artist.Length > 0 && e.Artists.Any(a =>
            {
                var an = Normalize(a);
                return an.Length > 0 &&
                       (an.Contains(artist, StringComparison.Ordinal) || artist.Contains(an, StringComparison.Ordinal));
            });
            if (score < 100 && !artistHit) continue;
            score += artistHit ? 40 : 0;

            if (score >= bestScore) { bestScore = score; best = e; }   // ties go to the newer sheet
        }
        return best;
    }

    /// <summary>Comparison form: lowercase, decomposed to drop accents, punctuation and spacing
    /// flattened to single spaces. Keeps every script, so a Japanese or Chinese title matches
    /// literally while an accented Latin one matches its unaccented spelling.</summary>
    internal static string Normalize(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        bool gap = false;
        foreach (var c in d)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) ==
                System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) { if (gap && sb.Length > 0) sb.Append(' '); gap = false; sb.Append(char.ToLowerInvariant(c)); }
            else gap = true;
        }
        return sb.ToString().Trim();
    }

    private static async Task<string?> GetAsync(string url, CancellationToken ct)
    {
        try { return await Http.GetStringAsync(url, ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"AMLL TTML: timeout on {url}");
            return null;
        }
        catch (Exception ex) { Log.Debug($"AMLL TTML: {ex.Message}"); return null; }
    }

    internal sealed record Entry(string File, string[] Names, string[] Artists,
                                 Dictionary<string, string[]> PlatformIds);
}
