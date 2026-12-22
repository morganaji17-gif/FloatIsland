# Changelog

## 2.2.23

- **Indonesian UI + language choice.** Every surface, menu row, tray label and balloon now follows the Windows display language, with a **Language** row in Settings to force System / English / Indonesian. Only display labels are translated; the canonical English keys still drive parsing and click dispatch, so switching language never changes behaviour.
- **Any player, not just Spotify.** A new **Player source** row in Settings switches between **Spotify only** and **Any player**: the SMTC manager now tracks any media session and follows the playing one (Spotify wins ties). When no player is active the collapsed pill shows its own action label, and its click tries to launch Spotify or retries discovery. Loopback visualizer capture stays Spotify-only.
- **No-player pill actions.** The collapsed pill reports *Waiting for a player* / *No media player - Retry* in the active language, and the add-on surfaces (Music, Lyrics) no longer open onto an empty session from it.
- **Tray diagnostics.** The tray menu gains **Open logs** (opens the log folder) and **Copy diagnostics** (copies version, OS, settings and the active session snapshot to the clipboard, with a balloon confirming).
- **Show/hide toggle hotkey + modifier choice.** `Ctrl+Alt+I` (or `Ctrl+Shift+I`) toggles the island manually; the **Hotkeys** row in Settings cycles between Ctrl+Alt and Ctrl+Shift for the media and toggle combos. A failed hotkey registration now names the missing combo in a balloon instead of failing silently.
- **Shift+wheel lyric timing nudge.** Hold Shift while scrolling over the island to nudge lyric timing by ±100 ms per notch (clamped to ±5 s) with a transient Sync OSD showing the resulting offset.
- **Position controls.** Settings gains a position anchor pill (Center / Left / Right) and −/+ chips that shift the island by 20 DIP steps (clamped to ±400 DIP), applied over the monitor's work area.
- **Peek on startup toggle.** The launch peek is now a setting (`peekOnStartup`, default on) exposed as a tray checkbox for a completely silent start.
- **Pure helpers and self-tests.** `AnchorX`, `ModifiersFor`, `NextEnum`, `WheelNudgeMs`, `NudgeOffset`, `NudgeHorizontalOffset`, `Strings.Resolve`, `SMTCManager.SelectSessionIndex` and `SupportReport.Build` are covered by `--selftest`; new `--skia-shot` scenes (`collapsed-noplayer`, `collapsed-noplayer-any`, `sync`, `sync-minus`, `menu-id`, `settings-id`) cover the new surfaces and Indonesian labels.

## 2.2.22

- **Scroll wheel + interactive Volume surface.** Scrolling over the island changes master volume by 4% per notch and peeks the Volume surface; the surface itself is now interactive - click the speaker badge to mute/unmute, click or drag the track to set volume, and the auto-dismiss timer resets on every change.
- **Per-monitor fullscreen hide.** The fullscreen check now compares the foreground window's monitor with the island's own, so a fullscreen game or video on another display no longer hides the island.
- **Idle render optimisation.** When paused, fully settled and untouched, the frame timer drops from 8 ms to 50 ms instead of repainting an identical frame 120 times a second; playing, interacting or any running spring returns to 8 ms.
- **Update download progress + Skip this version.** The updater shows an in-island download surface with the release label, percentage and a determinate (or indeterminate) progress bar, mirrored in the tray tooltip. The tray menu gains a **Skip** row that remembers the offered version so background checks stay quiet until a newer release appears or **Check for updates** is chosen.
- **Visualizer styles.** A new **Visualizer** row in Settings cycles Bars → Dots → Pulse; the selected style drives both the collapsed pill and the player surface.
- **Click-through fix.** The overlay polls the cursor each frame and toggles `WS_EX_TRANSPARENT` only while the pointer is outside the island body, so clicks reach the desktop outside the body and the island stays clickable over its own controls.

## 2.2.21

