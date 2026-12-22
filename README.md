<div align="center">
  <a href="https://github.com/morganaji17-gif/FloatIsland">
    <img src="docs/banner.png" alt="Float Island - a dynamic island for Spotify on Windows 11" width="100%">
  </a>

  <p>
    <a href="https://github.com/morganaji17-gif/FloatIsland/actions/workflows/build.yml"><img src="https://github.com/morganaji17-gif/FloatIsland/actions/workflows/build.yml/badge.svg" alt="Build"></a>
    <img src="https://img.shields.io/badge/Windows-11-0078D4?style=flat-square&logo=windows11&logoColor=white" alt="Windows 11">
    <img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10">
    <img src="https://img.shields.io/badge/license-MIT-2ea44f?style=flat-square" alt="MIT license">
    <img src="https://img.shields.io/badge/Players-Spotify%20%2B%20any-1DB954?style=flat-square&logo=spotify&logoColor=white" alt="Spotify and any SMTC player">
  </p>

  <p><b>A dynamic-island style overlay for Spotify on Windows 11.</b><br>
  Synced lyrics, album-tinted glass, audio-reactive details - and nothing rendered while paused.</p>
</div>

<p align="center">
  <img src="docs/demo.png" alt="Collapsed pill, player and lyrics surfaces" width="620">
</p>

Float Island hangs from the top centre of the screen and stays out of the way. It reads
media sessions through Windows SMTC - Spotify by default, or any player when you switch
**Player source** - fetches word-timed lyrics from AMLL TTML when available (or synced lyrics
from LRCLIB and local files), and paints a compact player that morphs between a one-line pill, a
full player, a karaoke lyrics page, a quick menu and a settings surface - all inside one
continuous shape.

## Highlights

- **Attached, not floating in the middle** - a flat top edge, flared shoulders, rounded
  lower corners, flush against the display. No title bar, no frame, no taskbar entry,
  and it never steals focus.
- **Spotify first, or any player** - **Spotify only** is the default; switch **Player source**
  to **Any player** and the island follows whichever SMTC session is playing (Spotify wins
  ties). Loopback visualizer capture stays Spotify-only.
- **Indonesian UI** - every surface, menu row, tray label and balloon follows the Windows
  display language; the Settings **Language** row forces System / English / Indonesian.
  Switching language only translates display text - canonical English keys keep parsing and
  clicks identical.
- **Synced lyrics** - Spicy Lyrics API, AMLL TTML (real word timings when the community catalog has a match),
  LRCLIB and/or local `.ttml` / `.lrc` files, with a word-by-word karaoke sweep and breathing dots
  through a long break. Spicy Lyrics API uses the official API and requires a supported key; no secret key is shipped in the app.
- **Album tint** - the body follows the dominant colour of the cover art, with a soft
  coloured halo, a tinted progress bar and a matching menu accent.
- **Real audio-reactive input** - Windows **process loopback capture** isolates Spotify's
  rendered audio (not the microphone, not other apps) and drives the visualizer, which can
  be drawn as equaliser **Bars**, **Dots** or a **Pulse** ring.
- **Scroll for volume** - the mouse wheel over the island changes master volume and peeks
  the interactive Volume surface (click to mute, drag the track to set the level).
- **A menu that feels native** - icon rows, inline on/off switches, the current output
  device, a lyric-timing stepper, and a version chip.
- **Looks you can tune in place** - a Settings surface inside the island: size (0.80-1.40x),
  opacity, an accent theme (album-following or fixed green / blue / pink / amber / mono),
  a visualizer style (Bars / Dots / Pulse), the lyrics source, **Language**, **Player source**,
  **Position** (Center / Left / Right anchor plus 20 DIP offset chips, ±400 DIP) and which
  monitor it sits on. Sliders drag; nothing reopens a dialog.
- **Global hotkeys** - `Ctrl+Alt+Space` / `Left` / `Right` for play-pause and track skip,
  `Ctrl+Alt+I` to show/hide the island, with a quick visual peep so a keypress always has
  feedback. The **Hotkeys** row switches the modifier pair to `Ctrl+Shift`.
- **Lyric timing nudge** - **Shift+wheel** over the island nudges the active track's lyric
  timing by 100 ms per notch (clamped ±5 s) and shows a transient Sync OSD with the offset.
- **Diagnostics in the tray** - **Open logs** opens the log folder; **Copy diagnostics** copies
  version, OS, settings and the active SMTC session to the clipboard.
- **Peek on startup** - the 4.5 s launch peek is a tray toggle (`peekOnStartup`); turn it off
  for a fully silent start.
- **Out of the way** - hides itself while a fullscreen app is focused on the same monitor, and
  the overlay is click-through outside the island body.
- **Event-driven** - no metadata polling, a slow idle tick when paused and settled, and no
  frame is blitted while hidden.

## A closer look

