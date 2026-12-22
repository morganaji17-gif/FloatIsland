using SkiaSharp;
using FloatIsland.Models;
using FloatIsland.Services;
using System.IO;
using Windows.Storage.Streams;

namespace FloatIsland.Overlay;

/// <summary>
/// The <c>--skia</c> overlay: a raw Win32 layered window drawn with Skia, plus the island
/// state machine (collapsed / MUSIC / LYRICS / MENU), SMTC transport, artwork, lyrics,
/// audio bars, hover, auto-collapse, the karaoke sweep, the album wash, the title marquee
/// and a spring-morph for the body geometry (smooth, dt-based).
/// </summary>
internal static class SkiaMode
{
    private static readonly object Gate = new();

    private static Surface _surface = Surface.Collapsed;
    private static Surface _beforeMenu = Surface.Collapsed;
    private static string _title = "", _artist = "";
    private static SKImage? _cover;
    /// <summary>Covers replaced since the last painted frame. They are only disposed on the
    /// frame thread, after the frame that could still reference them has been drawn - a
    /// Dispose from the SMTC callback thread used to pull the pixels out from under
    /// SKImage.ReadPixels and take the process down with an access violation.</summary>
    private static readonly List<SKImage> Retired = new();
    /// <summary>Serialises refreshes: PlaybackChanged, SessionChanged and MediaChanged can all
    /// fire at once, and two overlapping thumbnail swaps are what freed a cover mid-read.</summary>
    private static readonly SemaphoreSlim RefreshGate = new(1, 1);
    private static bool _playing, _hasTrack, _hasLyrics;
    private static LyricsKind _lyricsKind = LyricsKind.None;
    private static bool _lyricsLoading;
    private static string _plainLyrics = "", _lyricsStatus = "", _lyricsCredit = "";
    private static double _progress;
    private static string _elapsed = "--:--", _duration = "--:--";
    private static readonly List<string> Lines = new();
    private static readonly List<TimeSpan> Times = new();
    /// <summary>Inline word timestamps per line (enhanced LRC, TTML), null where the sheet had none.</summary>
    private static readonly List<IReadOnlyList<LrcWord>?> LineWords = new();
    /// <summary>Where each line stops sounding, when the sheet states it (TTML only).</summary>
    private static readonly List<TimeSpan?> LineEnds = new();
    private static int _index = -1;
    private static SpicySpring _scrollSpring = new(0f, 1.65f, 0.88f, 0f);
    /// <summary>Word layout for the active lyric line, plus the index it was built for so a
    /// line change rebuilds it once instead of every frame.</summary>
    private static readonly List<LyricWordSpan> WordSpans = new();
    private static readonly List<WordSpringState> WordSprings = new();
    private static readonly List<WordVisualState> WordVisuals = new();
    private static int _spanIndex = -1;
    private static TimeSpan _spanStart, _spanEnd;
    private static float _lyricsReveal, _lineFade = 1f;
    private static SpicySpring _lineGlowSpring = new(0f, 1.00f, 0.50f, 0f);
    private static int _lastIndex = -1;
    private static TimeSpan _pos, _durationTs;
    private static double _posStampSec;
    private static double _clockDriftMs; // bled smoothly over 300ms (Spicy JITTER_TIME_CONSTANT)
    private static string? _trackKey;
    // Incremented whenever the published track identity changes, including session loss.
    // Async artwork/lyrics work must still match this generation before it can publish.
    private static long _trackGeneration;
    // Cancels the in-flight lyric fetch when the track changes or the source is re-picked,
    // so a slow provider never holds the refresh and never lands on the wrong track.
    private static CancellationTokenSource _lyricsCts = new();

    private static readonly AudioLevels Levels = new();
    private static ProcessLoopbackCapture? _capture;
    private static uint _capturePid;
    private static SKImage? _logo;

    private static OverlayWindow _window = null!;
    private static IslandLayout _hit = new();
    private static IslandRenderer _renderer = null!;
    private static readonly LyricsService Lyrics = new();
    private static readonly SettingsManager Settings = new();
    private static readonly SMTCManager Smtc = new();

    // animated body metrics (px) + velocities
    private static float _mw, _mh, _mr, _mf;
    private static float _vw, _vh, _vr, _vf;
    private static double _lastTickSec;

    private static double NowSec() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    // input / hover / auto-collapse
    private static float _mouseX, _mouseY;
    private static bool _mouseInside;
    private static bool _shown;
    private static float _visAlpha, _visScale = 1f;
    private static long _forceShowUntil;
    /// <summary>Set by the show/hide hotkey: suppresses the automatic "playing" show until the
    /// user toggles it back (or shows the island from the tray).</summary>
    private static bool _manualHidden;
    /// <summary>No media session at all for the active source mode; drives the actionable
    /// collapsed label and its Open/Retry click.</summary>
    private static bool _noPlayer;
    /// <summary>Expiry (Environment.TickCount64) and value shown on the transient Sync OSD.</summary>
    private static long _syncUntil;
    private static int _syncShownMs;
    private const int SyncOsdMs = 1600;
    private static long _leftAt;
    private static long _lastMonCheck;
    private static int _hover = -1, _menuHover = -1;

    // lyric timing nudge + fullscreen hide
    private static int _lyricsOffsetMs;
    private static bool _lyricsSourceExpanded;
    private static bool _fullscreen;
    private static long _lastFsCheck;
    private static long _lastPosSync;

    // animation gate: user toggle AND Windows' "Show animations" setting, polled slowly
    private static bool _animate = true;
    private static bool _sysAnimations = true;
    private static long _lastAnimCheck;

    // album wash
    private static SKColor _tint = new(8, 9, 11);
    private static bool _hasTint;
    private static float _tintAmt, _vtint;
    private static float _washAlpha;
    private static SKColor _washL, _washM, _washR;

    private const uint TimerMs = 8; // ~120 fps with 1ms Windows timer resolution for silky karaoke sweeps
    private const int WinW = 720, WinH = 240;
    private const int CollapseAfterMs = 1500;
    private const int VolumeHoldMs = 1600;

    private static readonly string[] Menu = new string[11];
    private static int _monCount = 1;
    private static float _vol;
    private static bool _volMuted;
    private static long _volumeUntil;

    private static readonly StartupManager Startup = new();

    private static string MenuOutput() =>
        string.IsNullOrWhiteSpace(AudioOutput.DeviceName) ? "Output" : "Output: " + AudioOutput.DeviceName;
    private static string MenuStartup() => "Launch at startup: " + (Startup.IsEnabled ? "On" : "Off");
    private static string MenuHide() => "Hide when stopped: " + (Settings.Current.HideWhenMusicStops ? "On" : "Off");
    private static string MenuFullscreen() => "Hide when fullscreen: " + (Settings.Current.HideWhenFullscreen ? "On" : "Off");
    private static string MenuHotkeys() => "Media hotkeys: " + (Settings.Current.MediaHotkeys ? "On" : "Off");

    private static void RebuildMenu()
    {
        Menu[0] = "Music";
        Menu[1] = "Lyrics";
        Menu[2] = "Lyrics sync";            // special row: -  value  +
        Menu[3] = MenuOutput();
        Menu[4] = MenuStartup();
        Menu[5] = MenuHide();
        Menu[6] = MenuFullscreen();         // get out of the way of games / fullscreen video
        Menu[7] = MenuHotkeys();
        Menu[8] = "Settings";
        Menu[9] = "Collapse";
        Menu[10] = "Exit";
    }

    /// <summary>Media hotkeys drive the active SMTC session through play/pause, next and previous,
    /// with a short peek so the keypress has visible feedback even when playback is paused. The
    /// toggle hotkey hides/shows the island itself.</summary>
    private static void OnHotkey(int id)
    {
        if (id == OverlayWindow.HkToggle)
        {
            ToggleManualHidden();
            return;
        }
        _ = id switch
        {
            OverlayWindow.HkPlayPause => Smtc.TogglePlayPauseAsync(),
            OverlayWindow.HkNext => Smtc.NextAsync(),
            OverlayWindow.HkPrev => Smtc.PreviousAsync(),
            _ => Task.CompletedTask,
        };
        Log.Info($"[skia] hotkey {id} -> smtc");
        _forceShowUntil = Environment.TickCount64 + 2500;
        if (_surface != Surface.Menu) SetSurface(Surface.Collapsed);
    }

    private static void ToggleManualHidden()
    {
        _manualHidden = !_manualHidden;
        if (!_manualHidden)
        {
            _forceShowUntil = Environment.TickCount64 + 4000;
            SetSurface(Surface.Collapsed);
        }
        else
        {
            _forceShowUntil = 0;
        }
        Log.Info($"[skia] manual hidden {_manualHidden}");
    }

    private static void ApplyHotkeys()
    {
        OverlayWindow.UnregisterHotkeys(_window.Handle);
        uint mods = OverlayWindow.ModifiersFor(Settings.Current.HotkeyModifier);
        string modLabel = IslandRenderer.HotkeyModifierLabel(Settings.Current.HotkeyModifier);
        var failed = new List<string>();
        if (Settings.Current.MediaHotkeys)
        {
            if (!_window.RegisterHotkey(OverlayWindow.HkPlayPause, mods, OverlayWindow.VK_SPACE)) failed.Add("Space");
            if (!_window.RegisterHotkey(OverlayWindow.HkNext, mods, OverlayWindow.VK_RIGHT)) failed.Add("Right");
            if (!_window.RegisterHotkey(OverlayWindow.HkPrev, mods, OverlayWindow.VK_LEFT)) failed.Add("Left");
            Log.Info($"[skia] media hotkeys {modLabel}+Space/Right/Left failed=[{string.Join(",", failed)}]");
        }
        else Log.Info("[skia] media hotkeys disabled");

        bool toggleOk = _window.RegisterHotkey(OverlayWindow.HkToggle, mods, OverlayWindow.VK_I);
        if (!toggleOk) failed.Add("I");
        Log.Info($"[skia] toggle hotkey {modLabel}+I={toggleOk}");

        if (failed.Count > 0)
            _window.ShowBalloon(Strings.T("Hotkeys unavailable"),
                $"{Strings.T("Could not register")} {modLabel}+{string.Join("/", failed)} — {Strings.T("another app is already using them.")}",
                warning: true);
    }