- **Instant track skips while lyrics are loading.** The refresh gate no longer waits on a lyric provider: metadata publishes first, then the lyric fetch runs fire-and-forget with a per-track cancellation token, so skipping during a slow or offline lookup updates the island immediately and the stale response can never land on the new track.
- **Updater verifies the installer before running it.** `FloatIsland.Setup.exe` is downloaded as before, then its SHA-256 is checked against the release's `SHA256SUMS.txt`; a mismatch or missing checksum deletes the download and refuses to launch it.
- **Lyrics cache + AMLL sheet cache.** Completed lookups are cached in memory for 24 hours (clean misses for 10 minutes; transport failures are not cached), AMLL TTML sheets are stored under `%APPDATA%\FloatIsland\cache\ttml` with a pruned 500-file cap, and local lyric folder listings are cached for 60 seconds.
- **Per-track lyric timing nudges.** `lyricsOffsets` stores a per-track nudge keyed by the track's stable key; the effective offset is the global `lyricsOffsetMs` plus the track's entry (±5 s). The **Lyrics sync** row edits the active track's nudge (middle click clears it back to the global value); with no track it edits the global offset.
- **`verticalOffset` and `visualizerEnabled` wired, dead settings removed.** `verticalOffset` (0-200 DIP) offsets the island below the top edge and `visualizerEnabled: false` skips loopback capture and hides the EQ bars. Removed the inert `launchOnStartup`, `startMinimized`, `showWhenMusicStarts`, `collapseWhenIdle` and `horizontalAlign` keys from settings.
- **Respects Windows' "Show animations" setting.** Animations now require both `enableAnimations` and the system `SPI_GETCLIENTAREAANIMATION` flag, polled every two seconds; with system animations off the island snaps instead of springing.
- **Pure timing helpers + tests.** Offset resolution, clock drift bleed, playhead projection and settings-slider mapping moved into `IslandTiming`; `--selftest` now covers them, the lyrics/listing caches, checksum parsing and the extended settings normalization.

## 2.2.20

- **Multi-language font fallback.** Lyrics and UI text in Japanese, Korean, Chinese, Arabic, Thai, Cyrillic, Greek, Devanagari and emoji render through system fallback typefaces per script run while preserving karaoke gradients and glows.
- **Space-free karaoke spans.** CJK and Thai lines without spaces are split into smooth timed karaoke chunks instead of one block of text.

## 2.2.19

- **Flare-wing seams fixed; sub-pixel text.** Glass tint and sheen now cover the full body path including the flare wings so no vertical seam appears at the edges, and text renders with sub-pixel positioning.
- **300 ms continuous clock smoothing.** SMTC timeline drift eases over a 300 ms low-pass instead of jumping, keeping the karaoke sweep continuous across periodic resyncs.

## 2.2.18

- **Unified glass colours.** Collapsed, Music, Lyrics, Menu, Settings and Volume share one obsidian glass base and accent-tinted wash, so switching surfaces no longer shifts the background colour family.

## 2.2.17

- **LyricsPlus provider.** Syllable-synced Apple Music / Musixmatch lyrics from the public LyricsPlus API with exact word/syllable timing and preserved inter-word spacing; added to the Auto chain after Spicy Lyrics and to the Spicy source order.
- **120 fps Stopwatch clock.** Frame timing and the playback clock use a high-resolution Stopwatch with 8 ms timer ticks (1 ms timer resolution while visible), and SMTC drift is corrected bidirectionally - seeks ≥500 ms lock immediately, jitter under 60 ms is ignored, and moderate forward/backward drift eases smoothly.

## 2.2.16

- **Glassmorphism overhaul + Spicy Lyrics analytical spring karaoke engine.** Expanded surfaces gain frosted album-art ambiance, glass rim highlights, glowing hairline progress and soft accent glows; word karaoke moves to analytical underdamped springs for per-word scale, lift and glow, with mid-line line glow, richer word gradients and Spicy word-timing rules (short source intervals are preserved and invalid overlaps clipped rather than stretched).

## 2.2.15

- **Spicy Lyrics API integration:** Auto checks the official API before AMLL and LRCLIB, after local files. The explicit Spicy API source uses the same endpoint. Exact-match search is required before fetching a track; syllables are combined into words while source word and line times are preserved. Provider and community contributor attribution is shown on the lyrics page. No API secret is embedded in the app; requests without a suitable key fall through to existing providers.
- **Smoother word karaoke timing:** preserve stated short line endings and word intervals, clip only invalid overlaps, and ease forward SMTC clock corrections without stepping backward on stale samples.

## 2.2.14