| Collapsed | Player | Lyrics |
|:---:|:---:|:---:|
| <img src="docs/collapsed-crop.png" alt="Collapsed pill" width="100%"> | <img src="docs/music-crop.png" alt="Expanded player" width="100%"> | <img src="docs/lyrics-crop.png" alt="Lyrics page" width="100%"> |

| Menu | Settings | Volume |
|:---:|:---:|:---:|
| <img src="docs/menu-crop.png" alt="Quick settings menu" width="100%"> | <img src="docs/settings-crop.png" alt="Settings surface with scale, opacity, accent and monitor" width="100%"> | <img src="docs/volume-crop.png" alt="Volume surface" width="100%"> |

| Album tint: green | red | white |
|:---:|:---:|:---:|
| <img src="docs/tint_green-crop.png" alt="Green album tint" width="100%"> | <img src="docs/tint_red-crop.png" alt="Red album tint" width="100%"> | <img src="docs/tint_white-crop.png" alt="White album tint" width="100%"> |

### Lyrics, word by word

The active line lights up one word at a time. The frame below is 35 % into the line: the
sung words are white, the word in flight is lifted and blooming, and the rest of the line
is still at its unsung weight. Real word timings are used when the sheet has them
(enhanced LRC); otherwise the split is a character-weighted estimate.

<img src="docs/lyrics-words-crop.png" alt="Word-by-word karaoke sweep, mid-line" width="620">

The same word-by-word sweep, soft leading band, and lift/bloom now run in the collapsed pill too. The pill shows the current lyric line while lyrics are active; without a lyric line it keeps the normal title-and-artist reveal. Source word and line end times stay as stated by the sheet; only sheets without word timestamps use the existing character-weighted estimate.

### Design notes

The interface is drawn with Skia at 60 fps and animated with a spring (stiffness 240,
damping 25). The body morphs inside a fixed surface, so every transition - pill to player,
player to lyrics, menu open, settings open - is one continuous shape. The window itself only
changes size when you change **Size** (it grows with the content so nothing clips).

- **Type**: Plus Jakarta Sans (SemiBold / Medium / Bold), bundled under the SIL OFL.
- **Surface**: a near-black vertical gradient, a hairline top highlight, a soft bottom
  edge, and an album-coloured glow that is contrast-clamped so white text always reads.
- **Artwork**: rounded cover with a drop shadow, an inner top light and a tinted halo.
- **Controls**: a solid white play button, hover halos, a progress knob, and a
  bottom-edge playback line on the collapsed pill.
- **Lyrics**: the active line gets an album-tinted marker, the page reveals in a stagger,
  and the album wash fades in behind the text.
- **Menu**: grouped rows, real switches, a chevron for navigation and a `vX.Y` chip.
- **Settings**: two drag sliders (size, opacity), an accent swatch strip that previews the
  live cover tint on the *Album* chip, a visualizer style pill (Bars / Dots / Pulse), the
  lyrics-source picker and a monitor stepper.

## Requirements

- **OS**: Windows 11 (process loopback needs build 20348+; degrades gracefully otherwise)
- **App**: Spotify Desktop for Windows; with `mediaSource: "AnyPlayer"` (Settings → **Player
  source**) any player exposing a Windows SMTC session works
- **Runtime**: .NET 10 Desktop Runtime (x64) for the framework-dependent build

## Nothing appears? (troubleshooting)

Float Island is built to stay invisible until there is something to show, so "I ran it and
nothing happened" is usually one of these, in order:

1. **It is hidden until a player is playing.** Launch it and you'll see a *"Waiting for
   Spotify…"* pill for ~4.5 s; after that it hides itself until playback starts. Open the
   **Spotify desktop** app and press play - or switch **Player source** to **Any player** and
   play anything that reports to Windows SMTC. With **Peek on startup** off there is no
   launch peek at all.
2. **Force it up:** left-click the tray icon, `Ctrl+Alt+I` (or `Ctrl+Shift+I`), or **run the
   app a second time** — a second launch now asks the running island to show itself instead
   of silently exiting.
3. **Prove the renderer works, without Spotify:** `FloatIsland.exe --skia-demo` draws a
   sample player for a few seconds. If that appears, detection is the only question.