    public static void Run()
    {
        Strings.Configure(Settings.Current.UiLanguage);
        _window = new OverlayWindow(WinW, WinH);
        _renderer = new IslandRenderer(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts"));

        float s = (float)_window.Scale;
        _mw = _renderer.CollapsedWidthPx("", s); _mh = 36 * s; _mr = 18 * s; _mf = 16 * s;

        try
        {
            var lp = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
            if (File.Exists(lp)) _logo = SKImage.FromEncodedData(File.ReadAllBytes(lp));
        }
        catch (Exception ex) { Log.Warn("[skia] logo: " + ex.Message); }

        _window.OnFrame = Frame;
        _window.OnLeftClick = Click;
        _window.OnRightClick = () => { _beforeMenu = _surface; SetSurface(Surface.Menu); Log.Info("[skia] menu open"); };
        _window.OnMouseMove = (x, y) => { _mouseInside = true; _mouseX = x; _mouseY = y; };
        _window.OnMouseLeave = () => { _mouseInside = false; _leftAt = Environment.TickCount64; _hover = -1; _menuHover = -1; };
        // Only the body is clickable; the rest of the 900x300 surface lets clicks through.
        _window.HitTest = (x, y) => _hit.Collapse.Width > 0 && Inside(_hit.Collapse, x, y);
        _window.OnLeftDown = BeginSliderDrag;
        _window.OnDrag = ApplySlider;
        _window.OnLeftUp = EndSliderDrag;
        _window.OnWheel = OnWheel;

        _lyricsOffsetMs = IslandTiming.ResolveOffsetMs(Settings.Current.LyricsOffsetMs, null);
        RebuildMenu();

        // Apply the persisted look/placement up front, before the first frame.
        _monCount = OverlayWindow.MonitorCount();
        _window.WindowAlpha = (byte)Math.Round(255 * Math.Clamp(Settings.Current.Opacity, 0.4, 1.0));
        if (Math.Abs(Settings.Current.UiScale - 1.0) > 0.001)
            _window.Resize(WinW * Settings.Current.UiScale, WindowHeightDip() * Settings.Current.UiScale);
        _window.VerticalOffsetDip = Settings.Current.VerticalOffset;
        _window.Anchor = Settings.Current.IslandAnchor;
        _window.HorizontalOffsetDip = Settings.Current.HorizontalOffset;
        _window.PlaceOnMonitor(Settings.Current.MonitorIndex);
        _sysAnimations = OverlayWindow.SystemAnimationsEnabled();
        _animate = Settings.Current.EnableAnimations && _sysAnimations;
        _lastAnimCheck = Environment.TickCount64;

        AudioOutput.Start();
        AudioOutput.VolumeChanged += (v, m) =>
        {
            _vol = v; _volMuted = m;
            _volumeUntil = Environment.TickCount64 + VolumeHoldMs;
            // A change made from inside Volume (drag/wheel/mute) or Update must not bounce the
            // surface stack; Menu stays open too.
            if (_surface is Surface.Volume or Surface.Menu or Surface.Update) return;
            _beforeMenu = _surface;
            SetSurface(Surface.Volume);
        };
        _vol = AudioOutput.Volume; _volMuted = AudioOutput.Muted;

        Smtc.Mode = Settings.Current.MediaSource;
        var smtc = Smtc;
        _ = Task.Run(async () =>
        {
            try
            {
                await smtc.InitializeAsync();
                smtc.PlaybackChanged += (_, _) => _ = RefreshAsync();
                smtc.SessionChanged += (_, _) => _ = RefreshAsync();
                // A track change inside the same session raises MediaPropertiesChanged (not
                // PlaybackChanged), so without this the island kept the previous song - and its
                // lyrics - for however long until the next playback event. This is that delay.
                // The second pass catches Spotify handing out the previous track's metadata
                // for a moment right after the skip.
                smtc.MediaChanged += (_, _) => { _ = RefreshAsync(); _ = RefreshAfterAsync(600); };
                await RefreshAsync();
                if (!smtc.IsSpotifyActive)
                    Log.Info("[skia] no Spotify session yet - launch the Spotify desktop app. " +
                             "The island peeks for a few seconds at startup, then stays hidden until playback.");
            }
            catch (Exception ex) { Log.Error("[skia] smtc: " + ex.Message); }
        });

        // Peek on launch so the user can see the island exists even before Spotify plays.
        // The peek is a preference: with it off the timer still runs and the island appears
        // only when playback, the tray or the hotkey asks for it.
        if (Settings.Current.PeekOnStartup)
        {
            _forceShowUntil = Environment.TickCount64 + 4500;
            _window.Show();
        }
        _window.StartTimer(TimerMs);
        _window.EnableTray(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"),
                           $"Float Island {UpdateService.CurrentLabel} - {Strings.T("left click to show")}");
        _window.TrayMenu = BuildTrayMenu;
        _window.OnTrayCommand = OnTrayCommand;
        _window.OnTrayActivate = () =>
        {
            _manualHidden = false;
            _forceShowUntil = Environment.TickCount64 + 5000;
            SetSurface(Surface.Collapsed);
        };
        _window.OnShowRequested = () =>
        {
            _manualHidden = false;
            _forceShowUntil = Environment.TickCount64 + 6000;
            SetSurface(Surface.Collapsed);
        };
        _window.OnHotkey = OnHotkey;
        ApplyHotkeys();

        // Silent release check a few seconds in, so it never competes with startup.
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(8000); await CheckForUpdatesAsync(userInitiated: false); }
            catch (Exception ex) { Log.Debug("[update] startup check: " + ex.Message); }
        });

        Log.Info($"[skia] overlay running (skia path) {IslandRenderer.VersionLabel()}");
        OverlayWindow.RunLoop();
        OverlayWindow.UnregisterHotkeys(_window.Handle);
        _window.RemoveTray();
        _capture?.Stop();
        Log.Info("[skia] overlay ended");
    }

    // ────────────────────────────────────────────────────────────────────── tray
    private static readonly UpdateService Updater = new();
    private static UpdateService.UpdateInfo? _pendingUpdate;
    private static bool _updateCheckRunning;
    private static volatile bool _downloadingUpdate;
    private static volatile int _updatePercent = -1;
    private static volatile string _updateLabel = "";

    /// <summary>Built fresh on every right-click so the menu reflects live state (startup flag,
    /// a waiting update) instead of whatever was true when the icon was added.</summary>
    private static IReadOnlyList<OverlayWindow.TrayItem> BuildTrayMenu()
    {
        var items = new List<OverlayWindow.TrayItem>
        {
            new(Strings.T("Show island"), Command: "Show island"),
            new("", Separator: true),
            new(Strings.T("Music"), Command: "Music"),
            new(Strings.T("Lyrics"), Command: "Lyrics"),
            new(Strings.T("Settings"), Command: "Settings"),
            new("", Separator: true),
            new(Strings.T("Launch at startup"), Checked: Startup.IsEnabled, Command: "Launch at startup"),
            new(Strings.T("Peek on startup"), Checked: Settings.Current.PeekOnStartup, Command: "Peek on startup"),
            new("", Separator: true),
        };

        // An MSIX install is updated by the App Installer, not by this app downloading a setup
        // binary, so the rows simply are not there.
        if (!UpdateService.IsPackaged)
        {
            items.Add(new(Strings.T("Check for updates"), Command: "Check for updates"));
            if (_pendingUpdate != null)
            {
                items.Add(new($"{Strings.T("Update to")} {_pendingUpdate.Label}\u2026", Command: "Update to"));
                items.Add(new($"{Strings.T("Skip")} {_pendingUpdate.Label}", Command: "Skip"));
            }
            items.Add(new("", Separator: true));
        }

        items.Add(new(Strings.T("Open logs"), Command: "Open logs"));
        items.Add(new(Strings.T("Copy diagnostics"), Command: "Copy diagnostics"));
        items.Add(new($"{Strings.T("About")} Float Island {UpdateService.CurrentLabel}", Command: "About"));
        items.Add(new(Strings.T("Quit"), Command: "Quit"));
        return items;
    }

    private static void OnTrayCommand(int index)
    {
        var items = BuildTrayMenu();
        if (index < 0 || index >= items.Count) return;
        string cmd = items[index].Command ?? items[index].Text;
        Log.Info($"[skia] tray command '{cmd}'");

        switch (cmd)
        {
            case "Show island":
                _manualHidden = false;
                _forceShowUntil = Environment.TickCount64 + 5000;
                SetSurface(Surface.Collapsed);
                return;
            case "Music": ShowSurface(Surface.Music); return;
            case "Lyrics": ShowSurface(Surface.Lyrics); return;
            case "Settings": ShowSurface(Surface.Settings); return;
            case "Launch at startup":
                Startup.IsEnabled = !Startup.IsEnabled;
                RebuildMenu();
                return;
            case "Peek on startup":
                Settings.Current.PeekOnStartup = !Settings.Current.PeekOnStartup;
                Settings.Save();
                Log.Info($"[skia] peek on startup {Settings.Current.PeekOnStartup}");
                return;
            case "Check for updates":
                // A manual check overrides an earlier "Skip this version".
                if (Settings.Current.SkippedUpdateVersion.Length > 0)
                {
                    Settings.Current.SkippedUpdateVersion = string.Empty;
                    Settings.Save();
                }
                _ = CheckForUpdatesAsync(userInitiated: true);
                return;
            case "Update to":
                _ = InstallUpdateAsync();
                return;
            case "Skip":
                SkipPendingUpdate();
                return;
            case "Open logs":
                if (!Log.OpenFolder())
                    _window.ShowBalloon("Float Island", Strings.T("Could not open the log folder."), warning: true);
                return;
            case "Copy diagnostics":
            {
                string report = SupportReport.Build(
                    UpdateService.CurrentLabel,
                    Environment.OSVersion.VersionString,
                    Settings.Current,
                    Smtc.CurrentSession != null,
                    SpotifyLocator.IsRunning(),
                    AudioOutput.DeviceName,
                    Log.CurrentPath,
                    UpdateService.RunningDir);
                if (ClipboardText.Set(report))
                    _window.ShowBalloon("Float Island", Strings.T("Diagnostics copied"));
                else
                    _window.ShowBalloon("Float Island",
                        Strings.T("Could not copy diagnostics to the clipboard."), warning: true);
                return;
            }
            case "About":
                _window.ShowBalloon($"Float Island {UpdateService.CurrentLabel}",
                    Strings.T("Dynamic island for Spotify. Right-click for the menu, click the island to resize it."));
                return;
            case "Quit":
                _window.Close();
                return;
        }
    }

    /// <summary>Surfaces a panel even while nothing is playing (the island is otherwise hidden).</summary>
    private static void ShowSurface(Surface surface)
    {
        _manualHidden = false;
        _forceShowUntil = Environment.TickCount64 + 8000;
        SetSurface(surface);
        if (!_window.IsVisible) _window.Show();
    }

    /// <summary>Background release check. Silent on success unless the user asked for it.</summary>
    private static async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (UpdateService.IsPackaged)
        {
            Log.Info("[update] skipped: this is an MSIX install, Windows updates it");
            if (userInitiated)
                _window.ShowBalloon("Float Island",
                    Strings.T("This is a packaged (MSIX) install - Windows keeps it up to date."));
            return;
        }

        if (_updateCheckRunning) return;
        _updateCheckRunning = true;
        try
        {
            if (userInitiated) _window.ShowBalloon("Float Island", Strings.T("Checking for updates\u2026"));
            _pendingUpdate = await Updater.CheckAsync(UpdateService.Current);

            if (_pendingUpdate != null &&
                UpdateService.IsVersionSkipped(_pendingUpdate.Version, Settings.Current.SkippedUpdateVersion))
            {
                Log.Info($"[update] {_pendingUpdate.Label} skipped by user");
                _pendingUpdate = null;
            }

            if (_pendingUpdate == null)
            {
                if (userInitiated)
                    _window.ShowBalloon("Float Island",
                        $"{Strings.T("You are on the latest version")} ({UpdateService.CurrentLabel}).");
                return;
            }

            _window.ShowBalloon(Strings.T("Update available"),
                $"Float Island {_pendingUpdate.Label} {Strings.T("is out. Right-click the tray icon and choose Update to install it.")}");
        }
        catch (Exception ex) { Log.Debug("[update] " + ex.Message); }
        finally { _updateCheckRunning = false; }
    }

    /// <summary>Remembers the offered release as skipped so background checks stay quiet.
    /// A manual "Check for updates" clears it again.</summary>
    private static void SkipPendingUpdate()
    {
        var info = _pendingUpdate;
        if (info == null) return;
        string version = $"{info.Version.Major}.{info.Version.Minor}.{info.Version.Build}";
        Settings.Current.SkippedUpdateVersion = version;
        Settings.Save();
        _pendingUpdate = null;
        Log.Info($"[update] skipped {version}");
        _window.ShowBalloon(Strings.T("Update skipped"),
            $"Float Island {info.Label} {Strings.T("will not be offered again. Choose Check for updates to re-enable.")}");
    }

    /// <summary>Downloads the setup asset and hands over to it. Falls back to the release page
    /// when the release carries nothing the app can install by itself, or when this copy is not
    /// a registered install to upgrade in place.</summary>
    private static async Task InstallUpdateAsync()
    {
        var info = _pendingUpdate;
        if (info == null) { _ = CheckForUpdatesAsync(userInitiated: true); return; }

        if (!info.SelfInstallable)
        {
            _window.ShowBalloon("Float Island", $"{Strings.T("Opening the")} {info.Label} {Strings.T("download page")}\u2026");
            UpdateService.OpenReleasePage(info.PageUrl);
            return;
        }

        // A portable copy has no install to upgrade. Handing it to Setup.exe with no target
        // would install a second Float Island elsewhere and leave this one behind, so say so
        // and point at the download instead.
        string? target = UpdateService.InstalledDir();
        if (target == null)
        {
            Log.Info("[update] portable copy - not self-installing");
            _window.ShowBalloon(Strings.T("Portable copy"),
                $"{Strings.T("This copy runs from")} {UpdateService.RunningDir}. {Strings.T("Opening the")} {info.Label} {Strings.T("download page")} - {Strings.T("unzip it over the same folder to update.")}");
            UpdateService.OpenReleasePage(info.PageUrl);
            return;
        }

        _window.ShowBalloon(Strings.T("Downloading update"),
            $"Float Island {info.Label} \u2014 {Strings.T("the app closes, updates in place and restarts.")}");

        // The download lives in its own island surface with a real byte counter, instead of
        // going quiet behind a single balloon that disappears after a few seconds.
        if (_surface is not (Surface.Update or Surface.Volume or Surface.Menu)) _beforeMenu = _surface;
        _updateLabel = $"{Strings.T("Downloading")} {info.Label}\u2026";
        _updatePercent = -1;
        _downloadingUpdate = true;
        SetSurface(Surface.Update);

        try
        {
            int lastBucket = -1;
            long lastTip = 0;
            bool ok = await Updater.DownloadAndRunInstallerAsync(info, target, (received, total) =>
            {
                int pct = UpdateService.PercentOf(received, total);
                _updatePercent = pct;
                if (pct >= 0)
                {
                    int bucket = pct / 25;
                    if (bucket != lastBucket)
                    {
                        lastBucket = bucket;
                        Log.Info($"[update] download {pct}% ({received}/{total} bytes)");
                    }
                }
                long now = Environment.TickCount64;
                if (now - lastTip >= 250)
                {
                    lastTip = now;
                    _window.UpdateTrayTip(pct >= 0
                        ? $"Float Island - {Strings.T("Downloading")} {info.Label} ({pct}%)"
                        : $"Float Island - {Strings.T("Downloading")} {info.Label}");
                }
            });

            if (ok)
            {
                Log.Info($"[update] handing over to the installer for '{target}'");
                _window.Close();     // the installer replaces the files this process is holding open
            }
            else
            {
                _window.ShowBalloon(Strings.T("Update failed"),
                    Strings.T("Could not download the installer. Opening the release page."),
                    warning: true);
                UpdateService.OpenReleasePage(info.PageUrl);
            }
        }
        finally
        {
            _downloadingUpdate = false;
            _updatePercent = -1;
            _window.UpdateTrayTip($"Float Island {UpdateService.CurrentLabel} - {Strings.T("left click to show")}");
        }
    }

    // ────────────────────────────────────────────────────────────────────── frame
    private static bool Frame()
    {
        long now = Environment.TickCount64;
        double nowSec = NowSec();
        float dt = _lastTickSec <= 0 ? 1f / 120f : Math.Clamp((float)(nowSec - _lastTickSec), 0.0005f, 0.05f);
        _lastTickSec = nowSec;

        // Bleed any pending SMTC clock drift smoothly over 300ms (Spicy JITTER_TIME_CONSTANT)
        // so periodic SMTC resyncs never cause a single-frame hiccup in the karaoke sweep.
        if (_playing && Math.Abs(_clockDriftMs) > 0.25)
        {
            lock (Gate)
            {
                double step = IslandTiming.DriftBleedStep(_clockDriftMs, dt);
                _pos += TimeSpan.FromMilliseconds(step);
                if (_pos < TimeSpan.Zero) _pos = TimeSpan.Zero;
                _clockDriftMs -= step;
                if (Math.Abs(_clockDriftMs) <= 0.25) _clockDriftMs = 0;
            }
        }

        // Respect Windows' "Show animations" accessibility setting; polled every couple of
        // seconds (one cheap P/Invoke) so flipping it takes effect without a restart.
        if (now - _lastAnimCheck > 2000)
        {
            _lastAnimCheck = now;
            _sysAnimations = OverlayWindow.SystemAnimationsEnabled();
        }
        _animate = Settings.Current.EnableAnimations && _sysAnimations;

        TickIndex();

        // Re-anchor the extrapolated lyric clock against SMTC about once a second while
        // playing. SMTC updates arrive in chunks, so only correct when its sample differs
        // materially from the local clock; tiny sampling jitter should not ripple the sweep.
        if (_playing && now - _lastPosSync > 1000)
        {
            _lastPosSync = now;
            _ = ResyncClockAsync();
        }

        // Get out of the way of fullscreen apps (games, fullscreen video), polled cheaply.
        if (now - _lastFsCheck > 500)
        {
            _lastFsCheck = now;
            bool was = _fullscreen;
            _fullscreen = Settings.Current.HideWhenFullscreen && OverlayWindow.ForegroundIsFullscreen(_window.Handle);
            if (_fullscreen != was) Log.Info($"[skia] foreground fullscreen={_fullscreen}");
        }

        // Show/hide with a fade + shrink (instant ShowWindow on start, animated on pause).
        bool forced = now < _forceShowUntil;
        bool want = !_manualHidden && !_fullscreen
            && (_playing || (!Settings.Current.HideWhenMusicStops && _hasTrack) || forced || _downloadingUpdate);
        if (want && !_shown)
        {
            _shown = true; _visAlpha = 0f; _window.Show2();
            Log.Info($"[skia] show (playing={_playing} track={_hasTrack} forced={forced})");
        }
        if (_shown)
        {
            _visAlpha = want ? Math.Min(1f, _visAlpha + dt / 0.22f)
                             : Math.Max(0f, _visAlpha - dt / 0.18f);
            if (!want && _visAlpha <= 0.001f)
            {
                _window.Hide(); _shown = false;
                Log.Info(_fullscreen ? "[skia] hide (foreground fullscreen)" : "[skia] hide (idle: nothing playing)");
            }
        }
        if (!_shown) { _window.SetFrameInterval(200); return false; }
        _visScale = 0.70f + 0.30f * _visAlpha;

        // the volume surface auto-dismisses back to whatever was showing before
        if (_surface == Surface.Volume && now > _volumeUntil) SetSurface(_beforeMenu);
        // the update surface lives only for the length of the download
        if (_surface == Surface.Update && !_downloadingUpdate) SetSurface(_beforeMenu);
        // the lyric-sync OSD is transient and returns to the surface that was showing
        if (_surface == Surface.Sync && now > _syncUntil) SetSurface(_beforeMenu);

        if (Settings.Current.MonitorIndex < 0 && now - _lastMonCheck > 300) { _lastMonCheck = now; _window.FollowCursorMonitor(); }

        if (!_mouseInside && _surface != Surface.Collapsed && _surface != Surface.Menu
            && _surface != Surface.Settings && _surface != Surface.Volume && _surface != Surface.Update
            && _surface != Surface.Sync
            && _leftAt != 0 && now - _leftAt > CollapseAfterMs)
            SetSurface(Surface.Collapsed);

        float s = (float)_window.Scale * (float)Settings.Current.UiScale;
        var f = new IslandFrame { Surface = _surface, MenuLabels = Menu, CatPhase = (float)nowSec, Logo = _logo };

        lock (Gate)
        {
            // The frame that could still have referenced these has already been painted, so
            // this is the safe point to free a cover that was swapped out by a refresh.
            if (Retired.Count > 0)
            {
                foreach (var old in Retired) old.Dispose();
                Retired.Clear();
            }
            f.Title = _title; f.Artist = _artist; f.Cover = _cover;
            f.Playing = _playing; f.HasTrack = _hasTrack; f.Progress = _progress;
            f.Elapsed = _elapsed; f.Duration = _duration;
            f.HasLyrics = _hasLyrics;
            f.LyricsKind = _lyricsKind;
            f.LyricsLoading = _lyricsLoading;
            f.PlainLyrics = _plainLyrics;
            f.LyricsStatus = _lyricsStatus;
            f.LyricsCredit = _lyricsCredit;
            f.LyricsSource = Settings.Current.LyricsSource;
            f.LyricsSourceExpanded = _lyricsSourceExpanded;
            f.Lines = new List<string>(Lines);
            f.LyricIndex = _index;
            f.LyricLine = _index >= 0 && _index < Lines.Count ? Lines[_index] : "";
            f.Line = !string.IsNullOrEmpty(f.LyricLine)
                ? f.LyricLine
                : _noPlayer
                    ? IslandRenderer.NoPlayerLabel(Settings.Current.MediaSource)
                    : !string.IsNullOrWhiteSpace(_title)
                        ? (string.IsNullOrWhiteSpace(_artist) ? _title : _title + " \u2014 " + _artist)
                        : IslandRenderer.WaitingLabel(Settings.Current.MediaSource);
            f.NoPlayer = _noPlayer;
            f.SyncOffsetMs = _syncShownMs;
            bool visualizer = Settings.Current.VisualizerEnabled;
            if (visualizer && _playing) _capture?.ReadSnapshot(Levels);
            f.Bars = visualizer ? Levels.Bars : null;
            f.AudioActive = visualizer && _playing && Levels.Active;
            f.Beat = visualizer ? Levels.Beat : 0f;
            f.LyricsOffsetMs = _lyricsOffsetMs;
            f.Volume = _vol; f.VolumeMuted = _volMuted;
            f.VisualizerStyle = Settings.Current.VisualizerStyle;
            f.UpdateProgress = _updatePercent < 0 ? -1f : _updatePercent / 100f;
            f.UpdateLabel = _updateLabel;
        }

        // ── page reveal (staggered lyric rows) + active-line fade
        if (_surface == Surface.Lyrics) _lyricsReveal = Math.Min(1f, _lyricsReveal + dt / 0.45f);
        else _lyricsReveal = 0f;
        f.LyricsReveal = _lyricsReveal;

        if (_index != _lastIndex) { _lastIndex = _index; _lineFade = 0f; }
        _lineFade = Math.Min(1f, _lineFade + dt / 0.28f);
        f.LineFade = _lineFade;

        // karaoke reveal (computed first so line glow and word springs use the current frame's playhead)
        f.Karaoke = KaraokeProgress();
        f.WordKaraoke = WordKaraokeProgress();
        f.Animate = _animate;

        // Spicy-style line glow: analytical spring (1.00 Hz / 0.50) riding the active line's
        // midpoint bloom envelope. Armed on the lyrics page and collapsed pill while playing.
        bool glowSurface = _surface is Surface.Lyrics or Surface.Collapsed;
        float glowTarget = glowSurface && _index >= 0 && _playing
            ? _lineFade * IslandRenderer.LineGlowAt(f.Karaoke)
            : 0f;
        _lineGlowSpring.SetGoal(glowTarget);
        f.LineGlow = Math.Clamp(_lineGlowSpring.Step(dt, f.Animate), 0f, 1.2f);

        // word-by-word layout + per-word analytical springs (scale, y-offset, glow), and interlude dots
        RebuildWordSpans();
        StepWordSprings(f.WordKaraoke, dt, f.Animate);
        f.Words = WordSpans;
        f.WordStates = WordVisuals;
        f.Interlude = InterludeRunning() ? 1f : 0f;

        // body targets + spring
        float targetW = _surface == Surface.Collapsed ? _renderer.CollapsedWidthPx(f.Line, s)
                     : _surface == Surface.Music ? 432 * s
                     : _surface == Surface.Lyrics ? 576 * s
                     : _surface == Surface.Volume ? 236 * s
                     : _surface == Surface.Sync ? 300 * s
                     : _surface == Surface.Update ? 300 * s : 316 * s;
        float targetH = _surface == Surface.Collapsed ? 36 * s
                     : _surface == Surface.Menu ? IslandRenderer.MenuHeightPx(Menu.Length) * s
                     : _surface == Surface.Settings ? IslandRenderer.SettingsHeightPx(_lyricsSourceExpanded) * s
                     : _surface == Surface.Volume ? 44 * s
                     : _surface == Surface.Sync ? 44 * s
                     : _surface == Surface.Update ? 72 * s : 176 * s;
        float targetR = _surface == Surface.Collapsed ? 18 * s : _surface == Surface.Menu ? 26 * s
                     : _surface == Surface.Settings ? 28 * s
                     : _surface == Surface.Volume ? 22 * s
                     : _surface == Surface.Sync ? 22 * s
                     : _surface == Surface.Update ? 24 * s : 32 * s;
        float targetF = _surface == Surface.Collapsed || _surface == Surface.Volume || _surface == Surface.Sync
                     ? 16 * s
                     : _surface == Surface.Update ? 22 * s : 28 * s;

        Step(targetW, ref _mw, ref _vw, dt);
        Step(targetH, ref _mh, ref _vh, dt);
        Step(targetR, ref _mr, ref _vr, dt);
        Step(targetF, ref _mf, ref _vf, dt);

        _scrollSpring.SetGoal(0f);
        f.LyricScroll = _scrollSpring.Step(dt, f.Animate);
        f.DotsActive = _surface == Surface.Lyrics ? 1 : 0;

        // title marquee
        f.MarqueeOffset = MarqueeOffset(f.Title, _surface, s, now);

        // album wash (lyrics page only)
        UpdateWash(f, dt);

        // body follows the album colour
        float tintTarget = _hasTint ? 0.62f : 0f;
        Step(tintTarget, ref _tintAmt, ref _vtint, dt);
        f.Tint = _tint;
        f.TintAmount = _tintAmt;

        // Idle optimisation: the 8 ms tick only earns its keep while something is moving.
        // Paused, fully settled and untouched drops to a 50 ms tick (~20 fps) instead of
        // repainting an identical frame 120 times a second.
        bool interacting = _mouseInside || _dragScale || _dragOpacity || _dragVolume || _downloadingUpdate;
        bool settled = Math.Abs(_mw - targetW) < 0.5f && Math.Abs(_mh - targetH) < 0.5f
            && Math.Abs(_mr - targetR) < 0.5f && Math.Abs(_mf - targetF) < 0.5f
            && Math.Abs(_visAlpha - (want ? 1f : 0f)) < 0.001f
            && Math.Abs(_tintAmt - tintTarget) < 0.001f
            && _washAlpha < 0.01f
            && f.LineGlow < 0.01f
            && f.MarqueeOffset >= -0.5f;
        _window.SetFrameInterval((uint)IslandTiming.FrameIntervalMs(_playing, settled, interacting));

        // hover
        f.Hover = _mouseInside ? HitControl(_mouseX, _mouseY) : -1;
        f.MenuHover = _mouseInside && _surface == Surface.Menu ? HitMenuRow(_mouseX, _mouseY) : -1;
        _hover = f.Hover; _menuHover = f.MenuHover;
        bool settingsHot = _mouseInside && _surface == Surface.Settings && SettingsHot(_mouseX, _mouseY);
        bool volumeHot = _mouseInside && _surface == Surface.Volume
            && (Inside(_hit.VolumeMute, _mouseX, _mouseY) || Inside(_hit.VolumeTrack, _mouseX, _mouseY));
        _window.CursorKind = (_surface == Surface.Collapsed || f.Hover >= 0 || f.MenuHover >= 0 || settingsHot || volumeHot) ? 1 : 0;

        // Settings surface: live values + the fixed accent theme (null = follow cover art).
        f.UiScale = Settings.Current.UiScale;
        f.Opacity = Settings.Current.Opacity;
        f.MonitorIndex = Settings.Current.MonitorIndex;
        f.MonitorCount = _monCount;
        f.Accent = Settings.Current.Accent;
        f.Language = Settings.Current.UiLanguage;
        f.MediaSource = Settings.Current.MediaSource;
        f.HotkeyModifier = Settings.Current.HotkeyModifier;
        f.Anchor = Settings.Current.IslandAnchor;
        f.HorizontalOffset = Settings.Current.HorizontalOffset;
        f.AccentOverride = Settings.Current.Accent == AccentMode.Album
            ? null : IslandRenderer.AccentColorFor(Settings.Current.Accent);

        // The window has to cover the body about to be drawn, plus a body still springing out of
        // a taller surface - see FitWindowHeight.
        FitWindowHeight(s, _mh, targetH);

        var morph = new IslandMorph
        {
            BodyW = _mw * _visScale, BodyH = _mh * _visScale,
            Radius = _mr * _visScale, Flare = _mf * _visScale,
            Alpha = _visAlpha
        };
        var info = new SKImageInfo(_window.Width, _window.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info, _window.Bits, _window.Stride);
        if (surface == null) return false;
        _renderer.Render(surface.Canvas, _window.Width, _window.Height, s, f, _hit, morph);
        surface.Canvas.Flush();

        // Only the body catches the mouse. The shadow/glow halo is alpha > 0 in the layered
        // window, and WM_NCHITTEST's HTTRANSPARENT never crossed into another process, so the
        // halo silently ate clicks aimed at the app underneath. Poll the pointer and flip
        // WS_EX_TRANSPARENT: off over the body, on everywhere else.
        var (px, py, overBody) = _window.PollPointer();
        if (overBody)
        {
            _mouseInside = true; _mouseX = px; _mouseY = py;
        }
        else if (_mouseInside)
        {
            _mouseInside = false; _leftAt = now; _hover = -1; _menuHover = -1;
        }
        return true;
    }

    /// <summary>Pulls the playback clock from SMTC (status + timeline only) and re-anchors
    /// <see cref="_pos"/>, so a sparse timeline-event stream cannot let the lyric sweep drift
    /// away from the audio.</summary>
    private static async Task ResyncClockAsync()
    {
        try
        {
            var t = await Smtc.GetTimelineAsync();
            if (t == null || t.Status != 2) return;
            lock (Gate)
            {
                double nowSec = NowSec();
                var projected = IslandTiming.Project(_pos, _posStampSec, _playing, nowSec);
                double errMs = (t.Position - projected).TotalMilliseconds;
                if (Math.Abs(errMs) >= 500.0)
                {
                    _pos = t.Position;
                    _posStampSec = nowSec;
                    _clockDriftMs = 0;
                }
                else if (Math.Abs(errMs) >= 45.0)
                {
                    // Queue smooth 300ms low-pass correction instead of a single-frame jump
                    _clockDriftMs = errMs;
                }

                _playing = true;
                var displayPos = LivePosition();
                if (t.Duration > TimeSpan.Zero)
                {
                    _durationTs = t.Duration;
                    _progress = Math.Clamp(displayPos.TotalMilliseconds / t.Duration.TotalMilliseconds, 0, 1);
                    _duration = Fmt(t.Duration);
                    _elapsed = Fmt(displayPos);
                }
            }
        }
        catch (Exception ex) { Log.Debug($"[skia] clock resync: {ex.Message}"); }
    }

    internal static TimeSpan CorrectTimelinePosition(TimeSpan projected, TimeSpan sample)
    {
        var error = sample - projected;
        var correctionMs = Math.Clamp(error.TotalMilliseconds, 0, 1000) * 0.35;
        return projected + TimeSpan.FromMilliseconds(correctionMs);
    }

    /// <summary>Bidirectional Spicy-style low-pass clock sync (JITTER_RESYNC_THRESHOLD = 500 ms).
    /// Large seeks/drifts (> 500 ms) lock immediately; moderate forward/backward drift eases smoothly
    /// so lyrics never stay permanently ahead of or behind the vocal; tiny SMTC jitter (&lt; 60 ms)
    /// is ignored so the karaoke sweep glides at constant velocity.</summary>
    internal static TimeSpan SyncTimelinePosition(TimeSpan projected, TimeSpan sample)
    {
        double errMs = (sample - projected).TotalMilliseconds;
        if (Math.Abs(errMs) >= 500.0) return sample;
        if (Math.Abs(errMs) < 60.0) return projected;
        double gain = errMs > 0 ? 0.35 : 0.22;
        return projected + TimeSpan.FromMilliseconds(errMs * gain);
    }

    private static void Step(float target, ref float v, ref float vel, float dt)
    {
        if (!_animate) { v = target; vel = 0; return; }
        // stiffness/damping tuned for a soft, non-overshooting settle (~0.35 s)
        vel += ((target - v) * 240f - vel * 25f) * dt;
        v += vel * dt;
        if (Math.Abs(target - v) < 0.05f && Math.Abs(vel) < 0.4f) { v = target; vel = 0; }
    }

    /// <summary>The playback clock as of right now. <see cref="_pos"/> is only true as of
    /// <see cref="_posStamp"/>, so while playing the elapsed time is added on top; paused it
    /// must not move at all. The lyric offset is subtracted here, so a positive value shows a
    /// line that many milliseconds later (menu row "Lyrics sync").</summary>
    private static TimeSpan LivePosition()
    {
        var pos = _pos;
        if (_playing && _posStampSec > 0)
            pos += TimeSpan.FromSeconds(Math.Max(0.0, NowSec() - _posStampSec));
        pos -= TimeSpan.FromMilliseconds(_lyricsOffsetMs);
        if (pos < TimeSpan.Zero) return TimeSpan.Zero;
        return _durationTs > TimeSpan.Zero && pos > _durationTs ? _durationTs : pos;
    }

    /// <summary>The window the active line is sung over: its start, and its end - stated by a
    /// word-timed sheet (TTML), estimated from the character count otherwise, and in both cases
    /// never allowed to run into the next line. Whatever gap is left over is the interlude.</summary>
    private static (TimeSpan Start, TimeSpan End) LineWindow()
    {
        if (_index < 0 || _index >= Lines.Count || _index >= Times.Count) return (TimeSpan.Zero, TimeSpan.Zero);
        var start = Times[_index];
        var next = _index + 1 < Times.Count ? Times[_index + 1] : _durationTs;

        var words = _index < LineWords.Count ? LineWords[_index] : null;
        var lastWord = words is { Count: > 0 } ws ? ws[^1] : null;
        var lineEnd = _index < LineEnds.Count ? LineEnds[_index] : null;
        var knownEnd = lineEnd ?? lastWord?.End;

        return (start, LrclibProvider.WritableEnd(start, next, Lines[_index], knownEnd, lastWord?.Time));
    }

    private static void RebuildWordSpans()
    {
        var (start, end) = LineWindow();
        if (_index == _spanIndex && start == _spanStart && end == _spanEnd) return;
        _spanIndex = _index; _spanStart = start; _spanEnd = end;

        WordSpans.Clear();
        WordSprings.Clear();
        WordVisuals.Clear();
        if (_index < 0 || _index >= Lines.Count || end <= start) return;
        WordSpans.AddRange(LrclibProvider.WordSpans(
            new LrcLine(start, Lines[_index], _index < LineWords.Count ? LineWords[_index] : null,
                        _index < LineEnds.Count ? LineEnds[_index] : null), start, end));
        for (int i = 0; i < WordSpans.Count; i++)
        {
            WordSprings.Add(WordSpringState.CreateResting());
            WordVisuals.Add(new WordVisualState(SpicyCurves.IdleScale, SpicyCurves.IdleYOffset, 0f));
        }
    }

    private static void StepWordSprings(float wordKaraoke, float dt, bool animate)
    {
        if (WordSprings.Count != WordSpans.Count)
        {
            WordSprings.Clear();
            WordVisuals.Clear();
            for (int i = 0; i < WordSpans.Count; i++)
            {
                WordSprings.Add(WordSpringState.CreateResting());
                WordVisuals.Add(new WordVisualState(SpicyCurves.IdleScale, SpicyCurves.IdleYOffset, 0f));
            }
        }
        double lineMs = Math.Max(1.0, (_spanEnd - _spanStart).TotalMilliseconds);
        for (int i = 0; i < WordSpans.Count; i++)
        {
            var span = WordSpans[i];
            float p = IslandRenderer.WordReveal(wordKaraoke, span);
            double wordMs = (span.To - span.From) * lineMs;
            bool emphasized = wordMs >= 650.0;
            var state = WordSprings[i];
            WordVisuals[i] = state.Step(p, dt, animate, emphasized);
            WordSprings[i] = state;
        }
    }

    /// <summary>One normalized playhead per word. In TTML, the spoken word includes its own
    /// stated end, so a held note remains fully lit until the voice lets go; LRC words end at the
    /// next word's start and estimated words keep the line's evenly distributed fallback.</summary>
    private static float WordKaraokeProgress()
    {
        if (_index < 0 || _index >= Lines.Count || !_playing || WordSpans.Count == 0) return KaraokeProgress();
        return WordKaraokeProgressAt(LivePosition(), LineWindow(), WordSpans);
    }

    internal static float WordKaraokeProgressAt(TimeSpan position,
        (TimeSpan Start, TimeSpan End) window, IReadOnlyList<LyricWordSpan> spans)
    {
        if (spans.Count == 0) return 1f;
        double lineMs = Math.Max(1, (window.End - window.Start).TotalMilliseconds);
        double progress = (position - window.Start).TotalMilliseconds / lineMs;
        return Math.Clamp((float)progress, 0f, 1f);
    }

    /// <summary>True once the active line has finished sounding and a real gap runs to the next
    /// one - Spicy's 3 s floor, below which the dots would be noise.</summary>
    private static bool InterludeRunning()
    {
        if (!_playing || _index < 0 || _index + 1 >= Times.Count) return false;
        var (_, end) = LineWindow();
        var pos = LivePosition();
        return pos >= end && (Times[_index + 1] - pos).TotalSeconds >= 3.0;
    }

    private static float KaraokeProgress()
    {
        if (string.IsNullOrEmpty(_title)) return 1f;
        if (_index < 0 || _index >= Lines.Count) return 1f;                 // title line: fully shown
        if (!_playing) return 1f;
        var (start, end) = LineWindow();
        double span = (end - start).TotalMilliseconds;
        var pos = LivePosition();
        return span <= 1 ? 1f : (float)Math.Clamp((pos - start).TotalMilliseconds / span, 0, 1);
    }

    private static float MarqueeOffset(string title, Surface surf, float s, long now)
    {
        if (surf != Surface.Music && surf != Surface.Lyrics) return 0;
        float colW = surf == Surface.Music ? 400 * s : (576 - 32 - 1) / 2f * s;
        float tw = colW - (64 + 14 + 12) * s;
        float w = _renderer.Measure(IslandRenderer.SKTypefaceKind.Semi, title, 15 * s);
        if (w <= tw + 1) return 0;

        float overflow = w - tw;
        const double period = 6.0;
        double phase = (now % (long)(period * 1000)) / (period * 1000.0);
        double tri = phase < 0.5 ? phase * 2 : (1 - phase) * 2;   // 0→1→0
        return (float)(-overflow * tri);
    }

    private static void UpdateWash(IslandFrame f, float dt)
    {
        float target = _surface == Surface.Lyrics ? 1f : 0f;
        _washAlpha += (target - _washAlpha) * Math.Min(1f, dt * 5f);
        if (_washAlpha < 0.01f) _washAlpha = 0;

        f.WashAlpha = _washAlpha;
        f.WashLeft = _washL; f.WashMid = _washM; f.WashRight = _washR;
    }

    // ──────────────────────────────────────────────────────────────────── wash tint
    private static void ComputeTint(SKImage? img, long generation)
    {
        var tint = new SKColor(8, 9, 11);
        bool hasTint = false;
        try
        {
            if (img != null && img.Width > 0 && img.Height > 0)
            {
                // Sample through a 64x64 raster surface instead of SKBitmap.FromImage. FromImage
                // copies the whole decoded image through sk_image_read_pixels, and when the cover
                // was swapped and disposed by another refresh mid-copy the native read walked into
                // freed memory and killed the process with 0xc0000005. Here the source is a local
                // the caller owns for the whole call, and only 64x64 pixels are ever touched.
                int w = Math.Min(img.Width, 64), h = Math.Min(img.Height, 64);
                var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var surface = SKSurface.Create(info);
                if (surface != null)
                {
                    surface.Canvas.Clear(SKColors.Black);
                    using (var paint = new SKPaint { IsAntialias = false })
                        surface.Canvas.DrawImage(img, new SKRect(0, 0, w, h), paint);
                    surface.Canvas.Flush();
                    using var pix = surface.PeekPixels();
                    if (pix != null)
                    {
                        long r = 0, g = 0, b = 0, n = 0, sr = 0, sg = 0, sb = 0, sn = 0;
                        for (int y = 0; y < h; y++)
                            for (int x = 0; x < w; x++)
                            {
                                var p = pix.GetPixelColor(x, y);
                                r += p.Red; g += p.Green; b += p.Blue; n++;
                                int mx = Math.Max(p.Red, Math.Max(p.Green, p.Blue)), mn = Math.Min(p.Red, Math.Min(p.Green, p.Blue));
                                if (mx > 0 && mx - mn > 40) { sr += p.Red; sg += p.Green; sb += p.Blue; sn++; }
                            }
                        if (n > 0)
                        {
                            tint = sn > 0 ? new SKColor((byte)(sr / sn), (byte)(sg / sn), (byte)(sb / sn))
                                          : new SKColor((byte)(r / n), (byte)(g / n), (byte)(b / n));
                            hasTint = true;
                        }
                    }
                }
            }
        }
        catch (Exception ex) { Log.Debug("[skia] tint: " + ex.Message); }

        // Keep light covers from turning the island a washed-out grey: darken a bright tint
        // while preserving its hue, so white/cream art still reads as a dark tinted surface.
        if (hasTint) tint = DarkenIfBright(tint);

        var baseC = new SKColor(8, 9, 11);
        double k = 0.62;
        var left = Mix(baseC, tint, k);
        while (k > 0.02 && Contrast(SKColors.White, left) < 4.6) { k -= 0.02; left = Mix(baseC, tint, k); }
        double kr = Math.Min(k * 0.55, 0.34);
        var right = Mix(baseC, tint, kr);
        while (kr > 0 && Contrast(Mix(right, SKColors.White, 0.62), right) < 4.6)
        {
            kr = Math.Max(kr - 0.02, 0); right = Mix(baseC, tint, kr);
        }

        lock (Gate)
        {
            if (generation != _trackGeneration) return;
            _tint = tint; _hasTint = hasTint;
            _washL = left; _washR = right; _washM = Mix(left, right, 0.5);
        }
        Log.Info($"[skia] tint #{tint.Red:X2}{tint.Green:X2}{tint.Blue:X2} hasTint={hasTint}");
    }

    /// <summary>Swaps the cover and retires the old one. The old image is not disposed here:
    /// the frame thread may still be drawing it, or a frame may have snapshotted it.</summary>
    private static bool PublishCover(SKImage? img, long generation)
    {
        lock (Gate)
        {
            if (generation != _trackGeneration)
            {
                img?.Dispose();
                return false;
            }
            if (_cover != null) Retired.Add(_cover);
            _cover = img;
            return true;
        }
    }

    private static SKColor DarkenIfBright(SKColor c)
    {
        double lum = 0.2126 * Lin(c.Red / 255.0) + 0.7152 * Lin(c.Green / 255.0) + 0.0722 * Lin(c.Blue / 255.0);
        if (lum <= 0.35) return c;
        double f = 0.35 / lum;
        return new SKColor((byte)Math.Min(255, c.Red * f), (byte)Math.Min(255, c.Green * f), (byte)Math.Min(255, c.Blue * f));
    }

    private static SKColor Mix(SKColor a, SKColor b, double k) => new(
        (byte)Math.Round(a.Red + (b.Red - a.Red) * k),
        (byte)Math.Round(a.Green + (b.Green - a.Green) * k),
        (byte)Math.Round(a.Blue + (b.Blue - a.Blue) * k));

    private static double Lin(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    private static double Lum(SKColor c) => 0.2126 * Lin(c.Red / 255.0) + 0.7152 * Lin(c.Green / 255.0) + 0.0722 * Lin(c.Blue / 255.0);
    private static double Contrast(SKColor a, SKColor b)
    {
        double la = Lum(a), lb = Lum(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    // ──────────────────────────────────────────────────────────────────── input
    private static int HitControl(float x, float y)
    {
        if (_surface != Surface.Music && _surface != Surface.Lyrics) return -1;
        if (Inside(_hit.Prev, x, y)) return 0;
        if (Inside(_hit.Play, x, y)) return 1;
        if (Inside(_hit.Next, x, y)) return 2;
        if (Inside(_hit.LyricsToggle, x, y)) return 3;
        return -1;
    }

    private static int HitMenuRow(float x, float y)
    {
        for (int i = 0; i < _hit.MenuRows.Length; i++)
            if (Inside(_hit.MenuRows[i], x, y)) return i;
        return -1;
    }

    private static void Click(int x, int y)
    {
        if (_surface == Surface.Menu)
        {
            int row = HitMenuRow(x, y);
            Log.Info($"[skia] menu click {x},{y} row={row} rows={_hit.MenuRows.Length} scale={_window.Scale:0.###}");
            switch (row)
            {
                case 0: SetSurface(Surface.Music); return;
                case 1: SetSurface(Surface.Lyrics); return;
                case 2: AdjustLyricsSync(x); return;
                case 3: AudioOutput.CycleDevice(); RebuildMenu(); SetSurface(Surface.Menu); return;
                case 4: Startup.IsEnabled = !Startup.IsEnabled; RebuildMenu(); SetSurface(Surface.Menu); return;
                case 5: Settings.Current.HideWhenMusicStops = !Settings.Current.HideWhenMusicStops; Settings.Save(); RebuildMenu(); SetSurface(Surface.Menu); return;
                case 6:
                    // Turning it off must bring the island back immediately, not on the next
                    // half-second fullscreen poll.
                    Settings.Current.HideWhenFullscreen = !Settings.Current.HideWhenFullscreen;
                    Settings.Save();
                    if (!Settings.Current.HideWhenFullscreen) { _fullscreen = false; _lastFsCheck = 0; }
                    Log.Info($"[skia] hide when fullscreen {(Settings.Current.HideWhenFullscreen ? "On" : "Off")}");
                    RebuildMenu(); SetSurface(Surface.Menu); return;
                case 7: Settings.Current.MediaHotkeys = !Settings.Current.MediaHotkeys; Settings.Save(); ApplyHotkeys(); RebuildMenu(); SetSurface(Surface.Menu); return;
                case 8: SetSurface(Surface.Settings); return;
                case 9: SetSurface(Surface.Collapsed); return;
                case 10: _window.Close(); return;
                default: SetSurface(_beforeMenu); return;
            }
        }

        if (_surface == Surface.Settings) { ClickSettings(x, y); return; }

        if (_surface == Surface.Volume)
        {
            if (Inside(_hit.VolumeMute, x, y)) { AudioOutput.ToggleMute(); return; }
            if (Inside(_hit.VolumeTrack, x, y)) { ApplyVolumeAt(x); return; }
            SetSurface(_beforeMenu);
            return;
        }
        if (_surface is Surface.Update or Surface.Sync) return;

        if (_surface == Surface.Collapsed)
        {
            if (_noPlayer) { OpenPlayer(); return; }
            SetSurface(Surface.Music);
            return;
        }

        if (Inside(_hit.LyricsToggle, x, y)) { SetSurface(_surface == Surface.Lyrics ? Surface.Music : Surface.Lyrics); return; }
        if (Inside(_hit.Play, x, y)) { _ = Smtc.TogglePlayPauseAsync(); return; }
        if (Inside(_hit.Prev, x, y)) { _ = Smtc.PreviousAsync(); return; }
        if (Inside(_hit.Next, x, y)) { _ = Smtc.NextAsync(); return; }
        if (Inside(_hit.SeekTrack, x, y) && _durationTs.TotalMilliseconds > 0)
        {
            double frac = Math.Clamp((x - _hit.SeekTrack.Left) / _hit.SeekTrack.Width, 0, 1);
            _ = Smtc.SeekAsync(_durationTs * frac);
            // Move our own clock with the seek now, so the sweep is right before SMTC's
            // timeline event lands.
            lock (Gate) { _pos = _durationTs * frac; _posStampSec = NowSec(); _clockDriftMs = 0; }
            return;
        }
        SetSurface(Surface.Collapsed);
    }

    /// <summary>Collapsed-pill click while nothing is attached. Spotify mode launches Spotify and
    /// re-probes; any-player mode re-runs discovery and tells the user playback will be picked up
    /// once it starts.</summary>
    private static void OpenPlayer()
    {
        if (Settings.Current.MediaSource == MediaSource.Spotify)
        {
            bool opened = SpotifyLocator.Open();
            if (opened)
            {
                _window.ShowBalloon("Float Island", Strings.T("Trying to open Spotify\u2026"));
                _ = RefreshAfterAsync(2500);
            }
            else
            {
                _window.ShowBalloon("Float Island", Strings.T("Spotify not detected"), warning: true);
            }
            return;
        }

        _window.ShowBalloon(Strings.T("No player active"),
            Strings.T("Start playback in any media player and the island will pick it up."));
        _ = RefreshAsync();
    }

    /// <summary>The "Lyrics sync" menu row: left third = earlier, middle = reset, right third = later.</summary>
    private static void AdjustLyricsSync(float x)
    {
        if (_hit.MenuRows.Length < 3) return;
        var row = _hit.MenuRows[2];
        if (row.Width <= 1) return;

        float rel = (x - row.Left) / row.Width;
        // 100 ms steps: after the SMTC clock fix the residue is small, and 0.5 s could not
        // land on a tight alignment.
        int step = rel < 0.42f ? -100 : rel > 0.58f ? 100 : int.MinValue;

        string? key;
        lock (Gate)
        {
            key = _trackKey;
            if (key != null)
            {
                // Per-track nudge: only this track moves; the global offset stays as the baseline.
                // Middle click clears the track's entry so it falls back to the global offset.
                var offsets = Settings.Current.LyricsOffsets;
                if (step == int.MinValue)
                {
                    offsets.Remove(key);
                }
                else
                {
                    offsets.TryGetValue(key, out int cur);
                    int next = Math.Clamp(cur + step, -IslandTiming.MaxOffsetMs, IslandTiming.MaxOffsetMs);
                    if (next == 0) offsets.Remove(key);
                    else offsets[key] = next;
                }
            }
            else
            {
                int next = step == int.MinValue
                    ? 0
                    : Math.Clamp(Settings.Current.LyricsOffsetMs + step, -IslandTiming.MaxOffsetMs, IslandTiming.MaxOffsetMs);
                Settings.Current.LyricsOffsetMs = next;
            }

            _lyricsOffsetMs = IslandTiming.ResolveOffsetMs(Settings.Current.LyricsOffsetMs, TrackOffset(key));
        }

        Settings.Save();
        Log.Info($"[skia] lyrics offset {_lyricsOffsetMs} ms (track={key ?? "-"})");
        RebuildMenu(); SetSurface(Surface.Menu);
    }

    /// <summary>The saved per-track nudge for <paramref name="key"/>, or null when the track
    /// has none (or there is no active track).</summary>
    private static int? TrackOffset(string? key) =>
        key != null && Settings.Current.LyricsOffsets.TryGetValue(key, out int ms) ? ms : null;

    private static void ClickSettings(float x, float y)
    {
        if (Inside(_hit.SettingsBack, x, y)) { _lyricsSourceExpanded = false; SetSurface(Surface.Menu); return; }

        for (int i = 0; i < _hit.SettingsSwatches.Length; i++)
            if (Inside(_hit.SettingsSwatches[i], x, y))
            {
                Settings.Current.Accent = (AccentMode)i;
                Settings.Save();
                Log.Info($"[skia] accent {Settings.Current.Accent}");
                SetSurface(Surface.Settings);
                return;
            }

        // language: System -> English -> Indonesian (System follows Windows)
        if (Inside(_hit.SettingsLanguage, x, y))
        {
            Settings.Current.UiLanguage = IslandTiming.NextEnum(Settings.Current.UiLanguage);
            Strings.Configure(Settings.Current.UiLanguage);
            Settings.Save();
            Log.Info($"[skia] ui language {Settings.Current.UiLanguage} (resolved {Strings.Resolved})");
            SetSurface(Surface.Settings);
            return;
        }

        // player source: Spotify only <-> any SMTC player
        if (Inside(_hit.SettingsMediaSource, x, y))
        {
            Settings.Current.MediaSource = IslandTiming.NextEnum(Settings.Current.MediaSource);
            Smtc.Mode = Settings.Current.MediaSource;
            Settings.Save();
            Log.Info($"[skia] media source {Settings.Current.MediaSource}");
            _ = RefreshAsync();
            SetSurface(Surface.Settings);
            return;
        }

        // position anchor pill: Center -> Left -> Right
        if (Inside(_hit.SettingsAnchor, x, y))
        {
            Settings.Current.IslandAnchor = IslandTiming.NextEnum(Settings.Current.IslandAnchor);
            Settings.Save();
            _window.Anchor = Settings.Current.IslandAnchor;
            _window.PlaceOnMonitor(Settings.Current.MonitorIndex);
            Log.Info($"[skia] anchor {Settings.Current.IslandAnchor}");
            SetSurface(Surface.Settings);
            return;
        }

        // position -/+ chips: 20 DIP steps, clamped to ±400 DIP
        if (Inside(_hit.SettingsAnchorMinus, x, y) || Inside(_hit.SettingsAnchorPlus, x, y))
        {
            int steps = Inside(_hit.SettingsAnchorPlus, x, y) ? 1 : -1;
            Settings.Current.HorizontalOffset =
                SettingsManager.NudgeHorizontalOffset(Settings.Current.HorizontalOffset, steps);
            Settings.Save();
            _window.HorizontalOffsetDip = Settings.Current.HorizontalOffset;
            _window.PlaceOnMonitor(Settings.Current.MonitorIndex);
            Log.Info($"[skia] horizontal offset {Settings.Current.HorizontalOffset} dip");
            SetSurface(Surface.Settings);
            return;
        }

        // hotkey modifier: Ctrl+Alt -> Ctrl+Shift (re-registers media keys and the toggle key)
        if (Inside(_hit.SettingsHotkeys, x, y))
        {
            Settings.Current.HotkeyModifier = IslandTiming.NextEnum(Settings.Current.HotkeyModifier);
            Settings.Save();
            ApplyHotkeys();
            Log.Info($"[skia] hotkey modifier {Settings.Current.HotkeyModifier}");
            SetSurface(Surface.Settings);
            return;
        }

        // visualizer style cycles Bars -> Dots -> Pulse
        if (Inside(_hit.SettingsVisualizer, x, y))
        {
            Settings.Current.VisualizerStyle = IslandTiming.NextVisualizerStyle(Settings.Current.VisualizerStyle);
            Settings.Save();
            Log.Info($"[skia] visualizer style {Settings.Current.VisualizerStyle}");
            SetSurface(Surface.Settings);
            return;
        }

        // lyrics source selector: the value row toggles the option list; each option commits
        // the setting and refetches lyrics for the track that is already playing.
        if (Inside(_hit.SettingsLyricsSource, x, y))
        {
            _lyricsSourceExpanded = !_lyricsSourceExpanded;
            Log.Info($"[skia] lyrics source list {(_lyricsSourceExpanded ? "open" : "closed")}");
            SetSurface(Surface.Settings);
            return;
        }
        if (_lyricsSourceExpanded)
            for (int i = 0; i < _hit.SettingsLyricsOptions.Length && i < IslandRenderer.LyricsSourceOrder.Length; i++)
                if (Inside(_hit.SettingsLyricsOptions[i], x, y))
                {
                    Settings.Current.LyricsSource = IslandRenderer.LyricsSourceOrder[i];
                    Settings.Save();
                    _lyricsSourceExpanded = false;
                    Log.Info($"[skia] lyrics source {Settings.Current.LyricsSource}");
                    _ = RefreshLyricsForCurrentTrackAsync();
                    SetSurface(Surface.Settings);
                    return;
                }

        if (Inside(_hit.SettingsMonMinus, x, y)) { CycleMonitor(-1); return; }
        if (Inside(_hit.SettingsMonPlus, x, y)) { CycleMonitor(1); return; }
    }

    /// <summary>Steps the target monitor through follow-pointer (-1) and each display in turn.</summary>
    private static void CycleMonitor(int dir)
    {
        _monCount = OverlayWindow.MonitorCount();
        int next = Settings.Current.MonitorIndex + dir;
        if (next < -1) next = _monCount - 1;
        if (next > _monCount - 1) next = -1;
        Settings.Current.MonitorIndex = next;
        Settings.Save();
        _window.PlaceOnMonitor(next);
        Log.Info($"[skia] monitor {next} (count={_monCount})");
        SetSurface(Surface.Settings);
    }

    // Settings sliders: click-and-drag anywhere on the row band. Values are saved on release.
    // The Volume surface reuses the same drag pipeline for its track.
    private static bool _dragScale, _dragOpacity, _dragVolume;

    private static bool BeginSliderDrag(float x, float y)
    {
        if (_surface == Surface.Volume)
        {
            if (Inside(_hit.VolumeTrack, x, y)) { _dragVolume = true; ApplyVolumeAt(x); return true; }
            return false;
        }
        if (_surface != Surface.Settings) return false;
        if (Inside(_hit.SettingsScale, x, y)) { _dragScale = true; ApplySlider(x, y); return true; }
        if (Inside(_hit.SettingsOpacity, x, y)) { _dragOpacity = true; ApplySlider(x, y); return true; }
        return false;
    }

    /// <summary>Maps a pointer x on the Volume track to a 0..1 scalar and applies it.</summary>
    private static void ApplyVolumeAt(float x)
    {
        float s = (float)_window.Scale * (float)Settings.Current.UiScale;
        var t = _hit.VolumeTrack;
        float frac = IslandTiming.SliderFraction(x, t.Left, t.Width, 4 * s);
        float v = (float)IslandTiming.SliderValue(frac, 0, 1, 0.01);
        if (Math.Abs(v - _vol) < 0.0005f && !_volMuted) return;
        _vol = v; _volMuted = false;
        _volumeUntil = Environment.TickCount64 + VolumeHoldMs;
        AudioOutput.SetVolume(v);
    }

    /// <summary>Wheel over the island body: Shift nudges lyric timing ±100 ms per notch and
    /// shows the transient Sync OSD; otherwise one notch = 4% master volume, and the Volume
    /// surface peeks for its usual hold window. Ignored on the menu/settings/update panels.</summary>
    private static void OnWheel(int delta, bool shift)
    {
        if (_surface is not (Surface.Collapsed or Surface.Music or Surface.Lyrics or Surface.Volume)) return;
        if (shift && _surface != Surface.Volume)
        {
            int step = IslandTiming.WheelNudgeMs(delta);
            if (step != 0) NudgeLyricsSync(step);
            return;
        }
        float next = IslandTiming.WheelVolume(_vol, delta);
        if (Math.Abs(next - _vol) < 0.0005f && !_volMuted) return;
        if (_surface != Surface.Volume) _beforeMenu = _surface;
        _vol = next; _volMuted = false;
        _volumeUntil = Environment.TickCount64 + VolumeHoldMs;
        AudioOutput.SetVolume(next);
        SetSurface(Surface.Volume);
    }

    /// <summary>Applies a Shift+wheel lyric-timing step to the active track's own entry, or to
    /// the global offset when no track is attached, saves, and shows the transient Sync OSD
    /// carrying the resulting effective offset.</summary>
    private static void NudgeLyricsSync(int stepMs)
    {
        if (stepMs == 0) return;
        string? key;
        int applied;
        lock (Gate)
        {
            key = _trackKey;
            if (key != null)
            {
                var offsets = Settings.Current.LyricsOffsets;
                offsets.TryGetValue(key, out int cur);
                int next = IslandTiming.NudgeOffset(cur, stepMs);
                if (next == 0) offsets.Remove(key);
                else offsets[key] = next;
            }
            else
            {
                Settings.Current.LyricsOffsetMs =
                    IslandTiming.NudgeOffset(Settings.Current.LyricsOffsetMs, stepMs);
            }
            _lyricsOffsetMs = IslandTiming.ResolveOffsetMs(Settings.Current.LyricsOffsetMs, TrackOffset(key));
            applied = _lyricsOffsetMs;
            _syncShownMs = applied;
        }
        Settings.Save();
        _syncUntil = Environment.TickCount64 + SyncOsdMs;
        Log.Info($"[skia] lyrics sync nudge {stepMs:+0;-0} ms -> {applied} ms (track={key ?? "-"})");
        SetSurface(Surface.Sync);
    }

    private static void ApplySlider(float x, float y)
    {
        float s = (float)_window.Scale * (float)Settings.Current.UiScale;
        float knob = 5 * s;

        if (_dragScale)
        {
            var a = _hit.SettingsScale;
            float frac = IslandTiming.SliderFraction(x, a.Left, a.Width, knob);
            double k = IslandTiming.SliderValue(frac, 0.8, 1.4, 0.05);
            if (Math.Abs(k - Settings.Current.UiScale) < 0.001) return;
            Settings.Current.UiScale = k;
            _window.Resize(WinW * k, WindowHeightDip() * k);
            Log.Info($"[skia] ui scale {k:0.00}");
        }
        else if (_dragOpacity)
        {
            var a = _hit.SettingsOpacity;
            float frac = IslandTiming.SliderFraction(x, a.Left, a.Width, knob);
            double o = IslandTiming.SliderValue(frac, 0.4, 1.0, 0.05);
            if (Math.Abs(o - Settings.Current.Opacity) < 0.001) return;
            Settings.Current.Opacity = o;
            _window.WindowAlpha = (byte)Math.Round(255 * o);
            Log.Info($"[skia] opacity {o:0.00}");
        }
    }

    private static void EndSliderDrag()
    {
        if (_dragVolume)
        {
            _dragVolume = false;
            _volumeUntil = Environment.TickCount64 + VolumeHoldMs;
            return;
        }
        if (!_dragScale && !_dragOpacity) return;
        _dragScale = _dragOpacity = false;
        Settings.Save();
        SetSurface(Surface.Settings);
    }

    private static bool SettingsHot(float x, float y)
    {
        if (Inside(_hit.SettingsBack, x, y)) return true;
        if (Inside(_hit.SettingsMonMinus, x, y) || Inside(_hit.SettingsMonPlus, x, y)) return true;
        if (Inside(_hit.SettingsLyricsSource, x, y) || Inside(_hit.SettingsVisualizer, x, y)) return true;
        if (Inside(_hit.SettingsLanguage, x, y) || Inside(_hit.SettingsMediaSource, x, y)) return true;
        if (Inside(_hit.SettingsHotkeys, x, y)) return true;
        if (Inside(_hit.SettingsAnchor, x, y)) return true;
        if (Inside(_hit.SettingsAnchorMinus, x, y) || Inside(_hit.SettingsAnchorPlus, x, y)) return true;
        foreach (var r in _hit.SettingsLyricsOptions) if (Inside(r, x, y)) return true;
        foreach (var r in _hit.SettingsSwatches) if (Inside(r, x, y)) return true;
        return Inside(_hit.SettingsScale, x, y) || Inside(_hit.SettingsOpacity, x, y);
    }

    private static bool Inside(SKRect r, float x, float y) => x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;

    private static void SetSurface(Surface s)
    {
        // Volume, Update and Sync are transient: only a real surface becomes the menu's return target.
        if (s is not (Surface.Menu or Surface.Volume or Surface.Update or Surface.Sync)) _beforeMenu = s;
        _surface = s;
        _scrollSpring.SetGoal(0f, snap: true);
        _leftAt = Environment.TickCount64;
    }

    /// <summary>DIP height the layered window has to expose for a surface. Everything fits the
    /// standard <see cref="WinH"/> except Settings, whose body is 404 closed and
    /// <see cref="IslandRenderer.SettingsHeightPx"/>(true) with the lyric-source list open.</summary>
    internal static double WindowHeightDipFor(Surface surface, bool lyricsSourceExpanded) =>
        surface == Surface.Settings ? IslandRenderer.SettingsHeightPx(lyricsSourceExpanded) : WinH;

    internal static bool CollapsedUsesWordSweepForTest(string collapsedLine, string lyricLine) =>
        !string.IsNullOrEmpty(lyricLine) && string.Equals(collapsedLine, lyricLine, StringComparison.Ordinal);

    private static double WindowHeightDip() => WindowHeightDipFor(_surface, _lyricsSourceExpanded);

    /// <summary>Fits the layered window to the body about to be drawn. The island hangs from the
    /// window's top edge, so a surface taller than the window is clipped from the bottom - which
    /// is exactly what the Settings monitor stepper and Back row would hit at 240 DIP. Growth is
    /// immediate (the new surface's rows have to be drawable and clickable in their first frame);
    /// shrinking waits for the spring to settle, so leaving Settings neither clips the shrinking
    /// body nor re-creates the DIB on every frame of the transition. The extra area carries alpha
    /// 0, so it stays click-through and never swallows desktop clicks.</summary>
    private static void FitWindowHeight(float s, float bodyPx, float targetBodyPx)
    {
        if (_window is null) return;
        double want = Math.Max(WindowHeightDip(), bodyPx / s);   // DIP
        double have = _window.Height / (double)s;                // px -> DIP
        bool settled = Math.Abs(bodyPx - targetBodyPx) < 0.75f;
        if (want <= have + 0.5 && !(settled && want < have - 0.5)) return;
        double k = Settings.Current.UiScale;
        _window.Resize(WinW * k, want * k);
    }

    // ────────────────────────────────────────────────────────────────── smtc/lyrics
    private static async Task RefreshAsync()
    {
        await RefreshGate.WaitAsync();
        try
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try { await RefreshOnceAsync(); return; }
                catch (Exception ex)
                {
                    Log.Warn($"[skia] refresh {attempt}/3: {ex.Message}");
                    if (attempt == 3) { Log.Error("[skia] refresh gave up: " + ex.Message); return; }
                    await Task.Delay(400 * attempt);
                }
            }
        }
        finally { RefreshGate.Release(); }
    }

    /// <summary>Runs a refresh a short moment later. Used after a track change, where Spotify
    /// can still be serving the previous track's metadata for the first few hundred ms.</summary>
    private static async Task RefreshAfterAsync(int ms)
    {
        try { await Task.Delay(ms); await RefreshAsync(); }
        catch (Exception ex) { Log.Debug($"[skia] deferred refresh: {ex.Message}"); }
    }

    private static async Task RefreshOnceAsync()
    {
        var t = await Smtc.GetCurrentTrackAsync();
        if (t == null)
        {
            // No session to follow. In any-player mode there is simply nothing playing; in
            // Spotify-only mode the pill only points at "Spotify isn't running" when the
            // desktop process is actually absent (an idle Spotify with no SMTC session yet
            // is just waiting).
            lock (Gate)
                _noPlayer = Settings.Current.MediaSource != MediaSource.Spotify || !SpotifyLocator.IsRunning();
            ResetTrackState();
            _capture?.Stop();
            _capture = null;
            _capturePid = 0;
            _window.UpdateTrayTip($"Float Island {UpdateService.CurrentLabel} - {Strings.T("left click to show")}");
            return;
        }

        lock (Gate) _noPlayer = false;
        string? key = string.IsNullOrWhiteSpace(t.ThumbnailCacheKey)
            ? (t.HasTrack ? $"{t.SourceAppId}|{t.Title}|{t.Artist}" : null)
            : t.ThumbnailCacheKey;
        bool trackChanged;
        long generation;
        CancellationToken lyricsToken = default;
        lock (Gate)
        {
            trackChanged = key != null && !string.Equals(_trackKey, key, StringComparison.Ordinal);
            if (trackChanged)
            {
                _trackKey = key;
                generation = ++_trackGeneration;
                lyricsToken = NextLyricsTokenLocked();
                _lyricsOffsetMs = IslandTiming.ResolveOffsetMs(Settings.Current.LyricsOffsetMs, TrackOffset(_trackKey));
                ClearTrackDetailsLocked();
            }
            else generation = _trackGeneration;
            if (!t.HasTrack && _trackKey != null)
            {
                // A session can remain attached while metadata is temporarily unavailable.
                // Treat the missing track as a loss so the next valid metadata read reloads.
                _trackKey = null;
                generation = ++_trackGeneration;
                lyricsToken = NextLyricsTokenLocked();
                _lyricsOffsetMs = IslandTiming.ResolveOffsetMs(Settings.Current.LyricsOffsetMs, null);
                trackChanged = true;
                ClearTrackDetailsLocked();
            }

            _title = t.Title ?? ""; _artist = t.Artist ?? "";
            _hasTrack = t.HasTrack;
            bool wasPlaying = _playing;
            _playing = t.Status == 2;
            double nowSec = NowSec();
            if (!trackChanged && wasPlaying && _playing && _posStampSec > 0)
            {
                var projected = IslandTiming.Project(_pos, _posStampSec, _playing && wasPlaying, nowSec);
                double errMs = (t.Position - projected).TotalMilliseconds;
                if (Math.Abs(errMs) >= 500.0)
                {
                    _pos = t.Position;
                    _posStampSec = nowSec;
                    _clockDriftMs = 0;
                }
                else if (Math.Abs(errMs) >= 45.0)
                {
                    _clockDriftMs = errMs;
                }
            }
            else
            {
                _pos = t.Position;
                _posStampSec = nowSec;
                _clockDriftMs = 0;
            }
            _durationTs = t.Duration;
            var curPos = LivePosition();
            _progress = t.Duration.TotalMilliseconds > 0
                ? Math.Clamp(curPos.TotalMilliseconds / t.Duration.TotalMilliseconds, 0, 1) : 0;
            _elapsed = Fmt(curPos); _duration = Fmt(t.Duration);
        }

        if (trackChanged && t.Thumbnail != null)
        {
            try
            {
                using var stream = await t.Thumbnail.OpenReadAsync();
                using var ms = new MemoryStream();
                using (var rs = stream.AsStreamForRead()) await rs.CopyToAsync(ms);
                var img = SKImage.FromEncodedData(ms.ToArray());
                if (img != null)
                {
                    // Keep the decoded image local through tint sampling, then transfer ownership
                    // only if this refresh still belongs to the current track generation.
                    ComputeTint(img, generation);
                    if (!PublishCover(img, generation)) img.Dispose();
                }
                else Log.Debug("[skia] cover: decode returned null");
            }
            catch (Exception ex) { Log.Debug("[skia] cover load: " + ex.Message); }
        }

        // The loopback capture taps the Spotify process tree only; a non-Spotify session in
        // any-player mode reads metadata fine but has no visualizer/beat source of its own.
        if (t.Status == 2 && t.IsSpotify) EnsureCapture();
        else
        {
            _capture?.Stop();
            _capture = null;
            _capturePid = 0;
        }

        if (trackChanged)
            // Keep the tray tooltip on the current track: hovering the icon then tells the
            // user what is playing without needing the island on screen.
            _window.UpdateTrayTip(t.HasTrack
                ? $"{t.Title} \u2014 {t.Artist} \u00b7 Float Island {UpdateService.CurrentLabel}"
                : $"Float Island {UpdateService.CurrentLabel} - {Strings.T("left click to show")}");

        // Fire-and-forget: the metadata publish above is already complete, so a slow or
        // offline provider can no longer hold RefreshGate and stall the next track's skip.
        // The token dies with this track/refresh, and the generation guard still protects
        // every field it writes.
        if (trackChanged && t.HasTrack) _ = LoadLyricsAsync(t, generation, lyricsToken);
    }

    /// <summary>Cancels the previous lyric fetch and hands out a fresh token. Must be called
    /// under <see cref="Gate"/> at every generation bump.</summary>
    private static CancellationToken NextLyricsTokenLocked()
    {
        try { _lyricsCts.Cancel(); } catch { }
        _lyricsCts.Dispose();
        _lyricsCts = new CancellationTokenSource();
        return _lyricsCts.Token;
    }

    /// <summary>Clears track-specific state. The frame thread owns disposal of retired covers.</summary>
    private static void ClearTrackDetailsLocked()
    {
        Lines.Clear(); Times.Clear(); LineWords.Clear(); LineEnds.Clear(); _hasLyrics = false;
        _lyricsKind = LyricsKind.None; _lyricsLoading = false;
        _plainLyrics = ""; _lyricsStatus = "";
        _index = -1; _lastIndex = -1; _scrollSpring.SetGoal(0f, snap: true);
        _lineGlowSpring.SetGoal(0f, snap: true);
        WordSpans.Clear(); WordSprings.Clear(); WordVisuals.Clear(); _spanIndex = -1;
        if (_cover != null) Retired.Add(_cover);
        _cover = null;
        _tint = new SKColor(8, 9, 11); _hasTint = false;
        _washL = _washM = _washR = new SKColor(8, 9, 11);
    }

    private static void ResetTrackState()
    {
        lock (Gate)
        {
            if (_trackKey == null && !_hasTrack && !_playing && _title.Length == 0 && _artist.Length == 0)
                return;

            _trackKey = null;
            ++_trackGeneration;
            NextLyricsTokenLocked();
            _lyricsOffsetMs = IslandTiming.ResolveOffsetMs(Settings.Current.LyricsOffsetMs, null);
            ClearTrackDetailsLocked();
            _title = _artist = "";
            _hasTrack = _playing = false;
            _pos = _durationTs = TimeSpan.Zero;
            _posStampSec = 0; _clockDriftMs = 0; _progress = 0;
            _elapsed = _duration = "--:--";
        }
    }

    private static string Fmt(TimeSpan t) => t <= TimeSpan.Zero ? "--:--" : $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";

    private static async Task LoadLyricsAsync(TrackInfo t, long generation, CancellationToken ct)
    {
        lock (Gate)
        {
            if (ct.IsCancellationRequested || generation != _trackGeneration) return;
            Lines.Clear(); Times.Clear(); LineWords.Clear(); LineEnds.Clear(); _hasLyrics = false;
            _lyricsKind = LyricsKind.None; _lyricsLoading = true;
            _plainLyrics = ""; _lyricsStatus = ""; _lyricsCredit = "";
        }

        LyricsResult result;
        try
        {
            var q = new LyricsQuery(t.Title, t.Artist, t.Album, t.Duration, t.SpotifyId);
            result = await Lyrics.GetAsync(q, Settings.Current, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return; // superseded by a newer track or source switch; publish nothing
        }
        catch (Exception ex)
        {
            Log.Debug("[skia] lyrics load: " + ex.Message);
            result = LyricsResult.NotFound;
        }

        // The new track already cleared old lyrics before this request started. Publish only
        // synced results, and only while this request still belongs to the current track.
        lock (Gate)
        {
            if (ct.IsCancellationRequested || generation != _trackGeneration) return;
            Lines.Clear(); Times.Clear(); LineWords.Clear(); LineEnds.Clear(); _hasLyrics = false;
            _lyricsKind = result.Kind;
            _lyricsLoading = false;
            _plainLyrics = result.Plain ?? "";
            _lyricsCredit = result.Kind == LyricsKind.Synced ? result.Plain ?? "" : "";
            _lyricsStatus = result.Kind switch
            {
                LyricsKind.Instrumental => IslandRenderer.LyricsStatusText(LyricsKind.Instrumental, false),
                LyricsKind.None => IslandRenderer.LyricsStatusText(LyricsKind.None, false),
                _ => "",
            };
            if (result.Kind != LyricsKind.Synced || result.Lines == null) return;
            foreach (var l in result.Lines)
            {
                Times.Add(l.Time);
                Lines.Add(string.IsNullOrWhiteSpace(l.Text) ? "\u266a" : l.Text);
                LineWords.Add(l.Words is { Count: > 0 } ? l.Words : null);
                LineEnds.Add(l.End);
            }
            _hasLyrics = Lines.Count > 0;
        }
    }

    /// <summary>Refetches lyrics for the already-published track without touching track
    /// identity. Used when the lyric-source setting changes mid-track. The load is tagged with
    /// the current generation so a track change racing this call still wins.</summary>
    private static async Task RefreshLyricsForCurrentTrackAsync()
    {
        var t = await Smtc.GetCurrentTrackAsync();
        long generation;
        CancellationToken token;
        lock (Gate)
        {
            if (t == null || !t.HasTrack) { ClearTrackDetailsLocked(); return; }
            generation = _trackGeneration;
            token = NextLyricsTokenLocked();
        }
        await LoadLyricsAsync(t, generation, token);
    }

    private static void EnsureCapture()
    {
        if (!Settings.Current.VisualizerEnabled)
        {
            _capture?.Stop();
            _capture = null;
            _capturePid = 0;
            return;
        }
        var pid = ProcessLoopbackCapture.FindSpotifyProcessId();
        if (pid == null) return;
        if (_capture != null && _capture.IsRunning && _capturePid == pid.Value) return;
        _capture?.Stop();
        _capture = new ProcessLoopbackCapture();
        _capturePid = pid.Value;
        _capture.Start(pid.Value);
    }

    private static void TickIndex()
    {
        if (!_playing || Times.Count == 0) return;
        var pos = LivePosition();
        int idx = -1;
        for (int i = Times.Count - 1; i >= 0; i--) if (Times[i] <= pos) { idx = i; break; }
        if (idx == _index) return;

        int delta = idx - _index;
        float s = (float)_window.Scale * (float)Settings.Current.UiScale;
        if (_index >= 0 && Math.Abs(delta) <= 6) _scrollSpring.Position += delta * 32f * s;
        _index = idx;
    }

    /// <summary>Times the renderer: <c>--skia-bench [frames]</c>. Reports ms per frame and
    /// the implied share of one core at 60 fps, without needing Spotify.</summary>
    public static void Bench(int frames)
    {
        var fontDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
        using var r = new IslandRenderer(fontDir);
        var f = new IslandFrame
        {
            Title = "See You Again", Artist = "Tyler, The Creator",
            Line = "And I'll tell you all about it",
            LyricLine = "And I'll tell you all about it",
            Lines = Enumerable.Range(0, 45).Select(i => "lyric line number " + i).ToList(),
            LyricIndex = 20, HasLyrics = true, Playing = true, Progress = 0.42,
            Elapsed = "01:12", Duration = "03:49", LyricsReveal = 1f, LineFade = 1f,
            LineGlow = 0.8f,
            // word-level layout, so the bench times the path the live app actually uses
            Words = LrclibProvider.WordSpans(new LrcLine(TimeSpan.Zero, "And I'll tell you all about it"),
                                             TimeSpan.Zero, TimeSpan.FromSeconds(3)),
            DotsActive = 1, Hover = 1,
            MenuLabels = new[] { "Music", "Lyrics", "Output: Speakers", "Startup: Off", "Hide: On", "Settings", "Collapse", "Exit" },
        };
        try
        {
            var lp = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
            if (File.Exists(lp)) f.Logo = SKImage.FromEncodedData(File.ReadAllBytes(lp));
        }
        catch { }

        int w = 900, h = 300;
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var hit = new IslandLayout();

        foreach (var surf in new[] { Surface.Collapsed, Surface.Music, Surface.Lyrics })
        {
            f.Surface = surf;
            float bodyW = surf == Surface.Collapsed ? r.CollapsedWidthPx(f.Line, 1.25f) : surf == Surface.Music ? 540 : 720;
            var morph = new IslandMorph { BodyW = bodyW, BodyH = surf == Surface.Collapsed ? 45 : 220, Radius = 32 * 1.25f, Flare = 28 * 1.25f, Alpha = 1f };

            for (int i = 0; i < 40; i++) r.Render(surface.Canvas, w, h, 1.25f, f, hit, morph);   // warm up

            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < frames; i++)
            {
                f.CatPhase = i * 0.016f;
                f.Karaoke = (i % 60) / 60f;
                f.WordKaraoke = f.Karaoke;
                r.Render(surface.Canvas, w, h, 1.25f, f, hit, morph);
            }
            sw.Stop();

            double ms = sw.Elapsed.TotalMilliseconds / frames;
            Log.Info($"[bench] {surf}: {ms:F3} ms/frame -> {ms * 60 / 10:F2}% of one core at 60 fps");
        }
    }

    /// <summary>Live self-check: <c>--skia-demo [seconds]</c>. Opens the real layered window on
    /// the desktop, draws a synthetic player for a few seconds, logs whether the window is
    /// visible and whether the bitmap actually carries opaque pixels, then closes. Proves the
    /// on-screen pipeline without needing Spotify or any media session.</summary>
    public static void LiveDemo(int seconds)
    {
        seconds = Math.Clamp(seconds, 2, 30);
        using var window = new OverlayWindow(WinW, WinH);
        using var renderer = new IslandRenderer(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts"));

        SKImage? logo = null;
        try
        {
            var lp = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
            if (File.Exists(lp)) logo = SKImage.FromEncodedData(File.ReadAllBytes(lp));
        }
        catch { }

        using var cover = MakeDemoCover();
        float s = (float)window.Scale;

        var f = new IslandFrame
        {
            Surface = Surface.Music,
            Title = "See You Again",
            Artist = "Tyler, The Creator",
            Cover = cover,
            Logo = logo,
            Line = "And I'll tell you all about it when I see you again",
            LyricLine = "And I'll tell you all about it",
            Playing = true,
            HasTrack = true,
            Progress = 0.42,
            Elapsed = "01:12",
            Duration = "03:49",
            HasLyrics = true,
            Tint = new SKColor(0x2E, 0x7D, 0x32),
            TintAmount = 0.45f,
            Bars = new[] { 0.22f, 0.38f, 0.61f, 0.48f, 0.76f, 0.92f, 0.67f, 0.54f, 0.81f, 0.63f, 0.44f, 0.58f, 0.72f, 0.36f, 0.51f, 0.28f },
            AudioActive = true,
            Beat = 0.25f,
            LineFade = 1f,
            LyricsReveal = 1f,
            MenuLabels = new[] { "Music", "Lyrics", "Output: Speakers", "Launch at startup: On", "Hide when stopped: On", "Settings", "Collapse", "Exit" },
        };

        var hit = new IslandLayout();
        window.HitTest = (x, y) => hit.Collapse.Width > 0 && Inside(hit.Collapse, x, y);
        var morph = new IslandMorph { BodyW = 432 * s, BodyH = 176 * s, Radius = 32 * s, Flare = 28 * s, Alpha = 1f };
        long start = Environment.TickCount64;
        int frames = 0;
        int probeX = window.Width / 2, probeY = (int)(90 * s);

        window.OnFrame = () =>
        {
            float t = (Environment.TickCount64 - start) / 1000f;
            f.CatPhase = t;
            f.Karaoke = 0.5f + 0.5f * (float)Math.Sin(t * 1.6);

            var info = new SKImageInfo(window.Width, window.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, window.Bits, window.Stride);
            if (surface == null) { Log.Error("[demo] SKSurface.Create failed"); return false; }
            renderer.Render(surface.Canvas, window.Width, window.Height, s, f, hit, morph);
            surface.Canvas.Flush();
            window.PollPointer();
            frames++;

            if (frames == 20)
                Log.Info($"[demo] live window visible={window.IsVisible} size={window.Width}x{window.Height} " +
                         $"centreAlpha={window.SampleAlpha(probeX, probeY)}");
            return true;
        };

        window.Show();
        window.StartTimer(TimerMs);
        using var closer = new System.Threading.Timer(_ => window.PostClose(), null, seconds * 1000, Timeout.Infinite);
        OverlayWindow.RunLoop();

        Log.Info($"[demo] finished after {frames} frames ({seconds}s) - if the island was on screen, the live path works");
        window.Dispose();
    }

    // ─────────────────────────────────────────── offline self-check (--skia-shot)
    public static void Shot()
    {
        var fontDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
        Strings.Configure(UiLanguage.English);
        using var r = new IslandRenderer(fontDir);
        var dir = Path.Combine(AppContext.BaseDirectory, "shots");
        Directory.CreateDirectory(dir);
        const float s = 1.25f;

        AudioOutput.Start();
        SKImage? logo = null;
        try
        {
            var lp = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
            if (File.Exists(lp)) logo = SKImage.FromEncodedData(File.ReadAllBytes(lp));
        }
        catch { }
        Log.Info($"[shot] audio default='{AudioOutput.DeviceName}' vol={AudioOutput.Volume:F2} mute={AudioOutput.Muted} devices=[{string.Join(" | ", AudioOutput.ActiveDevices())}]");

        var lines = new List<string> { "It's been a long day", "without you my friend", "And I'll tell you all about it", "when I see you again", "We've come a long way" };
        using var demoCover = MakeDemoCover();
        var f = new IslandFrame
        {
            Title = "See You Again",
            Logo = logo,
            Cover = demoCover,
            Artist = "Tyler, The Creator",
            Line = "And I'll tell you all about it when I see you again",
            LyricLine = "And I'll tell you all about it",
            Lines = lines,
            LyricIndex = 2,
            HasLyrics = true,
            LyricsKind = LyricsKind.Synced,
            Playing = true,
            Progress = 0.42,
            Elapsed = "01:12",
            Duration = "03:49",
            Karaoke = 0.45f,
            DotsActive = 1,
            Tint = new SKColor(0x2E, 0x7D, 0x32),
            TintAmount = 0.45f,
            WashAlpha = 0.8f,
            WashLeft = new SKColor(0x1A, 0x2E, 0x24),
            WashMid = new SKColor(0x12, 0x1E, 0x18),
            WashRight = new SKColor(0x0C, 0x14, 0x10),
            Hover = 1,
            MenuHover = 2,
            Bars = new[] { 0.22f, 0.38f, 0.61f, 0.48f, 0.76f, 0.92f, 0.67f, 0.54f, 0.81f, 0.63f, 0.44f, 0.58f, 0.72f, 0.36f, 0.51f, 0.28f },
            AudioActive = true,
            Beat = 0.25f,
            LyricsOffsetMs = 500,
            MenuLabels = new[] { "Music", "Lyrics", "Lyrics sync", "Output: Speakers", "Launch at startup: On", "Hide when stopped: On", "Hide when fullscreen: On", "Media hotkeys: On", "Settings", "Collapse", "Exit" },
        };

        // The collapsed pill now wears the same Spicy treatment as the lyrics page, so these
        // shots mirror the live path: the pill's line IS the active lyric line, with word spans
        // built exactly the way the live path builds them (estimate, since the sample sheet is
        // plain LRC). `pillWords` is what the taller surfaces below reuse.
        string pillLine = f.Line;
        f.Line = f.LyricLine;
        f.LyricsReveal = 1f; f.LineFade = 1f;
        f.Words = LrclibProvider.WordSpans(new LrcLine(TimeSpan.Zero, f.LyricLine),
                                           TimeSpan.Zero, TimeSpan.FromSeconds(2.6));
        var pillWords = f.Words;

        f.Karaoke = 1f; f.WordKaraoke = 1f; f.LineGlow = 0.6f;
        ShotOne(r, dir, 650, 120, s, Surface.Collapsed, "collapsed", f);

        // the word-by-word sweep in the pill, with its head visible mid-line
        f.Karaoke = 0.4f; f.WordKaraoke = 0.4f; f.LineGlow = 0.7f;
        ShotOne(r, dir, 650, 120, s, Surface.Collapsed, "collapsed-words", f);
        var (pLeft, pRight) = CollapsedSweepSplit(r, s, f, 0.2f);
        Log.Info($"[shot] collapsed sweep at 20%: word-mode lit L/R={pLeft}/{pRight} " +
                 "(the lit run must stay left of the pill's midline)");

        // a sheet with no word timing: the pill falls back to the single soft-edged line sweep
        f.Words = new List<LyricWordSpan>();
        f.Karaoke = 0.55f; f.WordKaraoke = 0.55f;
        ShotOne(r, dir, 650, 120, s, Surface.Collapsed, "collapsed-linesweep", f);

        // alternative visualizer styles in the pill
        f.VisualizerStyle = VisualizerStyle.Dots;
        ShotOne(r, dir, 650, 120, s, Surface.Collapsed, "collapsed-dots", f);
        f.VisualizerStyle = VisualizerStyle.Bars;

        // Proof that the collapsed pill follows a long lyric instead of clipping at a fixed
        // width: with a long line it grows toward the 640 DIP cap (the window is 720).
        f.Line = "We've come a long way from where we began and I'll tell you all about it when I see you again";
        ShotOne(r, dir, WinW, WinH, s, Surface.Collapsed, "collapsed-long", f);
        f.Line = pillLine;

        // no-player states: the collapsed pill itself carries the action (Open Spotify or Retry),
        // and the click path branches on f.NoPlayer instead of opening Music.
        f.NoPlayer = true;
        f.MediaSource = MediaSource.Spotify;
        f.Line = IslandRenderer.NoPlayerLabel(MediaSource.Spotify);
        ShotOne(r, dir, WinW, WinH, s, Surface.Collapsed, "collapsed-noplayer", f);
        f.MediaSource = MediaSource.AnyPlayer;
        f.Line = IslandRenderer.NoPlayerLabel(MediaSource.AnyPlayer);
        ShotOne(r, dir, WinW, WinH, s, Surface.Collapsed, "collapsed-noplayer-any", f);
        f.NoPlayer = false;
        f.MediaSource = MediaSource.Spotify;
        f.Line = pillLine;

        f.Karaoke = 0.72f;
        f.WordKaraoke = 0.72f;
        f.LineGlow = 0.75f;
        f.Words = pillWords;
        ShotOne(r, dir, WinW, WinH, s, Surface.Music, "music", f);
        f.VisualizerStyle = VisualizerStyle.Dots;
        ShotOne(r, dir, WinW, WinH, s, Surface.Music, "music-dots", f);
        f.VisualizerStyle = VisualizerStyle.Pulse;
        ShotOne(r, dir, WinW, WinH, s, Surface.Music, "music-pulse", f);
        f.VisualizerStyle = VisualizerStyle.Bars;
        ShotOne(r, dir, WinW, WinH, s, Surface.Lyrics, "lyrics", f);
        ShotOne(r, dir, WinW, WinH, s, Surface.Menu, "menu", f);
        // the same menu in Indonesian: menu rows stay canonical English in state, translated at draw
        Strings.Configure(UiLanguage.Indonesian);
        ShotOne(r, dir, WinW, WinH, s, Surface.Menu, "menu-id", f);
        Strings.Configure(UiLanguage.English);
        f.Volume = 0.62f;
        ShotOne(r, dir, WinW, WinH, s, Surface.Volume, "volume", f);

        // update download surface: determinate percent bar and indeterminate runner
        f.UpdateLabel = "Downloading v2.2.22\u2026";
        f.UpdateProgress = 0.62f;
        ShotOne(r, dir, WinW, WinH, s, Surface.Update, "update", f);
        f.UpdateProgress = -1f;
        ShotOne(r, dir, WinW, WinH, s, Surface.Update, "update-indeterminate", f);
        f.UpdateLabel = "";

        // transient lyric-sync OSD (Shift+wheel nudge): positive and negative offsets
        f.SyncOffsetMs = 300;
        ShotOne(r, dir, WinW, WinH, s, Surface.Sync, "sync", f);
        f.SyncOffsetMs = -250;
        ShotOne(r, dir, WinW, WinH, s, Surface.Sync, "sync-minus", f);
        f.SyncOffsetMs = 0;

        // settings surface - the body is taller than the standard 240 DIP window, so each shot is
        // taken at the height the window is grown to (see SkiaMode.FitWindowHeight); proving the
        // open lyric-source list renders means capturing it at its own height, not a clipped one.
        f.Surface = Surface.Settings;
        f.UiScale = 1.05; f.Opacity = 0.95; f.MonitorIndex = 0; f.MonitorCount = 2;
        f.Accent = AccentMode.Green;
        f.AccentOverride = IslandRenderer.AccentColorFor(AccentMode.Green);
        f.VisualizerStyle = VisualizerStyle.Dots;
        f.Language = UiLanguage.English;
        f.MediaSource = MediaSource.Spotify;
        f.HotkeyModifier = HotkeyModifier.CtrlAlt;
        f.Anchor = IslandAnchor.Center;
        f.HorizontalOffset = 0;
        ShotOne(r, dir, WinW, (int)Math.Ceiling(IslandRenderer.SettingsHeightPx()), s, Surface.Settings, "settings", f);
        f.LyricsSourceExpanded = true;
        f.LyricsSource = LyricsSource.Ttml;
        f.VisualizerStyle = VisualizerStyle.Pulse;
        ShotOne(r, dir, WinW, (int)Math.Ceiling(IslandRenderer.SettingsHeightPx(true)), s, Surface.Settings, "settings-source", f);
        f.LyricsSourceExpanded = false;
        f.VisualizerStyle = VisualizerStyle.Bars;
        f.AccentOverride = null;

        // localized Settings body: the longer Indonesian rows must still fit the 316-DIP body
        // and every row keeps its hit rect inside the closed 404-DIP canvas.
        Strings.Configure(UiLanguage.Indonesian);
        f.Language = UiLanguage.Indonesian;
        f.MediaSource = MediaSource.AnyPlayer;
        f.HotkeyModifier = HotkeyModifier.CtrlShift;
        f.Anchor = IslandAnchor.Right;
        f.HorizontalOffset = 20;
        ShotOne(r, dir, WinW, (int)Math.Ceiling(IslandRenderer.SettingsHeightPx()), s, Surface.Settings, "settings-id", f);
        Strings.Configure(UiLanguage.English);
        f.Language = UiLanguage.English;
        f.MediaSource = MediaSource.Spotify;
        f.HotkeyModifier = HotkeyModifier.CtrlAlt;
        f.Anchor = IslandAnchor.Center;
        f.HorizontalOffset = 0;

        // proof that the body colour follows the cover
        ProofTint(r, dir, s, f, new SKColor(0x2E, 0x7D, 0x32), "green");
        ProofTint(r, dir, s, f, new SKColor(0xB7, 0x1C, 0x1C), "red");
        ProofTint(r, dir, s, f, new SKColor(0xF5, 0xF5, 0xF5), "white");

        // proof that the lyric page reveal animates (staggered rows + active-line fade)
        f.Surface = Surface.Lyrics; f.TintAmount = 0f; f.WashAlpha = 0f;
        var (sungFull, tailFull) = LyricPixels(r, s, f, 1f, 1f);
        var (sungMid, _) = LyricPixels(r, s, f, 0.35f, 0.2f);
        Log.Info($"[shot] lyrics sweep pixels: sung full={sungFull} tail full={tailFull} sung mid={sungMid}");

        // Proof that the active line sweeps *word by word*: the same frame rendered with word
        // spans and with a single line span must differ, and in word mode every lit pixel has to
        // sit left of the sweep head. A line sweep alone would satisfy neither claim by itself.
        var wordSpans = f.Words;
        var (wLeft, wRight) = LyricWordSplit(r, s, f, 0.35f);
        f.Words = new List<LyricWordSpan>();
        var (lLeft, lRight) = LyricWordSplit(r, s, f, 0.35f);
        f.Words = wordSpans;
        Log.Info($"[shot] lyric sweep at 35%: word-mode lit L/R={wLeft}/{wRight} " +
                 $"line-mode lit L/R={lLeft}/{lRight} (word layout must differ and stay left)");
        f.Karaoke = 0.35f; f.WordKaraoke = 0.35f; f.LineGlow = 0.5f;
        ShotOne(r, dir, WinW, WinH, s, Surface.Lyrics, "lyrics-words", f);
        f.Karaoke = 0.72f; f.WordKaraoke = 0.72f; f.LineGlow = 0.75f;

        // proof that the show/hide fade dims the whole frame
        f.Surface = Surface.Music;
        Log.Info($"[shot] fade alpha: full={BodyAlpha(r, s, f, 1f)} mid={BodyAlpha(r, s, f, 0.45f)}");
    }

    /// <summary>Counts the near-white pixels on each side of the collapsed pill's centre. A word
    /// sweep at 20% should light only the first word on the left; this guards against the pill
    /// silently falling back to the full-line reveal.</summary>
    private static (int left, int right) CollapsedSweepSplit(IslandRenderer r, float s, IslandFrame f, float karaoke)
    {
        f.Karaoke = karaoke; f.WordKaraoke = karaoke; f.LineGlow = 0f; f.Animate = false;
        int w = 650, h = 120;
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        float bodyW = r.CollapsedWidthPx(f.Line, s), bodyH = 36 * s;
        r.Render(surface.Canvas, w, h, s, f, new IslandLayout(),
            new IslandMorph { BodyW = bodyW, BodyH = bodyH, Radius = 18 * s, Flare = 16 * s, Alpha = 1f });
        using var bmp = SKBitmap.FromImage(surface.Snapshot());
        float mid = w / 2f;
        int left = 0, right = 0;
        for (int y = 25; y < 62; y++)
            for (int x = 0; x < w; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.Alpha < 250 || p.Red < 230 || p.Green < 230) continue;
                if (x < mid) left++; else right++;
            }
        f.Animate = true;
        return (left, right);
    }

    private static int BodyAlpha(IslandRenderer r, float s, IslandFrame f, float alpha)
    {
        int w = (int)(WinW * s), h = (int)(WinH * s);
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        r.Render(surface.Canvas, w, h, s, f, new IslandLayout(),
            new IslandMorph { BodyW = 432 * s, BodyH = 176 * s, Radius = 32 * s, Flare = 28 * s, Alpha = alpha });
        using var bmp = SKBitmap.FromImage(surface.Snapshot());
        return bmp.GetPixel(w / 2, (int)(90 * s)).Alpha;
    }

    private static (int sung, int tail) LyricPixels(IslandRenderer r, float s, IslandFrame f, float reveal, float lineFade)
    {
        f.LyricsReveal = reveal; f.LineFade = lineFade;
        int w = (int)(WinW * s), h = (int)(WinH * s);
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        r.Render(surface.Canvas, w, h, s, f, new IslandLayout(),
            new IslandMorph { BodyW = 576 * s, BodyH = 176 * s, Radius = 32 * s, Flare = 28 * s, Alpha = 1f });
        using var bmp = SKBitmap.FromImage(surface.Snapshot());
        // The island body is opaque, so the text alpha shows up as blended luminance, not as
        // pixel alpha. "Sung" is the near-white run; "tail" is the unsung remainder at ~0.55.
        int sung = 0, tail = 0;
        for (int y = 20; y < 200; y++)
            for (int x = 470; x < 800; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.Alpha < 250) continue;
                if (p.Red > 230 && p.Green > 230) sung++;
                else if (p.Red is > 110 and < 180) tail++;
            }
        return (sung, tail);
    }

    /// <summary>Counts near-white pixels either side of the lyric column midline. At 35%, the
    /// word-by-word layout must differ from the single line sweep.</summary>
    private static (int left, int right) LyricWordSplit(IslandRenderer r, float s, IslandFrame f, float karaoke)
    {
        f.Karaoke = karaoke; f.LyricsReveal = 1f; f.LineFade = 1f;
        f.LineGlow = 0f; f.Animate = false;
        int w = (int)(WinW * s), h = (int)(WinH * s);
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        r.Render(surface.Canvas, w, h, s, f, new IslandLayout(),
            new IslandMorph { BodyW = 576 * s, BodyH = 176 * s, Radius = 32 * s, Flare = 28 * s, Alpha = 1f });
        using var bmp = SKBitmap.FromImage(surface.Snapshot());
        float mid = (480f + 768f) / 2f;
        int left = 0, right = 0;
        for (int y = 95; y <= 145; y++)
            for (int x = 478; x < 790; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.Alpha < 250 || p.Red < 230) continue;
                if (x < mid) left++; else right++;
            }
        f.Animate = true;
        return (left, right);
    }

    private static void ProofTint(IslandRenderer r, string dir, float s, IslandFrame f, SKColor tint, string name)
    {
        f.Surface = Surface.Music;
        f.Tint = DarkenIfBright(tint); f.TintAmount = 0.62f;
        int w = (int)(WinW * s), h = (int)(WinH * s);
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        r.Render(surface.Canvas, w, h, s, f, new IslandLayout(),
            new IslandMorph { BodyW = 432 * s, BodyH = 176 * s, Radius = 32 * s, Flare = 28 * s, Alpha = 1f });
        using var img = surface.Snapshot();
        using (var data = img.Encode(SKEncodedImageFormat.Png, 90))
            File.WriteAllBytes(Path.Combine(dir, "tint_" + name + ".png"), data.ToArray());

        using var bmp = SKBitmap.FromImage(img);
        long rr = 0, gg = 0, bb = 0, n = 0;
        for (int y = 40; y < 60; y++)
            for (int x = 200; x < 260; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.Alpha > 250) { rr += p.Red; gg += p.Green; bb += p.Blue; n++; }
            }

        // equaliser region (top-right): sample the bar colour
        long br = 0, bg = 0, bb2 = 0, bn = 0;
        for (int y = 42; y < 60; y++)
            for (int x = 650; x < 680; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.Alpha > 250 && Math.Max(p.Red, Math.Max(p.Green, p.Blue)) > 60) { br += p.Red; bg += p.Green; bb2 += p.Blue; bn++; }
            }

        Log.Info($"[shot] tint {name} #{tint.Red:X2}{tint.Green:X2}{tint.Blue:X2} -> body avg #{rr / Math.Max(1, n):X2}{gg / Math.Max(1, n):X2}{bb / Math.Max(1, n):X2} (n={n}) bars avg #{(bn > 0 ? br / bn : 0):X2}{(bn > 0 ? bg / bn : 0):X2}{(bn > 0 ? bb2 / bn : 0):X2} (n={bn})");
    }

    /// <summary>Synthetic cover art for the offline render samples (no third-party artwork).</summary>
    private static SKImage MakeDemoCover()
    {
        const int n = 256;
        var info = new SKImageInfo(n, n, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var c = surface.Canvas;

        using (var bg = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(n, n),
                new[] { new SKColor(0x0A, 0x1B, 0x12), new SKColor(0x1E, 0x4A, 0x2C), new SKColor(0x0B, 0x12, 0x0E) },
                new[] { 0f, 0.55f, 1f }, SKShaderTileMode.Clamp)
        })
            c.DrawRect(0, 0, n, n, bg);

        using (var sun = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateRadialGradient(new SKPoint(176, 78), 96,
                new[] { new SKColor(0xF4, 0xD9, 0x8A, 235), new SKColor(0xE8, 0xA9, 0x4B, 140), new SKColor(0xE8, 0xA9, 0x4B, 0) },
                new[] { 0f, 0.45f, 1f }, SKShaderTileMode.Clamp)
        })
            c.DrawCircle(176, 78, 96, sun);

        using (var hill = new SKPaint { IsAntialias = true, Color = new SKColor(0x0B, 0x1A, 0x12) })
        using (var p = new SKPath())
        {
            p.MoveTo(0, 190);
            p.CubicTo(50, 160, 96, 178, 140, 196);
            p.CubicTo(180, 212, 220, 190, 256, 170);
            p.LineTo(256, 256); p.LineTo(0, 256); p.Close();
            c.DrawPath(p, hill);
        }

        using (var hill2 = new SKPaint { IsAntialias = true, Color = new SKColor(0x06, 0x10, 0x0B) })
        using (var p = new SKPath())
        {
            p.MoveTo(0, 218);
            p.CubicTo(60, 200, 110, 224, 160, 214);
            p.CubicTo(200, 206, 230, 214, 256, 200);
            p.LineTo(256, 256); p.LineTo(0, 256); p.Close();
            c.DrawPath(p, hill2);
        }

        using (var star = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, 90) })
            for (int i = 0; i < 14; i++)
                c.DrawCircle(20 + (i * 53) % 220, 18 + (i * 37) % 110, i % 3 == 0 ? 1.4f : 0.8f, star);

        return surface.Snapshot();
    }

    private static void ShotOne(IslandRenderer r, string dir, int wDip, int hDip, float s, Surface surf, string name, IslandFrame f)
    {
        f.Surface = surf;
        int w = (int)(wDip * s), h = (int)(hDip * s);
        float bodyW = surf switch { Surface.Collapsed => r.CollapsedWidthPx(f.Line, s), Surface.Music => 432 * s, Surface.Lyrics => 576 * s, Surface.Volume => 236 * s, Surface.Sync => 300 * s, Surface.Update => 300 * s, _ => 316 * s };
        float bodyH = surf == Surface.Collapsed ? 36 * s
            : surf == Surface.Menu ? IslandRenderer.MenuHeightPx(f.MenuLabels.Length) * s
            : surf == Surface.Settings ? IslandRenderer.SettingsHeightPx(f.LyricsSourceExpanded) * s
            : surf == Surface.Volume ? 44 * s
            : surf == Surface.Sync ? 44 * s
            : surf == Surface.Update ? 72 * s : 176 * s;
        float rb = surf == Surface.Collapsed ? 18 * s : surf == Surface.Menu ? 26 * s
            : surf == Surface.Settings ? 28 * s : surf == Surface.Volume ? 22 * s
            : surf == Surface.Sync ? 22 * s
            : surf == Surface.Update ? 24 * s : 32 * s;
        float flare = surf == Surface.Collapsed || surf == Surface.Volume || surf == Surface.Sync ? 16 * s
            : surf == Surface.Update ? 22 * s : 28 * s;

        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var hit = new IslandLayout();
        r.Render(surface.Canvas, w, h, s, f, hit,
            new IslandMorph { BodyW = bodyW, BodyH = bodyH, Radius = rb, Flare = flare, Alpha = 1f });
        using var img = surface.Snapshot();
        using (var data = img.Encode(SKEncodedImageFormat.Png, 90))
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());

        using var bmp = SKBitmap.FromImage(img);
        Log.Info($"[shot] {name} png {w}x{h} body={bodyW:F0}px h={bodyH:F0} top=0 centred at {w / 2f:F0}");
        foreach (int y in new[] { 0, 2, 20, h / 2, h - 3 })
        {
            if (y < 0 || y >= h) continue;
            int l = -1, rr = -1;
            for (int x = 0; x < w; x++) { if (bmp.GetPixel(x, y).Alpha > 200) { if (l < 0) l = x; rr = x; } }
            Log.Info($"[shot]   y={y,4} L={l,4} R={rr,4} W={(l < 0 ? 0 : rr - l + 1),4} centre={(l < 0 ? -1 : (l + rr) / 2),4}");
        }

        // Layout proof: a surface taller than the window it is drawn into loses its bottom rows -
        // they render nowhere and their hit rects can never be clicked. Every interactive rect the
        // renderer registered has to sit inside the canvas, and the canvas has to cover the body.
        foreach (var (label, rect) in SurfaceRects(hit))
            if (rect.Width > 1 && !InsideCanvas(rect, w, h))
                Log.Warn($"[shot]   {name}: {label} outside the {w}x{h} canvas ({rect.Left:F0},{rect.Top:F0})-({rect.Right:F0},{rect.Bottom:F0})");
        if (bodyH > h + 0.5f)
            Log.Warn($"[shot]   {name}: body {bodyH:F0}px is taller than the {h}px window - the bottom {(bodyH - h):F0}px are clipped");
    }

    /// <summary>Every interactive rect a frame registered, named for the shot log.</summary>
    private static IEnumerable<(string Label, SKRect Rect)> SurfaceRects(IslandLayout hit)
    {
        yield return ("collapse", hit.Collapse);
        yield return ("prev", hit.Prev);
        yield return ("play", hit.Play);
        yield return ("next", hit.Next);
        yield return ("lyrics toggle", hit.LyricsToggle);
        yield return ("seek track", hit.SeekTrack);
        yield return ("volume mute", hit.VolumeMute);
        yield return ("volume track", hit.VolumeTrack);
        for (int i = 0; i < hit.MenuRows.Length; i++) yield return ($"menu row {i}", hit.MenuRows[i]);
        yield return ("scale slider", hit.SettingsScale);
        yield return ("opacity slider", hit.SettingsOpacity);
        yield return ("language", hit.SettingsLanguage);
        yield return ("player source", hit.SettingsMediaSource);
        yield return ("anchor", hit.SettingsAnchor);
        yield return ("anchor -", hit.SettingsAnchorMinus);
        yield return ("anchor +", hit.SettingsAnchorPlus);
        yield return ("hotkeys", hit.SettingsHotkeys);
        yield return ("visualizer", hit.SettingsVisualizer);
        yield return ("lyrics source", hit.SettingsLyricsSource);
        yield return ("monitor -", hit.SettingsMonMinus);
        yield return ("monitor +", hit.SettingsMonPlus);
        yield return ("back", hit.SettingsBack);
        for (int i = 0; i < hit.SettingsSwatches.Length; i++) yield return ($"swatch {i}", hit.SettingsSwatches[i]);
        for (int i = 0; i < hit.SettingsLyricsOptions.Length; i++) yield return ($"source option {i}", hit.SettingsLyricsOptions[i]);
    }

    private static bool InsideCanvas(SKRect r, int w, int h) =>
        r.Left >= -0.5f && r.Top >= -0.5f && r.Right <= w + 0.5f && r.Bottom <= h + 0.5f;
}