- **Fixed updater install detection.** The updater now recognizes a registered install when its registry path matches, or the default per-user installer directory when `Uninstall.exe` is present. Portable copies in other folders remain classified as portable.
- **Diagnostics:** added install-path classification tests for registry matches, default install fallback, missing uninstaller marker, and arbitrary portable folders.

## 2.2.13

- **Spicy Lyrics now carries into the collapsed pill.** The active lyric receives the same word-by-word soft-band sweep, current-word lift and bloom, and mid-line glow as the lyrics page. The title/artist fallback keeps its ordinary reveal when no lyric line is active; a sheet without word timings uses the single-line sweep. Existing source timestamps remain untouched.
- **The installer now shows what it is doing.** Between the "install?" confirmation and the "done" message it used to unpack the embedded payload and write the whole tree with no UI at all - a silent multi-second gap where a double-click looked like it had done nothing. A small native progress window (status line + determinate bar, real per-file progress during unpack and copy) now appears the moment the work starts and closes when it finishes. The uninstall path gets the same window.
- **Zip-slip guard while unpacking.** The payload is now extracted entry by entry with each target re-rooted and checked, so a corrupt or hostile archive cannot write outside the staging folder. As a side effect the bar advances on real work rather than a timer.
- **Diagnostics:** `--progress-selftest` exercises the progress window end to end (create, paint, worker, tear down) without touching the registry or the disk, so the installer UI path is verifiable on its own.

Note: the few seconds *before* the first dialog - the .NET single-file host decompressing this setup into `%TEMP%\.net` - run in the native host before any managed code, so nothing can be drawn there from inside the installer.

## 2.2.12

- **Fixed: a real AMLL sheet parsed as zero lines.** The AMLL format declares the default TTML namespace on `<tt>` and then *resets* it with `<div xmlns="">` around the body, so every lyric `<p>` arrives in the empty namespace while the parser looked only in the TTML namespace. The ID-first lookup was resolving the sheet, fetching it, and then dropping all 49 lines. Paragraphs are now matched by local name across both spellings, so a real sheet yields its full set: word starts, word ends and line ends, all the source's own.
- **Fixed: English sheets rendered with every word glued together.** Those sheets separate words with a real whitespace text node between spans (`</span> <span>`), which the XML parser was discarding. Whitespace nodes are now preserved and folded onto the preceding word, so a line reads `It's a.m. again` instead of `It'sa.m.again`. CJK sheets carry no such separators and are unchanged.
- **Wider Spotify ID read.** The ID matcher now also scans the media Title and Subtitle, not just the session's source-app identifier - a player that writes the track link into its own metadata is read too. The `spotify:track:` / `open.spotify.com/track/` URI form is still required, and a negative lookahead rejects 21-character and over-length runs instead of truncating a longer token into a plausible ID.
- **Diagnostics:** new `--ttml-probe <path>` parses one local sheet offline, exactly as the provider does. `--smtc-probe` now dumps the whole media-properties surface per session with the derived Spotify ID and states the no-ID-field boundary. `--lyrics-probe` accepts an optional 5th field as a Spotify ID and reports the AMLL TTML section (kind, lines, word-timed, stated line ends). `--selftest` covers the matcher boundary - URI form, web link, trailing slash, 21-char and over-length rejection, missing prefix - and the namespace-reset paragraph parse.

## 2.2.11

- **Actual TTML karaoke timing.** Auto lookup now checks the AMLL community TTML database by Spotify ID first when available, then falls back to conservative title/artist matching. The catalog is cached for up to a week and one matching TTML sheet is fetched on demand. Local `.ttml` files beat `.lrc` files. Word start/end and line-end timestamps are preserved; translations, romanisation and backing-vocal spans are excluded from the lead sweep.
- **SMTC Spotify IDs.** Read a canonical Spotify URI from the SMTC source identifier when present. Windows' standard media-properties API does not expose a TrackId field, so title/artist matching remains the normal fallback.
- **Settings source picker.** Added an explicit TTML option while keeping persisted source enum values stable. The picker is only useful if it is clickable, so the overlay window now grows to the Settings body - 264 DIP, and 370 with the list open - instead of clipping the monitor stepper and the **Back** row at the standard 240.
- **Diagnostics:** `--selftest` now covers malformed and valid catalog rows, direct Spotify IDs and aliases, metadata matching, exact TTML word/line ends, held notes and CJK spacing. `--skia-shot` still exercises the actual word-render path.

