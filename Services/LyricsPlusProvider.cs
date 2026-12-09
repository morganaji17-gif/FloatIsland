using System.Net;
using System.Net.Http;
using System.Text.Json;
using FloatIsland.Models;

namespace FloatIsland.Services;

/// <summary>
/// Fetches exact Apple Music / Musixmatch word- and syllable-synced karaoke lyrics from
/// public LyricsPlus (Kpoe) community endpoints — no API key required. Preserves individual
/// syllable start/end timestamps and exact inter-word spacing so the renderer can sweep
/// syllable-by-syllable in tight sync with the vocal.
/// </summary>
public sealed class LyricsPlusProvider : ILyricsProvider
{
    private static readonly HttpClient Http = CreateHttp();

    private static readonly string[] Mirrors =
    {
        "https://lyricsplus.binimum.org",
        "https://lyricsplus-seven.vercel.app",
        "https://lyricsplus.prjktla.workers.dev",
    };

    private const int MaxResponseBytes = 2 * 1024 * 1024;

    public string Name => "LyricsPlus";

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FloatIsland/2.2");
        return client;
    }

    public async Task<LyricsResult?> GetAsync(LyricsQuery query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.Title)) return null;

        var qs = new List<string> { $"title={Uri.EscapeDataString(query.Title)}" };
        if (!string.IsNullOrWhiteSpace(query.Artist))
            qs.Add($"artist={Uri.EscapeDataString(query.Artist)}");
        if (!string.IsNullOrWhiteSpace(query.Album))
            qs.Add($"album={Uri.EscapeDataString(query.Album)}");
        if (query.Duration > TimeSpan.Zero)
            qs.Add($"duration={(int)Math.Round(query.Duration.TotalSeconds)}");
        qs.Add("source=apple,lyricsplus,musixmatch,spotify,musixmatch-word");
        string path = "/v2/lyrics/get?" + string.Join("&", qs);

        foreach (var mirror in Mirrors)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var response = await Http.GetAsync(mirror + path, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                    return null;
                if (!response.IsSuccessStatusCode)
                {
                    Log.Debug($"LyricsPlus ({mirror}): HTTP {(int)response.StatusCode}");
                    continue;
                }
                if (response.Content.Headers.ContentLength is > MaxResponseBytes) continue;

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var bounded = new MemoryStream();
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    if (bounded.Length + read > MaxResponseBytes) break;
                    await bounded.WriteAsync(buffer.AsMemory(0, read), ct);
                }

                var parsed = ParseResponse(bounded.ToArray(), query.Duration);
                if (parsed != null) return parsed;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Debug($"LyricsPlus ({mirror}): {ex.Message}");
            }
        }
        return null;
    }

    internal static LyricsResult? ParseResponse(byte[] jsonBytes, TimeSpan targetDuration = default)
    {
        using var doc = JsonDocument.Parse(jsonBytes);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("lyrics", out var lyricsEl) || lyricsEl.ValueKind != JsonValueKind.Array)
            return null;

        string type = GetString(root, "type") ?? "";
        string source = "LyricsPlus";
        if (root.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
        {
            string? src = GetString(meta, "source");
            if (!string.IsNullOrWhiteSpace(src))
                source = src.Equals("Apple", StringComparison.OrdinalIgnoreCase) ? "Apple Music (LyricsPlus)" : $"{src} (LyricsPlus)";
        }

        var lines = new List<LrcLine>();
        bool hasSyllables = false;

        foreach (var item in lyricsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            // Skip pure background vocal lines so they don't hijack the lead karaoke slot
            if (item.TryGetProperty("element", out var el) && el.ValueKind == JsonValueKind.Object &&
                el.TryGetProperty("isBackground", out var bg) && bg.ValueKind == JsonValueKind.True)
                continue;

            double lineTimeMs = GetDouble(item, "time");
            double lineDurMs = GetDouble(item, "duration");
            if (lineTimeMs < 0) continue;

            var lineStart = TimeSpan.FromMilliseconds(lineTimeMs);
            TimeSpan? lineEnd = lineDurMs > 0 ? TimeSpan.FromMilliseconds(lineTimeMs + lineDurMs) : null;

            List<LrcWord>? words = null;
            if (item.TryGetProperty("syllabus", out var syllabus) && syllabus.ValueKind == JsonValueKind.Array &&
                syllabus.GetArrayLength() > 0)
            {
                words = new List<LrcWord>();
                foreach (var syl in syllabus.EnumerateArray())
                {
                    if (syl.ValueKind != JsonValueKind.Object) continue;
                    if (syl.TryGetProperty("isBackground", out var sbg) && sbg.ValueKind == JsonValueKind.True)
                        continue;

                    string? sylText = GetString(syl, "text");
                    if (string.IsNullOrEmpty(sylText)) continue;

                    double sylStartMs = GetDouble(syl, "time");
                    double sylDurMs = GetDouble(syl, "duration");
                    var sStart = TimeSpan.FromMilliseconds(Math.Max(0, sylStartMs));
                    TimeSpan? sEnd = sylDurMs > 0 ? TimeSpan.FromMilliseconds(Math.Max(0, sylStartMs + sylDurMs)) : null;
                    words.Add(new LrcWord(sylText, sStart, sEnd));
                }

                if (words.Count > 0)
                {
                    // Trim trailing whitespace on the very last syllable of the line
                    words[^1] = words[^1] with { Text = words[^1].Text.TrimEnd() };
                    hasSyllables = true;
                }
                else
                {
                    words = null;
                }
            }

            string text = words is { Count: > 0 }
                ? string.Concat(words.Select(w => w.Text))
                : (GetString(item, "text") ?? "").Trim();

            if (string.IsNullOrWhiteSpace(text)) continue;

            if (lineEnd == null && words is { Count: > 0 } && words[^1].End is { } lastEnd && lastEnd > lineStart)
                lineEnd = lastEnd;

            lines.Add(new LrcLine(lineStart, text, words, lineEnd));
        }

        if (lines.Count == 0) return null;
        lines = lines.OrderBy(l => l.Time).ToList();

        // Sanity guard: reject wildly mismatched edits that run far past the track duration
        if (targetDuration > TimeSpan.Zero)
        {
            double lastSec = lines[^1].Time.TotalSeconds;
            double targetSec = targetDuration.TotalSeconds;
            if (lastSec > targetSec + 18 && lastSec > targetSec * 1.12)
                return null;
        }

        Log.Info($"LyricsPlus: source={source}, type={type}, lines={lines.Count}, syllableSynced={hasSyllables}");
        return new LyricsResult(LyricsKind.Synced, lines, source);
    }

    private static double GetDouble(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number &&
        v.TryGetDouble(out double d) && double.IsFinite(d) ? d : -1;

    private static string? GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
