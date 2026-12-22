using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Media.Control;
using FloatIsland.Models;

namespace FloatIsland.Services;

public sealed class SMTCManager : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private bool _disposed;

    public event EventHandler? PlaybackChanged;
    public event EventHandler? SessionChanged;
    public event EventHandler? MediaChanged;
    public event EventHandler? InitFailed;

    public bool IsInitialized { get; private set; }
    public bool IsSpotifyActive => _session != null;
    public GlobalSystemMediaTransportControlsSession? CurrentSession => _session;

    /// <summary>Which sessions the manager follows: Spotify only, or any SMTC player.
    /// Setting it re-evaluates the attached session and raises <see cref="SessionChanged"/>.</summary>
    public MediaSource Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            AttachPreferredSession();
            SessionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    private MediaSource _mode = MediaSource.Spotify;

    private bool _eventGuard;

    public async Task InitializeAsync()
    {
        if (IsInitialized) return;
        try
        {
            // RequestAsync can fail transiently (the media broker restarts, or a WinRT
            // apartment hiccup surfaces as "Thread is running or terminated"). Retry with
            // backoff before giving up.
            _manager = await RetryAsync(
                async () => await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(),
                5, 300, "SMTC init");

            if (_manager == null) { InitFailed?.Invoke(this, EventArgs.Empty); return; }
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            _manager.SessionsChanged += OnSessionsChanged;
            IsInitialized = true;
            AttachPreferredSession();
        }
        catch (Exception ex)
        {
            Log.Error($"SMTC init: {ex.Message}");
            InitFailed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Tears the manager down and requests it again (used when a read fails).</summary>
    public async Task ReinitializeAsync()
    {
        DetachManager();
        IsInitialized = false;
        await InitializeAsync();
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DetachManager()
    {
        try
        {
            if (_manager != null)
            {
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                _manager.SessionsChanged -= OnSessionsChanged;
            }
        }
        catch { }
        DetachCurrent();
        _manager = null;
    }

    /// <summary>Retries an async factory up to <paramref name="attempts"/> times with exponential backoff.</summary>
    private static async Task<T?> RetryAsync<T>(Func<Task<T?>> op, int attempts, int baseMs, string what)
        where T : class
    {
        for (int i = 0; i < attempts; i++)
        {
            try { return await op(); }
            catch (Exception ex)
            {
                Log.Warn($"{what}: attempt {i + 1}/{attempts} failed: {ex.Message}");
                if (i == attempts - 1) throw;
                await Task.Delay(baseMs * (1 << i));
            }
        }
        return null;
    }

    private void OnCurrentSessionChanged(object sender, CurrentSessionChangedEventArgs e)
    {
        if (_eventGuard) return;
        _eventGuard = true;
        try
        {
            AttachPreferredSession();
            SessionChanged?.Invoke(this, EventArgs.Empty);
        }
        finally { _eventGuard = false; }
    }

    private void OnSessionsChanged(object sender, SessionsChangedEventArgs e)
    {
        if (_eventGuard) return;
        _eventGuard = true;
        try
        {
            AttachPreferredSession();
            SessionChanged?.Invoke(this, EventArgs.Empty);
        }
        finally { _eventGuard = false; }
    }

    private void OnPlaybackInfoChanged(object sender, PlaybackInfoChangedEventArgs e)
        => PlaybackChanged?.Invoke(this, EventArgs.Empty);

    private void OnTimelineChanged(object sender, TimelinePropertiesChangedEventArgs e)
        => PlaybackChanged?.Invoke(this, EventArgs.Empty);

    private void OnMediaChanged(object sender, MediaPropertiesChangedEventArgs e)
        => MediaChanged?.Invoke(this, EventArgs.Empty);

    private void AttachPreferredSession()
    {
        if (_manager == null) return;
        var preferred = SelectPreferredSession();
        if (ReferenceEquals(preferred, _session)) return;
        DetachCurrent();
        _session = preferred;
        if (_session != null)
        {
            _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged += OnTimelineChanged;
            _session.MediaPropertiesChanged += OnMediaChanged;
        }
        Log.Info($"SMTC: session ({_mode}) -> {(_session != null ? $"'{_session.SourceAppUserModelId}'" : "none")}");
        MediaChanged?.Invoke(this, EventArgs.Empty);
        PlaybackChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>One SMTC session's selection-relevant surface, split out so the selection
    /// rule can be pinned by --selftest without a real media broker.</summary>
    internal readonly record struct SessionCandidate(string AppId, bool IsSpotify, bool IsPlaying, bool IsCurrent);

    /// <summary>Picks the session index to follow. Spotify mode only accepts a Spotify
    /// session (or none). Any-player mode follows the playing session - ties prefer Spotify,
    /// then the system-current session - and otherwise falls back to the current session,
    /// then Spotify, then the first session.</summary>
    internal static int SelectSessionIndex(IReadOnlyList<SessionCandidate> sessions, MediaSource mode)
    {
        if (sessions.Count == 0) return -1;

        if (mode == MediaSource.Spotify)
        {
            for (int i = 0; i < sessions.Count; i++)
                if (sessions[i].IsSpotify) return i;
            return -1;
        }

        int bestPlaying = -1, firstSpotify = -1, firstCurrent = -1, firstAny = -1;
        for (int i = 0; i < sessions.Count; i++)
        {
            var c = sessions[i];
            if (firstAny < 0) firstAny = i;
            if (c.IsSpotify && firstSpotify < 0) firstSpotify = i;
            if (c.IsCurrent && firstCurrent < 0) firstCurrent = i;
            if (!c.IsPlaying) continue;

            if (bestPlaying < 0) { bestPlaying = i; continue; }
            var best = sessions[bestPlaying];
            if (c.IsSpotify && !best.IsSpotify) bestPlaying = i;
            else if (c.IsSpotify == best.IsSpotify && c.IsCurrent && !best.IsCurrent) bestPlaying = i;
        }

        if (bestPlaying >= 0) return bestPlaying;
        if (firstCurrent >= 0) return firstCurrent;
        if (firstSpotify >= 0) return firstSpotify;
        return firstAny;
    }

    private GlobalSystemMediaTransportControlsSession? SelectPreferredSession()
    {
        try
        {
            var sessions = _manager!.GetSessions();
            if (sessions == null || sessions.Count == 0)
            {
                Log.Debug($"SMTC: no sessions ({_mode})");
                return null;
            }
            var current = _manager.GetCurrentSession();
            var candidates = new List<SessionCandidate>(sessions.Count);
            foreach (var s in sessions)
            {
                string id = s.SourceAppUserModelId ?? "";
                bool playing = false;
                try
                {
                    playing = s.GetPlaybackInfo()?.PlaybackStatus
                        == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                }
                catch { }
                candidates.Add(new SessionCandidate(id, TrackInfo.IsSpotifyApp(id), playing,
                    ReferenceEquals(s, current)));
                Log.Debug($"SMTC: candidate '{id}' spotify={TrackInfo.IsSpotifyApp(id)} playing={playing}");
            }
            int index = SelectSessionIndex(candidates, _mode);
            if (index < 0) return null;
            Log.Debug($"SMTC: picked index {index} ({candidates[index].AppId})");
            return sessions[index];
        }
        catch (Exception ex)
        {
            Log.Error($"SMTC GetSessions: {ex.Message}");
            return null;
        }
    }

    private void DetachCurrent()
    {
        if (_session == null) return;
        try
        {
            _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged -= OnTimelineChanged;
            _session.MediaPropertiesChanged -= OnMediaChanged;
        }
        catch { }
        _session = null;
    }

    public async Task<TrackInfo?> GetCurrentTrackAsync()
    {
        if (!IsInitialized) await InitializeAsync();
        if (_session == null) return null;

        try
        {
            return await ReadTrackAsync();
        }
        catch (Exception ex)
        {
            // A dead session throws a WinRT error ("Thread is running or terminated...");
            // rebuild the manager once and try again instead of going quiet forever.
            Log.Warn($"SMTC read failed ({ex.Message}) - reinitialising");
            await ReinitializeAsync();
            if (_session == null) return null;
            try { return await ReadTrackAsync(); }
            catch (Exception ex2) { Log.Warn($"SMTC read retry: {ex2.Message}"); return null; }
        }
    }

    /// <summary>The whole media-properties surface Windows exposes: Title, Subtitle, Artist,
    /// AlbumArtist, AlbumTitle, TrackNumber, AlbumTrackCount, Genres, PlaybackType, Thumbnail.
    /// There is no track-ID field in it - so an ID can only come from somewhere that publishes
    /// the URI itself. Two places can: the session's source-app identifier, and a player that
    /// writes the link into its title or subtitle. Everything else stays title/artist matching,
    /// which is why that path is the normal one and not the exception.</summary>
    internal static string? SpotifyTrackId(GlobalSystemMediaTransportControlsSessionMediaProperties? props,
                                           string? sourceAppId = null)
    {
        foreach (var field in new[] { sourceAppId, props?.Title, props?.Subtitle })
            if (MatchSpotifyId(field) is { } id) return id;
        return null;
    }

    /// <summary>A 22-character base-62 ID behind an explicit Spotify track URI. The URI form is
    /// required - a bare 22-character token carries nothing that says it is a Spotify track, and
    /// the negative lookahead keeps a longer run from being truncated into a plausible ID.</summary>
    internal static string? MatchSpotifyId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(value,
            @"(?:spotify:track:|open\.spotify\.com/track/)([A-Za-z0-9]{22})(?![A-Za-z0-9])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private async Task<TrackInfo?> ReadTrackAsync()
    {
        if (_session == null) return null;
        var snap = TrackInfo.FromSession(_session);
        try
        {
            var props = await _session.TryGetMediaPropertiesAsync();
            if (props != null)
                return snap with
                {
                    Title = props.Title,
                    Artist = props.Artist,
                    SpotifyId = SpotifyTrackId(props, _session.SourceAppUserModelId),
                    Album = props.AlbumTitle,
                    Thumbnail = props.Thumbnail,
                    ThumbnailCacheKey = $"{_session.SourceAppUserModelId}|{props.Title}|{props.Artist}"
                };
        }
        catch (Exception ex) { Log.Debug($"SMTC props: {ex.Message}"); }
        return snap;
    }

    /// <summary>Cheap clock sync: reads only the playback status and timeline (no media
    /// properties, no artwork), so the lyric clock can be re-anchored often without
    /// touching metadata. Rebuilds the manager once on a dead session, like a full read.</summary>
    public async Task<TrackInfo?> GetTimelineAsync()
    {
        if (!IsInitialized) await InitializeAsync();
        if (_session == null) return null;
        try
        {
            return ReadTimeline();
        }
        catch (Exception ex)
        {
            Log.Warn($"SMTC timeline failed ({ex.Message}) - reinitialising");
            await ReinitializeAsync();
            if (_session == null) return null;
            try { return ReadTimeline(); }
            catch (Exception ex2) { Log.Warn($"SMTC timeline retry: {ex2.Message}"); return null; }
        }
    }

    private TrackInfo? ReadTimeline() => _session == null ? null : TrackInfo.FromSession(_session);

    public async Task TogglePlayPauseAsync()
    {
        if (_session == null) return;
        try { await _session.TryTogglePlayPauseAsync(); }
        catch (Exception ex) { Log.Warn($"SMTC toggle: {ex.Message}"); }
    }

    public async Task NextAsync()
    {
        if (_session == null) return;
        try { await _session.TrySkipNextAsync(); }
        catch (Exception ex) { Log.Warn($"SMTC next: {ex.Message}"); }
    }

    public async Task PreviousAsync()
    {
        if (_session == null) return;
        try { await _session.TrySkipPreviousAsync(); }
        catch (Exception ex) { Log.Warn($"SMTC prev: {ex.Message}"); }
    }

    /// <summary>
    /// Seeks the current playback position to the given time.
    /// </summary>
    public async Task SeekAsync(TimeSpan position)
    {
        if (_session == null) return;
        try
        {
            // TryChangePlaybackPositionAsync takes a position in TICKS (100 ns), not
            // milliseconds — passing ms seeks to ~0. Verified against a live session.
            await _session.TryChangePlaybackPositionAsync(position.Ticks);
            Log.Debug($"SMTC seek → {position:mm\\:ss} ({position.Ticks} ticks)");
        }
        catch (Exception ex) { Log.Warn($"SMTC seek: {ex.Message}"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_manager != null)
            {
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                _manager.SessionsChanged -= OnSessionsChanged;
            }
            DetachCurrent();
            _manager = null;
        }
        catch { }
    }
}