## 2.2.10

- **Word-by-word karaoke.** The lyrics page no longer sweeps the whole line at once - every
  word carries its own soft-edged sweep, so the light travels along the line the way it does
  in a proper karaoke view. The word being sung lifts (`1.5*sin(pi*p)` px) and blooms; the
  row's own glow still peaks at the line's midpoint and is gone by its end. Ported from
  **Spicy Lyrics** as before, but at word granularity this time.
- **Real word timings when the sheet has them.** Enhanced LRC -
  `[00:12.00]<00:12.00>Hello <00:12.60>world` - is parsed, and its inline timestamps drive
  the sweep exactly. A plain `.lrc` has no word timing, so the split is estimated from word
  length (a character-weighted share of the line's window) rather than pretending otherwise.
- **A line window instead of a line gap.** LRC carries a line's start and nothing else, so the
  end is estimated (`420 ms + 110 ms per character`, or the last inline word timestamp plus a
  breath, clamped inside the gap to the next line). That is what keeps the sweep from crawling
  across a 30-second instrumental.
- **Breathing dots through an interlude.** When the active line has finished and the next one
  is still more than 3 s away, the slot that will hold it shows three dots instead of an empty
  row, so the page keeps its shape while nothing is being sung.
- **Long lines end on a word.** A line too wide for the column is now truncated at a word
  boundary with an ellipsis, instead of being cut mid-glyph.
- **Cost:** the lyrics page is ~1.20 ms/frame at 125 % scaling (~7 % of one core) - about
  0.13 ms more than the single-line sweep, for one paint, gradient and clip per word. The TTML
  index/sheet network work runs asynchronously outside the frame loop. All new motion is skipped
  when animations are off.
- **Diagnostics:** `--selftest` covers the source-index match, malformed index rows, TTML clock
  times, line and word ends, held notes, CJK spacing, and the enhanced-LRC / estimate paths;
  `--skia-shot` renders the same frame with word spans and as a single line span and logs both,
  so the word path is proven to be the one drawing.
- **Docs:** [`docs/LYRICS.md`](docs/LYRICS.md) gains the word-by-word, line-window and
  interlude sections, a cost table, and the honest three-tier source behavior - TTML (exact
  word timing when available), enhanced LRC (exact starts), plain LRC (estimated).

## 2.2.9

- **The lyrics page animates like a proper karaoke view.** The active line now lights up
  with a soft-edged sweep instead of a hard cut, a glow that peaks halfway through the line
  and fades out by the end of it, and a page that is graded by depth rather than by
  brightness: the sung run is full, the unsung tail sits just above half, and the rows
  above the active line sit slightly darker than the ones below so the page leans forward
  toward what is coming. Distant rows also soften a little. The motion language is ported
  from **Spicy Lyrics** (the Spicetify lyrics extension), constants and all - it costs
  ~0.2 ms on the lyrics page (1.07 ms/frame at 125 % scaling) and is skipped entirely when
  animations are off.
- **Docs:** [`docs/LYRICS.md`](docs/LYRICS.md) writes down the whole mapping - every
  spring, spline and alpha from the reference, what was adopted, what was adapted and why,
  plus the honest limitation: LRC has no word-level timing, so word-by-word motion has to
  be estimated until a word-timed provider lands.
- **Diagnostics:** the lyrics render sample now measures the sweep itself - lit pixels
  versus unsung-tail pixels - instead of counting background pixels, so a regression in
  the lyric page shows up as a number in `--skia-shot`.

## 2.2.8

- **Fix: taking an update no longer resets your settings.** The installer now knows a fresh
  install from an upgrade. A fresh install turns on autostart and the desktop shortcut as
  before, but an upgrade leaves both exactly as you had them instead of silently re-enabling
  what you turned off. `--startup` / `--desktop` are the explicit "turn it on" flags; omitting
  both means "leave it as it is".
- **Fix: the updater no longer installs a second copy.** *Update to vX* now hands the installer
  the folder the app is already running from, so it upgrades in place. A portable (unzipped or
  `install.ps1`) copy is not self-updated at all - it is told it is portable and sent to the
  download page, instead of quietly installing a twin into `%LOCALAPPDATA%\Programs`.
- **Fix: MSIX installs skip the self-updater.** A packaged app is updated by the App Installer,
  so the update check is skipped and the *Check for updates* row is not shown there.
- **Diagnostics:** unhandled exceptions now log the full exception (message **and** stack
  trace), and unobserved task exceptions are logged too, instead of a single line with no
  location. An access violation inside the runtime is native and still needs a WER dump.
- **CI:** the installer is built and given a full install → upgrade → uninstall round-trip on
  every push, not only when a tag is cut, so a broken setup cannot sit on `main`.
- **Docs:** the code-signing section now covers Azure Trusted Signing and SignPath.io, with the
  exact secret wiring for the release workflow.

## 2.2.7

- Smaller download: `FloatIsland.Setup.exe` is **86 MB instead of 139 MB**. The single-file
  bundle was shipping the entire .NET runtime uncompressed. Same payload, same install - it
  just extracts on first run instead of arriving raw.

## 2.2.6

- New: **one-click installer.** `FloatIsland.Setup.exe` installs the app into
  `%LOCALAPPDATA%\Programs\FloatIsland` for the current user - no UAC prompt - creates a Start
  menu shortcut (and optional desktop one), registers a real *Apps & features* entry with a
  working Uninstall, and offers to start the app. Nothing is bundled at build time: the payload
  is the app's own publish output, embedded in the setup binary by `installer/build.ps1`.
  Silent / scripted use: `--silent`, `--dir`, `--no-startup`, `--no-desktop`, `--no-register`,
  `--appid`, `--uninstall`. Every run appends to `%TEMP%\FloatIsland-setup.log`.
- New: **real tray icon.** Right-click it for the whole app: Show island, Music, Lyrics,
  Settings, *Launch at startup*, *Check for updates*, About, Quit. Left-click brings the island
  back. This matters because the island hides itself whenever Spotify is not playing, so before
  this there was no visible sign the app was running. The tooltip tracks the current track.
- New: **automatic update check.** A few seconds after launch the app asks GitHub for the
  latest release and, if there is a newer one, says so in a tray balloon. Choosing *Update to
  vX* downloads `FloatIsland.Setup.exe` and hands over to it; if a release carries no installer
  it opens the release page instead. The check is silent and failure is not an error - offline
  or rate-limited just means no balloon.
- New: **MSIX package path** (`installer/msix/`). `build-msix.ps1` publishes, stages a
  manifest, generates the tile images from `Assets/logo.png` with `makeappx`, and signs with
  `signtool`. Windows will not install an unsigned MSIX, and the signing certificate's Subject
  must match the manifest `Publisher`, so the script takes `-Publisher` / `-Pfx`, or `-SelfSign`
  for a throwaway test cert. Needs the Windows SDK.
- New: the release workflow builds and attaches `FloatIsland.Setup.exe`. A tag release now
  takes its version from the tag, so the badge, the installer's *Apps & features* entry and the
  release name cannot drift apart.
- Fix: `NOTIFYICONDATA` now carries the Vista+ balloon fields, and the callback message id is
  set - without it Windows posted tray clicks to `WM_NULL` and the icon did nothing.

## 2.2.5

- Fix: the version badge in the menu and Settings read `v2.2` on every 2.2.x build, because
  it printed major.minor only. It now prints the full `v2.2.5`, so the badge actually tells
  you which build is running.

## 2.2.4

- Fix: the island could vanish without a word. `ComputeTint()` read the cover art through
  `SKBitmap.FromImage`, which copies the decoded image via `sk_image_read_pixels`; a refresh
  that swapped in the next track's artwork disposed the old image while that copy was still
  reading it, and the process died with `0xc0000005` in `coreclr.dll` - no log line, no
  dialog, just gone (Event Viewer: *Application Error / .NET Runtime 1026*, faulting module
  `coreclr.dll`, stack `SKBitmap.FromImage -> SkiaMode.ComputeTint`). Now:
  - the tint is sampled from a 64x64 raster surface, and only from an image the caller owns,
    so no other thread can free it mid-read;
  - refreshes are serialised (`SemaphoreSlim`), so two `MediaChanged` / `PlaybackChanged`
    events can no longer interleave a cover swap;
  - replaced covers are retired and disposed on the frame thread after the frame that could
    still reference them has been painted.
- Fix: the `[skia] rect ...` placement probe logged every 2 s at INFO - about 43k lines a day.
  It is now DEBUG.

## 2.2.3

- New: menu row **Hide when fullscreen** - the behaviour existed but was only reachable by
  editing `settings.json`. Turn it off and the island stays up over games and fullscreen
  video; turn it back on and it steps out of the way again. The row reads its state
  (`On`/`Off`), saves immediately, and turning it off brings the island back on the next
  frame instead of waiting for the half-second fullscreen poll.
- Fix: a second launch (shortcut, Start menu, Windows search) could not find the running
  island - `FindWindow` matched class *and* title, and the overlay's title did not survive
  creation, so the lookup found nothing and the launch silently did nothing. The window now
  gets its title set explicitly and is matched by class only.
- App registration so it shows up as an installed app: Start menu shortcut (both
  `Float Island` and `FloatIsland` spellings), `App Paths\FloatIsland.exe`, an
  *Applications* entry, and an *Uninstall* entry for Settings > Apps.

## 2.2.2

- Fix: **lyrics started in sync then slid off the vocal.** The lyric sheet was chosen by
  declared run time alone, and LRCLIB has rows that match the studio cut's duration while
  their timestamps belong to a different edit (official video, extended mix) - so line 1
  landed on the voice and everything after drifted, up to ~50 s by the outro. Candidates are
  now ranked on run time *and* where the sheet's own last timestamp falls
  (`LrclibProvider.FitScore`). Measured on a live track: the pick for
  *Last Friday Night (T.G.I.F.)* moved from a sheet ending at 4:43.69 (track is 3:50.73) to
  one ending at 3:41.96.
- New: if no correctly timed sheet exists, the timestamps are stretched onto the real run
  time instead of drifting (logged as `LRCLIB: only sheet available ... stretched by`).
- Karaoke rows (instrumental/karaoke LRCLIB entries) carry a small fit penalty so a vocal
  sheet at the same run time is preferred.
- Fix: a clock resync can no longer move the lyric clock backwards - it only advances it -
  so a republished timeline value that lands behind the extrapolated clock cannot snap the
  sweep back inside a line. Paused playback no longer extrapolates the clock at all
  (`SkiaMode.LivePosition`).
- `--lyrics-probe 'Title|Artist|Album|seconds'` accepts a track length, which is how the
  sheet ranking is exercised without Spotify holding that track.

## 2.2.1

- Fix: **lyrics ran ~3 s behind the audio.** Windows/Spotify only refresh the media
  timeline every few seconds (measured ~4.5 s), so reading `TimelineProperties.Position`
  straight gave a position up to 3 s stale. The live position is now reconstructed from
  `LastUpdatedTime` (capped at 8 s as a sanity bound) and re-anchored about once a second
  while playing, so the karaoke sweep and the line index track the voice.
- Fix: **a few seconds of lag when a track changed.** A track change inside the same
  session raises `MediaPropertiesChanged`, which nothing was listening to - the island kept
  the previous song (and its lyrics) until the next playback/timeline event. Now subscribed,
  plus a follow-up read ~0.6 s later for the window right after a skip where Spotify can
  still report the previous track's metadata.
- New: the collapsed pill **widens with a long lyric** (up to 640 of the 720 DIP surface)
  instead of clipping at a fixed 452; `--skia-shot` renders a `collapsed-long` sample that
  logs the measured width as proof.
- Lyrics sync steps are 0.1 s (were 0.5 s), clamped to ±5 s, since the clock fix leaves
  only a small residue to trim.
- Fix: seeking moved our own clock immediately instead of waiting for the next SMTC event.
- Fix: `--selftest`, `--skia-shot`, `--skia-bench`, `--skia-demo` and `--make-icon` ran
  behind the single-instance mutex, so on a machine with the island already up they exited
  silently and *looked* like they passed. They now run before the mutex is taken - which is
  also what the CI smoke test needs.
- `--smtc-probe` now logs `LastUpdatedTime`, its age and the corrected position, which is
  how the ~4.5 s re-publish cadence above was measured.

## 2.2.0

- New: **Settings surface** inside the island - drag sliders for **Size** (0.80-1.40x,
  scales the whole island including type) and **Opacity**, a live accent swatch strip
  (Album / Green / Blue / Pink / Amber / Mono) and a **Monitor** stepper. Persists as
  `uiScale`, `opacity`, `accent`, `monitorIndex`.
- New: `tools/sign.ps1` Authenticode-signs the binaries (dev cert / `.pfx` / thumbprint)
  with no SDK needed, timestamped; the release workflow signs the zips when the
  `SIGNING_PFX_BASE64` secret is set.
- New: in-island settings replace the WPF settings dialog entirely.
- Removed: the WPF renderer, its window, tray service, converters and artwork-cache
  (WPF/media-imaging). The app is now a single Skia/Win32 layered-window build; the exe
  brings up the overlay directly with no renderer flag. `ArtworkCache` is gone - artwork
  is decoded straight to `SKImage` in `SkiaMode` and in `--art-probe`.
- Fix: SMTC reads that threw ("Thread is running or terminated") now tear the manager
  down and re-request it (with backoff) instead of going quiet until restart. The
  background refresh also retries three times.
- Fix: *Launch at startup* wrote a bare `dotnet.exe` when the app ran through the
  runtime; it now registers the runtime plus the assembly so it actually relaunches.
- New: global media hotkeys - `Ctrl+Alt+Space` play/pause, `Ctrl+Alt+Left/Right`
  prev/next, with a short visual peep. Toggle with the *Media hotkeys* menu row.
- New: **Lyrics sync** menu row (+/- 0.5 s, middle resets) writes `lyricsOffsetMs` and
  applies the nudge to both the karaoke sweep and the scrolling page.
- New: hide while a fullscreen app is in the foreground (`hideWhenFullscreen`), polled
  twice a second and compared against the whole monitor rect.
- Menu: three more rows (Lyrics sync, Media hotkeys, Settings); the body sizes to the
  row count (316 x 198-232) instead of a fixed 216.
- Fix: `RebuildMenu` ran off the end of a 7-slot array after the new rows; the app stayed
  alive but drew nothing. Menu array is sized to the row list now.
- Fix: "ran it, nothing appeared". The island peeks for ~4.5 s on launch with a
  *Waiting for Spotify...* pill, launch is now logged (show/hide/audio), and the log names
  the SMTC session it found.
- Fix: the overlay no longer swallows mouse clicks - the empty part of the surface is
  hit-tested as `HTTRANSPARENT`, so only the island body is clickable.
- New: launching the app a second time asks the running island to show itself instead of
  exiting silently.
- New: `--skia-demo [seconds]` draws a live sample player on the real layered window
  (no Spotify needed) and logs window visibility + a bitmap alpha probe.
- Docs: troubleshooting section, and a concrete note for Trend Micro AV blocks.
- Visual pass over every Skia surface: album-tinted halo, glassy body highlight,
  solid white transport button, progress knob, bottom-edge playback line, audio bars
  on the collapsed pill and player, and a cleaner page indicator.
- Rebuilt the quick-settings menu (316x216): grouped icon rows, inline on/off switches,
  the active output device, chevrons and a version chip.
- Lyrics page: album-tinted active-line marker, a soft wash glow and slightly larger type.
- New `docs/banner.png` hero and tight screenshot crops; `tools/make-banner.ps1`.
- `--skia-shot` now renders a synthetic cover (no third-party artwork) and a realistic
  seven-row menu.

## 2.1.0

- Added an experimental Skia renderer (`--skia`): a raw Win32 layered window drawn
  with SkiaSharp instead of a WPF `AllowsTransparency` window, which WPF composites
  in software.
- Island surfaces: collapsed LINE pill, MUSIC player, LYRICS page, MENU and VOLUME.
- Karaoke lyric sweep, album-tint wash, page dots, title marquee, hover states.
- Media output switcher: the volume surface (Core Audio) and a MENU row that cycles
  the default playback device.
- Spring-morphed body geometry, fade+shrink show/hide.
- `install.ps1` publishes the app and creates Start Menu / Desktop shortcuts.
- `--selftest` for pure-logic assertions.

## 2.0.0

- Attached top-edge notch, spotify-only SMTC, synced lyrics (LRCLIB / local LRC),
  and a real audio-reactive visualizer driven by per-process WASAPI loopback.
- Settings window, tray icon, launch-on-startup.
