using System.Net;
using System.Net.Http;
using System.Text.Json;
using FloatIsland.Models;

namespace FloatIsland.Services;

/// <summary>Fetches a track's best available sync from the official Spicy Lyrics API.
/// The provider is opt-in until Float Island has an approved API app template or a
/// publishable key suitable for distribution. No secret key is embedded in the client.</summary>
public sealed class SpicyLyricsProvider : ILyricsProvider
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private const string ApiRoot = "https://api.spicylyrics.org/v1";
    private const string SearchEndpoint = "/tracks/search";
    private const int MaxResponseBytes = 2 * 1024 * 1024;

    public string Name => "Spicy Lyrics API";

    public async Task<LyricsResult?> GetAsync(LyricsQuery query, CancellationToken ct)
    {
        string? trackId = query.SourceId;
        if (string.IsNullOrWhiteSpace(trackId))
        {
            trackId = await FindTrackIdAsync(query, ct);
            if (string.IsNullOrWhiteSpace(trackId)) return null;
        }
        if (!IsSpotifyId(trackId)) return null;
        string? credit = null;

        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{ApiRoot}/lyrics/{Uri.EscapeDataString(trackId)}");
        string? key = Environment.GetEnvironmentVariable("SPICY_LYRICS_API_KEY");
        if (!string.IsNullOrWhiteSpace(key))
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or
            HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            Log.Debug($"Spicy Lyrics API: HTTP {(int)response.StatusCode}; falling through to other lyric sources");
            return null;
        }
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxResponseBytes) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var bounded = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (bounded.Length + read > MaxResponseBytes)
                throw new InvalidDataException("Spicy Lyrics response exceeded the size limit.");
            await bounded.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        using var doc = JsonDocument.Parse(bounded.ToArray());
        if (!doc.RootElement.TryGetProperty("Body", out var body) || body.ValueKind != JsonValueKind.Object)
            return null;

        string type = GetString(body, "Type") ?? "";
        string source = GetString(body, "source") ?? "unknown";
        credit = FormatAttribution(source, body);
        if (!body.TryGetProperty("Content", out var content) || content.ValueKind != JsonValueKind.Array)
            return null;

        var lines = ParseContent(content);
        if (lines.Count == 0)
        {
            if (type.Equals("Static", StringComparison.OrdinalIgnoreCase))
                return new LyricsResult(LyricsKind.Plain, null, AppendCredit(CollectPlain(content), credit));
            return null;
        }

        Log.Info($"Spicy Lyrics API: source={source}, type={type}, lines={lines.Count}");
        return new LyricsResult(LyricsKind.Synced, lines, credit);
    }

    private static async Task<string?> FindTrackIdAsync(LyricsQuery query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.Title)) return null;
        var parts = new List<string> { $"q={Uri.EscapeDataString(query.Title)}" };
        if (!string.IsNullOrWhiteSpace(query.Artist)) parts.Add($"artist={Uri.EscapeDataString(query.Artist)}");
        if (query.Duration > TimeSpan.Zero) parts.Add($"duration={query.Duration.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}");
        using var response = await Http.GetAsync($"{ApiRoot}{SearchEndpoint}?{string.Join("&", parts)}", ct);
        if (!response.IsSuccessStatusCode)
        {
            Log.Debug($"Spicy Lyrics API search: HTTP {(int)response.StatusCode}; falling through");
            return null;
        }
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        JsonElement results = root;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Body", out var wrapped)) results = wrapped;
        if (results.ValueKind == JsonValueKind.Object && results.TryGetProperty("Content", out var nested)) results = nested;
        return SelectExactSpotifyId(results);
    }

    internal static string? SelectExactSpotifyId(JsonElement results)
    {
        if (results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0) return null;
        var first = results[0];
        if (!first.TryGetProperty("tier", out var tier) || tier.ValueKind != JsonValueKind.String ||
            !tier.GetString()!.Equals("exact", StringComparison.OrdinalIgnoreCase)) return null;
        if (first.TryGetProperty("ids", out var ids) && ids.TryGetProperty("spotify", out var spotify) &&
            spotify.ValueKind == JsonValueKind.String && IsSpotifyId(spotify.GetString())) return spotify.GetString();
        return null;
    }

    internal static List<LrcLine> ParseContent(JsonElement content)
    {
        var output = new List<LrcLine>();
        foreach (var item in content.EnumerateArray())
        {
            if (!item.TryGetProperty("Lead", out var lead) || lead.ValueKind != JsonValueKind.Object) continue;
            if (!lead.TryGetProperty("Syllables", out var syllables) || syllables.ValueKind != JsonValueKind.Array) continue;
            var words = new List<LrcWord>();
            foreach (var syllable in syllables.EnumerateArray())
            {
                string text = GetString(syllable, "Text") ?? "";
                if (string.IsNullOrEmpty(text)) continue;
                var start = Seconds(syllable, "StartTime");
                var end = Seconds(syllable, "EndTime");
                bool part = syllable.TryGetProperty("IsPartOfWord", out var p) && p.ValueKind == JsonValueKind.True;
                if (part && words.Count > 0)
                {
                    var previous = words[^1];
                    words[^1] = previous with { Text = previous.Text + text, End = end };
                }
                else
                {
                    words.Add(new LrcWord(text, start, end));
                }
            }
            string lineText = string.Concat(words.Select(w => w.Text));
            if (string.IsNullOrWhiteSpace(lineText)) continue;
            var lineStart = Seconds(item, "StartTime");
            var lineEnd = Seconds(item, "EndTime");
            if (lineEnd <= lineStart && words.Count > 0) lineEnd = words[^1].End ?? words[^1].Time;
            output.Add(new LrcLine(lineStart, lineText, words, lineEnd > lineStart ? lineEnd : null));
        }
        return output.OrderBy(line => line.Time).ToList();
    }

    private static string? CollectPlain(JsonElement content)
    {
        var lines = new List<string>();
        foreach (var item in content.EnumerateArray())
        {
            if (item.TryGetProperty("Lead", out var lead) && lead.TryGetProperty("Text", out var text) &&
                text.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(text.GetString()))
                lines.Add(text.GetString()!);
        }
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    internal static string FormatAttribution(string source, JsonElement body)
    {
        string provider = source switch
        {
            "spicy_lyrics" => "Spicy Lyrics community sync",
            "apple_music" => "Apple Music",
            "spotify" => "Spotify",
            _ => "Spicy Lyrics"
        };
        if (!source.Equals("spicy_lyrics", StringComparison.OrdinalIgnoreCase)) return provider;
        var links = new List<string>();
        if (body.TryGetProperty("UploadAttribution", out var attribution) && attribution.ValueKind == JsonValueKind.Object)
        {
            AddPerson(attribution, "Uploader", "uploaded by", links);
            AddPerson(attribution, "Maker", "made by", links);
        }
        return links.Count == 0 ? provider : $"{provider} · {string.Join(" · ", links)}";
    }

    private static void AddPerson(JsonElement attribution, string key, string label, List<string> links)
    {
        if (!attribution.TryGetProperty(key, out var person) || person.ValueKind != JsonValueKind.Object) return;
        string? name = GetString(person, "username");
        string? url = GetString(person, "url");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) return;
        string href = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                      url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url : "https://" + url;
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("spicylyrics.org", StringComparison.OrdinalIgnoreCase)) return;
        links.Add($"{label} {name} ({uri.AbsoluteUri})");
    }

    private static string? AppendCredit(string? text, string? credit) =>
        string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(credit) ? text : $"{text}{Environment.NewLine}{Environment.NewLine}{credit}";

    private static TimeSpan Seconds(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out double seconds) && double.IsFinite(seconds) && seconds >= 0
            ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsSpotifyId(string? value) => value is { Length: 22 } && value.All(char.IsLetterOrDigit);
}