4. **Antivirus.** Unsigned builds are blocked by behaviour-based AV. On a machine with
   **Trend Micro** the exe can refuse to start (`Access is denied`, nothing shows) even
   though it ran yesterday. Sign the build ([Code signing](#code-signing)), add a folder
   exception (see [SECURITY.md](SECURITY.md)), or run the assembly through the runtime:
   `dotnet .\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\FloatIsland.dll` - that
   path is not blocked, which is handy for local builds.
5. **Check the log:** `%APPDATA%\FloatIsland\Logs\floatisland_YYYYMMDD.log`, or tray →
   **Open logs**. It records every show/hide, the SMTC session it found, and whether audio
   capture started. **Copy diagnostics** puts the version, OS, settings and session snapshot
   on the clipboard for a bug report.

## Antivirus and SmartScreen

Float Island is unsigned, and it does a few things that look suspicious to a heuristic
engine (it overlays the desktop, captures **Spotify's own** audio to drive the
visualiser, and can add itself to autostart if you ask it to). Behaviour-based AV
products - Trend Micro, Kaspersky, Avast - and SmartScreen may therefore block or warn
about it. It is a **false positive**; see [SECURITY.md](SECURITY.md) for exactly what
the app does and does not do.

- Verify a download against the `SHA256SUMS.txt` on the release page:
  `Get-FileHash FloatIsland-win-x64.zip -Algorithm SHA256`
- Or build it yourself from source.
- Or whitelist the folder in your AV product.

The permanent fix is code signing; signed binaries carry reputation and stop being
flagged. See below for how to sign a build.

## Code signing

Signing is optional but it is the root fix for the AV/SmartScreen warnings above.
[`tools/sign.ps1`](tools/sign.ps1) Authenticode-signs the binaries with the built-in
`Set-AuthenticodeSignature`, so no Windows SDK or `signtool` is required. Every signature
is timestamped (SHA-256), so it stays valid after the certificate expires.

Three ways to get a certificate:

| Mode | How | Clears |
|---|---|---|
| **CA / EV cert** | `-Thumbprint <hex>` (cert in `Cert:\CurrentUser\My`) | SmartScreen, and most AV - reputation is what matters |
| **PFX on disk** | `-Pfx cert.pfx -PfxPassword ...` | same, for CI |
| **Self-signed (dev)** | `-SelfSigned [-TrustRoot]` | Windows' own "unknown publisher" locally; **not** reputation |

```powershell
# local dev cert, trusted in the current user's stores, then sign the Release build
powershell -ExecutionPolicy Bypass -File .\tools\sign.ps1 -SelfSigned -TrustRoot

# sign with a real certificate
powershell -ExecutionPolicy Bypass -File .\tools\sign.ps1 -Thumbprint 1A2B3C4D...

# sign a whole publish folder (what the release workflow does)
powershell -ExecutionPolicy Bypass -File .\tools\sign.ps1 -Pfx .\cert.pfx -PfxPassword $env:PFX_PW -Path .\dist
```

`-TrustRoot` puts the dev cert in `LocalMachine\Root` when you are elevated, otherwise
`CurrentUser\Root` - where Windows shows a one-time "install this certificate?" prompt.
Note that a **self-signed** cert only removes Windows' own warning; a reputation-based AV
such as Trend Micro may still block the exe, which is why a CA- or EV-issued certificate
(or a folder exception) is the real fix. This is not hypothetical: a self-extracting
`FloatIsland.Setup.exe` built from this tree is quarantined by Trend Micro seconds after it
is written, while the same code run from the framework-dependent `FloatIsland.Setup.dll`
completes an install normally. Signed, the exe keeps its reputation and stops being flagged.

### Getting a certificate that works in CI

A traditional OV/EV certificate is issued on a hardware token, which cannot be handed to a
cloud runner. Two options fit this project:

| Service | Cost | How it fits |
|---|---|---|
| **Azure Trusted Signing** | ~$10/month | A signing account + certificate profile; the workflow calls the signing API. No token, no `.pfx`. Best fit for a single-maintainer project. |
| **SignPath.io** | free for OSS | GitHub App based; it signs the artifact in its own step. |

Releases are signed automatically when the `SIGNING_PFX_BASE64` and `SIGNING_PFX_PASSWORD`
repository secrets are set (a base64-encoded `.pfx` plus its password); otherwise the
release workflow skips the step and ships unsigned zips. To wire it up:

```powershell
# turn an exportable .pfx into the two secrets (gh CLI, or paste in the web UI)
$b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes('cert.pfx'))
"$b64" | gh secret set SIGNING_PFX_BASE64
"the-pfx-password" | gh secret set SIGNING_PFX_PASSWORD
```

The step signs the two publish folders and, last, `dist-installer\FloatIsland.Setup.exe` -
last because the app payload is already embedded inside it by that point. If you move to
Azure Trusted Signing or SignPath, replace the `Sign binaries (optional)` step in
`.github/workflows/release.yml`; everything downstream reads the signed files and does not
care which tool produced the signature.

## Download

Grab a file from the **[latest release](https://github.com/morganaji17-gif/FloatIsland/releases/latest)**:

| Asset | Size | Needs |
|---|---|---|
| `FloatIsland.Setup.exe` | ~86 MB | nothing - **the installer**: run it and you are done |
| `FloatIsland-win-x64.zip` | ~46 MB | nothing - **self-contained**, unzip and run |
| `FloatIsland-win-x64-fdd.zip` | ~11 MB | the .NET 10 Desktop Runtime |

**Install (easiest)**

Run `FloatIsland.Setup.exe`. It installs for the current user only - no administrator prompt -
into `%LOCALAPPDATA%\Programs\FloatIsland`, adds a Start menu shortcut (and a desktop one if
you tick it), registers an entry in **Settings -> Apps -> Installed apps** with a working
Uninstall, and can add the app to Windows startup. It can also start the app when it finishes.

It has no UI beyond a couple of confirmations, so it can also be run unattended:

```powershell
# install quietly, no startup entry, no desktop shortcut
FloatIsland.Setup.exe --silent --no-startup --no-desktop

# install somewhere else, under a different app id (useful for testing side by side)
FloatIsland.Setup.exe --silent --dir "D:\Apps\FloatIsland" --appid FloatIsland.Test

# remove it
"%LOCALAPPDATA%\Programs\FloatIsland\Uninstall.exe" --uninstall --silent
```

Every run appends to `%TEMP%\FloatIsland-setup.log`, which is the only way to see what a
silent install did.

**Portable (no install)**

1. Unzip anywhere (e.g. `C:\Users\<you>\FloatIsland`).
2. Run `FloatIsland.exe`.
3. Optional, for Start Menu / Desktop shortcuts:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Shortcuts.ps1
   ```

The zips are **self-contained** (no .NET install required).

> **SmartScreen**: the builds are unsigned, so Windows may warn the first time.
> Choose *More info* -> *Run anyway*. If the file was blocked after unzipping, open the
> zip's **Properties -> Unblock** before extracting, or right-click the exe ->
> Properties -> Unblock.

No background service, no account, no telemetry. It only needs Spotify Desktop running.

> **MSIX.** There is also an MSIX packaging path under `installer/msix/`. MSIX is the tidiest
> install Windows offers, but it will not install unsigned, and the signing certificate's
> Subject must match the manifest `Publisher` exactly - so it needs the Windows SDK plus a
> code-signing certificate. `build-msix.ps1` handles both, including a `-SelfSign` mode for
> local testing.

## Run it

**From a release build**

```powershell
# unzip FloatIsland-win-x64.zip, then
.\FloatIsland.exe
```

**From source**

```powershell
git clone https://github.com/morganaji17-gif/FloatIsland.git
cd FloatIsland
dotnet build -c Release -p:Platform=x64
.\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\FloatIsland.exe
```

> If a behaviour-based antivirus blocks the freshly built exe, run the same assembly
> through the runtime instead: `dotnet .\FloatIsland.dll` (see troubleshooting above).

**Install as an app from source (Start Menu / Desktop shortcut)**

```powershell
# the native installer, built from your own tree (app + setup in one go)
powershell -ExecutionPolicy Bypass -File .\installer\build.ps1
.\dist\FloatIsland.Setup.exe

# or, simpler: publish + create shortcuts, no registry entry
powershell -ExecutionPolicy Bypass -File .\install.ps1
# options: -Startup  (also add a Startup shortcut)
#          -Dest "D:\Apps\FloatIsland"
```

## Tray icon and updates

The island hides itself whenever Spotify is not playing, so the tray icon is the app's home.

| Left-click | Right-click |
|---|---|
| brings the island back for a few seconds | opens the menu below |

| Tray row | What it does |
|---|---|
| Show island | same as left-click |
| Music / Lyrics / Settings | opens that surface, even with nothing playing |
| Launch at startup | toggles the `HKCU\...\Run` entry (the same one the installer writes) |
| Peek on startup | toggles the ~4.5 s launch peek (`peekOnStartup`); off means a fully silent start |
| Check for updates | asks GitHub for the latest release; the row becomes *Update to vX* when there is one |
| Update to vX | downloads `FloatIsland.Setup.exe` with an in-island progress surface and tray tooltip, verifies its SHA-256 against the release's `SHA256SUMS.txt`, then hands over to it - the app closes so the installer can replace it |
| Skip vX | remembers the offered version so background checks stay quiet until a newer release appears or you run **Check for updates** again |
| Open logs | opens `%APPDATA%\FloatIsland\Logs` in Explorer |
| Copy diagnostics | copies version, OS, settings and the active SMTC session snapshot to the clipboard and confirms with a balloon |
| About Float Island vX | balloon with the running version |
| Quit | exits |

The tray labels, balloon text and menu rows follow the **Language** setting (System / English /
Indonesian); the dispatch keys stay canonical English.

A few seconds after launch the app checks for a new release by itself. If one exists it says so
in a tray balloon; nothing is downloaded until you ask. An offline or rate-limited check is not
an error - you just get no balloon. Downloads are checked against the release's
`SHA256SUMS.txt` before anything starts: a checksum mismatch or a missing entry deletes the
file and refuses to run it.

## Interaction

| State | Surface | Size | How to reach it | What you get |
|-------|---------|------|-----------------|--------------|
| Collapsed | LINE | 136-640 x 36 | paused **or** playing | cover + one line: the current lyric, or `title - artist` when there is none. A long lyric widens the pill (up to 640 of the 720 DIP surface) instead of being cut off; EQ bars and a bottom-edge progress line |
| Expanded | MUSIC | 432 x 176 | click the island | cover, title, artist, current lyric, seek, prev / play / next, lyric toggle, mascot |
| Expanded | LYRICS | 576 x 176 | click the lyric toggle | two columns: cover/title/seek/controls left, divider, scrolling lyrics right |
| Menu | MENU | 316 x 198-232 | right-click the island, or the tray icon | Music / Lyrics / Lyrics sync / Output: `<device>` / Launch at startup / Hide when stopped / Hide when fullscreen / Media hotkeys / Settings / Collapse / Exit |
| Settings | SETTINGS | 316 x 404-532 | the **Settings** menu row | scale + opacity sliders, an accent swatch strip, Language / Player source / Position rows, visualizer style, lyrics source, monitor stepper, Back |
| Volume | VOLUME | 236 x 44 | scroll over the island or change the system volume | click the speaker to mute/unmute, click or drag the level track; auto-dismisses after 1.6 s |
| Update | UPDATE | 300 x 72 | install an available release | release label, percentage and progress bar (indeterminate when the size is unknown) for the duration of the download |
| Sync | SYNC | 300 x 44 | Shift+scroll over the island | transient lyric-timing OSD showing the resulting offset (auto-dismisses after 1.6 s) |

- The expanded panel collapses again ~1.5 s after the pointer leaves. The menu, the
  Settings surface, the Volume surface and the Update surface stay put while in use.
- The island is hidden while playback is not running, and fades out rather than
  disappearing instantly. It peeks for ~4.5 s on launch so you can see it exists - turn
  **Peek on startup** off in the tray for silence.
- With **Player source: Any player**, the collapsed pill follows the playing SMTC session;
  with nothing playing it shows *Waiting for a player* / *No media player - Retry* and its
  click launches Spotify or retries discovery instead of opening an empty player.
- Settings **Position** anchors the island Center / Left / Right on the work area and shifts
  it in 20 DIP steps (-/+ chips, clamped to ±400 DIP).
- Settings **Language** cycles System → English → Indonesian; System follows the Windows
  display language.
- Only the island body is clickable: the rest of the overlay surface is click-through, so
  it never swallows clicks meant for the desktop underneath.
- The overlay window is 720 x 240 DIP, and it grows downward for surfaces taller than that:
  the Settings body is 404 DIP, and 532 with the lyrics-source list open, so the monitor
  stepper and **Back** row stay inside the window instead of being clipped off the bottom.
  The grown area carries alpha 0, so it is still click-through.
- Scrolling the mouse wheel over the island changes master volume by 4% per notch and peeks
  the Volume surface. Hold **Shift** while scrolling to nudge the active track's lyric
  timing by ±100 ms per notch (clamped ±5 s) with the Sync OSD.
- Fullscreen hiding is per monitor: a fullscreen window on another display does not hide the
  island on this one.
- The menu switches are the settings themselves - click a row to toggle it in place. The
  sliders on the Settings surface are drag-to-set.
- Launching the app while it is already running asks the existing island to show.

## Lyrics

Providers live behind `ILyricsProvider` (`Services/LyricsService.cs`); **Auto** tries local
files, the Spicy Lyrics API, LyricsPlus (Apple Music / Musixmatch syllable sync), the
exact-word AMLL TTML database, then LRCLIB. The Settings lyrics-source picker also has an
explicit **Spicy** option and **TTML** option if you want to test or prefer that catalog.

- **`SpicyLyricsProvider`** / **`LyricsPlusProvider`** - public community endpoints with
  exact-tier Spotify matching; syllable and word timings and source attribution are preserved.
- **`LrclibProvider`** - `https://lrclib.net` search, duration/artist-aware best match,
  `instrumental` flag honouring, LRC parsing (multi-timestamp lines, cs/ms/tenths).
- **`AmllTtmlProvider`** - matches a Spotify ID first when available, otherwise searches the
  community AMLL TTML database by song title + artist; caches the catalogs for a week, then
  fetches the matching word-timed sheet (raw sheets are cached under
  `%APPDATA%\FloatIsland\cache\ttml`, pruned to the newest 500 files). TTML word starts,
  ends and line ends are exact source timestamps; translations, romanisation and backing
  vocals are excluded from the lead sweep.
- **`LocalLrcProvider`** - scans a folder for `.ttml`, `.lrc` (synced) and `.txt` (plain) files,
  matching `Artist`/`Title` in the filename; the folder listing is cached for 60 s. A matching
  TTML wins over LRC because it has exact word timing.

Completed lookups are cached in memory for 24 hours and clean misses for 10 minutes; a
provider transport failure is not cached and is retried on the next request.

Fallbacks are explicit and never fake: *Loading lyrics...*, *Instrumental track*,
*No lyrics found for this track*, *Lyrics (not synchronized)*.

### How the page animates

The motion language is ported from **Spicy Lyrics**, the Spicetify extension whose
renderer has been reverse-engineered in the open. The pieces that carry the look:

- **A soft-edged karaoke sweep, word by word.** Every word ends its sung run on a gradient
  band, not a vertical cut, so the light travels along the line - and it travels *per word*,
  not per line. The AMLL TTML database supplies real word starts **and ends** where it has a
  sheet; enhanced LRC (`[00:12.00]<00:12.00>Hello <00:12.60>world`) supplies real starts;
  plain LRC gets a character-weighted estimate, whose error the docs name.
- **A bloom that peaks mid-word.** The word in flight lifts `1.5*sin(pi*p)` px and blooms at
  `sigma = 0.16*size`; the whole row's glow follows `sin(pi*p)` too - zero at the line start,
  maximum halfway, zero at the end - so it never sits lit after the line is over.
- **A line window, not a line gap.** TTML gives the real line end; LRC gives a line's start
  and nothing else, so the end is estimated (`420 ms + 110 ms per character`, clamped to the
  gap). Either way, the sweep no longer crawls across a 30-second break.
- **Breathing dots through an interlude.** When the active line is done and the next one is
  more than 3 s away, the slot that will hold it shows three dots instead.
- **State, not contrast.** The unsung tail sits at ~0.55 while the sung run reaches full;
  rows *above* the active line (already sung) sit slightly darker than the ones below, so
  the page leans forward toward what is coming.
- **A light depth of field.** Rows further from the active line soften by a fraction of a
  pixel per step, deliberately gentler than the reference so the type stays readable at
  17.5 px.

All of it runs off the same clock as the rest of the app and is bypassed when
`EnableAnimations` is off or Windows' "Show animations" setting is disabled. The full mapping
- every constant, what was adopted, what was adapted and why - is in
[`docs/LYRICS.md`](docs/LYRICS.md).

### Nudging the timing

The lyric clock is anchored to Spotify's media timeline. Windows only refreshes those
timeline properties every few seconds (measured: ~4.5 s against Spotify), so the raw
position reads up to ~3 s behind the audio; Float Island reconstructs the live position
from `LastUpdatedTime` and re-anchors about once a second while playing, so the sweep
follows the voice rather than jumping in steps.

If a track's lyrics are still a touch out - community LRC timings vary - the menu row
**Lyrics sync** nudges the active track: click **-** to show lines earlier, **+** later, or
the middle of the row to clear the track's nudge. When no track is published the same row
edits the global `lyricsOffsetMs`. Per-track nudges live in `lyricsOffsets` (keyed by the
track's stable key) and are added to the global offset; the effective value drives both the
karaoke sweep and the scrolling page. Steps are 0.1 s, clamped to ±5 s.

Before that, the sheet itself is checked. LRCLIB is community data and carries rows whose
declared run time matches the studio cut while their timestamps belong to a different edit -
the official video, an extended mix - so the first line lands on the voice and every line
after it drifts. Candidates are ranked on run time *and* on where the sheet's own last
timestamp falls; a sheet that runs well past the track loses to one that fits, and if no
correctly timed sheet exists at all the timestamps are stretched onto the real run time
(logged as `LRCLIB: only sheet available ... stretched by`). That is what fixes "in sync at
the start, sliding off later".

Switching track updates the island immediately: the change arrives on the session's
*media properties* event (a new `MediaPropertiesChanged` subscription), not on the next
playback event, and a second read ~0.6 s later catches the moment right after a skip where
Spotify can still hand out the previous track's metadata.

## Hotkeys

Four global hotkeys are registered while the Skia renderer runs (media hotkeys toggle with the
**Media hotkeys** menu row, or `mediaHotkeys` in settings):

| Keys | Action |
|---|---|
| `Ctrl+Alt+Space` | play / pause |
| `Ctrl+Alt+Left` | previous track |
| `Ctrl+Alt+Right` | next track |
| `Ctrl+Alt+I` | show / hide the island manually |

The Settings **Hotkeys** row switches the modifier pair between `Ctrl+Alt` (default) and
`Ctrl+Shift` (`hotkeyModifier`), so e.g. `Ctrl+Shift+Space` / `Left` / `Right` / `I` when a
game or another app claims `Ctrl+Alt`. The media keys drive the active SMTC session and
flash the pill for 2.5 s so a keypress always gives feedback, even while paused. They are
plain `RegisterHotKey` combos, not the hardware media keys - those stay with the player
itself. If a combo cannot be registered, a balloon names the failed combination instead of
failing silently.

## Fullscreen

While a fullscreen app is in the foreground (a game, a fullscreen video), the island hides
itself and comes back when you leave. Toggle it from the menu row **Hide when fullscreen** (or `hideWhenFullscreen` in settings) - turn it off and the island stays up over fullscreen apps. It
compares the foreground window against the whole monitor rect, so a merely maximised
window (taskbar still visible) does not count.

## Rendering

Float Island is a single Skia renderer over a Win32 layered window. It draws each frame to a
bitmap and hands it to `UpdateLayeredWindow`, so the compositor does the alpha blending -
lighter and smoother than a WPF `AllowsTransparency` window, which is composited in software.

- The window is a fixed surface; the body morphs inside it, so nothing resizes per frame.
- The tray icon, menu, quick settings and the full settings surface all live in the overlay.
  There is no separate settings dialog and no WPF dependency in the build.

## Architecture

```
FloatIsland/
  Program.cs                   entry point, single-instance mutex, diagnostic switches
  Overlay/
    OverlayWindow.cs           Win32 layered window, tray, hotkeys, drag/capture
    IslandRenderer.cs          Skia renderer for every surface (incl. settings)
    SkiaMode.cs                island state machine, input, SMTC, lyrics, audio
    IslandTiming.cs            pure offset/clock/slider maths (covered by --selftest)
  Models/                      TrackInfo, AudioLevels, AppSettings
  Services/
    SMTCManager.cs             SMTC detection (Spotify / any player) & transport (retry/backoff)
    Strings.cs                 English/Indonesian display labels (canonical keys stay English)
    SupportReport.cs           diagnostics text (version, OS, settings, active session)
    ClipboardText.cs           Win32 clipboard set (UTF-16, GlobalAlloc)
    SpotifyLocator.cs          detect / launch Spotify Desktop
    ProcessLoopbackCapture.cs  per-process WASAPI loopback + FFT
    LyricsService.cs           provider abstraction + LRCLIB + local LRC
    LyricsCache.cs             in-memory 24h hit / 10min miss LRU cache
    SpicyLyricsProvider.cs     Spicy Lyrics API (official, keyless fallback)
    LyricsPlusProvider.cs      LyricsPlus syllable-synced karaoke
    AmllTtmlProvider.cs        AMLL TTML database + cached sheets
    AudioOutput.cs             Core Audio volume + output-device switching
    SettingsManager.cs / StartupManager.cs / Log.cs
    UpdateService.cs           GitHub Releases check + SHA-256-verified installer hand-over
    SelfTest.cs                --selftest assertions
    IconMaker.cs               --make-icon (draws Assets/app.ico with Skia)
    Diagnostics.cs             --smtc-probe / --art-probe / --lyrics-probe ...
  Assets/Fonts/                Plus Jakarta Sans (SIL OFL 1.1)
  Assets/app.ico               application icon (generated by --make-icon)
  installer/                   FloatIsland.Setup.csproj + Setup.cs + Program.cs (the installer)
    build.ps1                  publish app -> embed payload -> dist\FloatIsland.Setup.exe
    msix/                      AppxManifest.xml + build-msix.ps1 (needs the Windows SDK)
  packaging/                   Scoop + winget manifests
  tools/make-demo.ps1          builds docs/demo.png from the render samples
  tools/make-banner.ps1        builds docs/banner.png for the README
  tools/sign.ps1               Authenticode-signs the binaries (dev / PFX / thumbprint)
  docs/                        screenshots and banner used by this README
  docs/LYRICS.md               how the lyrics engine works (Spicy Lyrics as the reference)
  install.ps1                  publish + create shortcuts (from source)
  Shortcuts.ps1                create shortcuts next to a release build
  app.manifest                 per-monitor-v2 DPI, Windows 11
```

### Island state (Skia path)

`SkiaMode` owns a small state machine over the surfaces above. Geometry is animated
with a spring (stiffness 240, damping 25) at ~60 Hz; the window is a fixed size and
the body morphs inside it, so nothing resizes per frame. Input is hit-tested against
the rectangles the renderer reports while drawing, and the window follows the monitor
the pointer is on.

## Settings

Everything is editable inside the island (the **Settings** menu row); the same values live
in `%APPDATA%\FloatIsland\settings.json`.

| Setting | Default | Notes |
|---|---|---|
| `hideWhenMusicStops` | true | menu: *Hide when stopped* |
| `enableAnimations` | true | also requires Windows' "Show animations" setting |
| `verticalOffset` | 0 | hang the island N DIP below the top edge, 0-200 (JSON only) |
| `visualizerEnabled` | true | drive EQ bars from loopback capture; false skips capture and hides the bars (JSON only) |
| `lyricsSource` | Auto | Auto / Lrclib / Local / None / TTML / Spicy |
| `lyricsFolder` | - | folder scanned for local lyrics |
| `lyricsOffsetMs` | 0 | global lyric timing nudge in ms (+ = later) |
| `lyricsOffsets` | `{}` | per-track nudges in ms keyed by track key; effective = `lyricsOffsetMs` + entry (±5 s, max 200 entries) |
| `mediaHotkeys` | true | Ctrl+Alt+Space / Left / Right / I |
| `hotkeyModifier` | CtrlAlt | CtrlAlt / CtrlShift modifier pair for the media and show/hide hotkeys |
| `uiLanguage` | System | System / English / Indonesian; System follows the Windows display language |
| `mediaSource` | Spotify | Spotify / AnyPlayer (any SMTC session, playing one preferred, Spotify wins ties) |
| `islandAnchor` | Center | Center / Left / Right anchor on the monitor work area |
| `horizontalOffset` | 0 | shift in DIP from the anchor, clamped to ±400 |
| `peekOnStartup` | true | ~4.5 s launch peek; false starts hidden until playback |
| `hideWhenFullscreen` | true | menu: *Hide when fullscreen* |
| `uiScale` | 1.0 | overall size, 0.80-1.40 (type scales with it) |
| `opacity` | 1.0 | whole-island opacity, 0.40-1.00 |
| `accent` | Album | Album / Green / Blue / Pink / Amber / Mono |
| `monitorIndex` | -1 | -1 follows the pointer, else a 0-based monitor |

`launchOnStartup` is not in the file: the menu's *Launch at startup* row writes HKCU
`...\Run` directly, so the registry is the single source of truth for it. The old inert
`startMinimized`, `showWhenMusicStarts`, `collapseWhenIdle` and `horizontalAlign` keys are
no longer read or written.

## Diagnostics

The executable has inert diagnostic modes (nothing runs unless invoked):

```powershell
FloatIsland.exe --selftest                    # pure-logic assertions; exits non-zero on failure
FloatIsland.exe --skia-shot                   # render every surface to PNG in .\shots\ and log its geometry
FloatIsland.exe --skia-bench [frames]         # per-frame render cost for collapsed / player / lyrics
FloatIsland.exe --skia-demo [seconds]         # show a live sample player (no Spotify needed)
FloatIsland.exe --smtc-probe [seconds]        # list SMTC sessions + Spotify metadata
FloatIsland.exe --smtc-cmd play|pause|next|prev|seek
FloatIsland.exe --selftest-capture spotify|<pid> [s]
FloatIsland.exe --art-probe [rounds] [gapSeconds]
FloatIsland.exe --lyrics-probe [local]
```

`--selftest` and `--skia-shot` are what CI runs.

Other developer utilities:

```powershell
FloatIsland.exe --make-icon                     # redraw Assets/app.ico from the Skia artwork
powershell -File .\tools\make-demo.ps1          # compose docs/demo.png + tight crops
powershell -File .\tools\make-banner.ps1        # compose docs/banner.png
powershell -File .\tools\sign.ps1 -SelfSigned   # Authenticode-sign the build (dev cert)
```

## Packaging

Manifests for package managers live in [`packaging/`](packaging) (Scoop + winget
templates - fill in the zip SHA256). For a manual release, tag `vX.Y.Z` and the release
workflow attaches the zips.

## Performance

Measured on a Ryzen 7 7435HS (16 threads), .NET 10 Release x64, 125 % scaling.

**Renderer**

| State | CPU | Notes |
|---|---|---|
| Hidden (paused / stopped) | **~0 %** of one core | the render timer drops to a 5 Hz poll and no frame is blitted |
| Visible, playing | **~2-7 % of one core** (≈0.2-0.5 % of the whole CPU) | 60 fps; the collapsed pill is ~2 %, the lyrics page ~7 % |
| Per frame, measured | 0.35 ms collapsed, 0.77 ms player, 1.20 ms lyrics (word paint) | `--skia-bench`; TTML fetch is async, off-frame |

Working set ~77-110 MB, private ~20-40 MB, 15-30 threads. The surface is a single
900x300 bitmap pushed with `UpdateLayeredWindow` (≈1.1 MB per frame at 60 fps); it grows
with `uiScale`.

The renderer caches its paints, gradient shaders and glows; creating them per frame cost
about 2x more. `--skia-bench [frames]` reports the numbers above on your machine. The
active-line karaoke sweep is the one part that must build fresh shaders each frame - a
sweep gradient that follows the playhead and a blurred bloom whose radius rides the line -
and it costs ~0.15 ms on the lyrics page. Word-by-word mode adds ~0.13 ms on top (a paint,
a gradient and a clip per word, ~7 words a line); together they are why that page is the
most expensive.

Disk: the framework-dependent zip is ~11 MB, the self-contained one ~46 MB
(`FloatIsland.Setup.exe`, which carries the same self-contained build, is ~86 MB). The .NET
runtime dominates once it is unpacked.

## Known limitations

1. Process loopback requires Windows 10 build 20348+; if it is unavailable the reason
   is logged and the visualizer stays static - capture is never silently widened to
   system-wide loopback.
2. Spotify Free sometimes omits album art from SMTC.
3. Spotify must permit third-party SMTC access (Spotify -> Settings -> Connected Apps).
4. Spotify Web Player is not detected (by design).
5. LRCLIB coverage is community-maintained; instrumentals and obscure tracks may have
   no lyrics.
6. Everything is editable from the island itself (menu rows plus the Settings surface:
   size, opacity, accent, monitor). Some rarely-used knobs live only in `settings.json`.

## Disclaimer

Not affiliated with, endorsed by, or connected to Apple, Spotify or any phone maker.
"Dynamic Island" is a trademark of Apple and is used here descriptively. Spotify is a
trademark of Spotify AB. The app talks to Spotify only through the Windows media
transport controls that Spotify itself exposes, and to LRCLIB for lyrics.

## License

MIT - see [LICENSE](LICENSE). Third-party components are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
