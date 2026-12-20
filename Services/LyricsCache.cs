using FloatIsland.Models;

namespace FloatIsland.Services;

/// <summary>
/// In-memory LRU cache for completed lyrics lookups. A hit is kept for 24 h (a sheet does not
/// change under a track identity); a clean miss is kept for 10 min so skipping back to a song
/// the databases do not carry does not re-hit four providers, while still rechecking soon
/// enough to notice a newly contributed sheet. Transport failures are not cached at all.
/// </summary>
public sealed class LyricsCache
{
    public const int Capacity = 64;
    public const long HitTtlMs = 24 * 60 * 60 * 1000L;
    public const long MissTtlMs = 10 * 60 * 1000L;

    private sealed class Entry
    {
        public required LyricsResult Result;
        public long ExpiresAtMs;
        public long LastUse;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _clock;

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    public static string KeyOf(LyricsQuery q, LyricsSource source)
    {
        long seconds = (long)Math.Round(Math.Max(0, q.Duration.TotalSeconds));
        return $"{(int)source}|{Norm(q.SourceId)}|{Norm(q.Title)}|{Norm(q.Artist)}|{Norm(q.Album)}|{seconds}";
    }

    private static string Norm(string? s) =>
        string.IsNullOrWhiteSpace(s) ? "" : s.Trim().ToLowerInvariant();

    public bool TryGet(string key, long nowMs, out LyricsResult? result)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                if (nowMs < entry.ExpiresAtMs)
                {
                    entry.LastUse = ++_clock;
                    result = entry.Result;
                    return true;
                }
                _entries.Remove(key);
            }
        }
        result = null;
        return false;
    }

    public void Set(string key, LyricsResult result, long nowMs)
    {
        long ttl = result.Kind == LyricsKind.None ? MissTtlMs : HitTtlMs;
        lock (_gate)
        {
            if (!_entries.ContainsKey(key) && _entries.Count >= Capacity)
            {
                // Prefer dropping an already-expired entry; otherwise evict the least recently used.
                string? victimKey = null;
                long victimUse = long.MaxValue;
                foreach (var (k, e) in _entries)
                {
                    if (nowMs >= e.ExpiresAtMs) { victimKey = k; break; }
                    if (e.LastUse < victimUse) { victimUse = e.LastUse; victimKey = k; }
                }
                if (victimKey != null) _entries.Remove(victimKey);
            }
            _entries[key] = new Entry
            {
                Result = result,
                ExpiresAtMs = nowMs + ttl,
                LastUse = ++_clock,
            };
        }
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }
}
