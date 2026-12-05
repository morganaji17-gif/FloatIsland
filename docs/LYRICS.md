# Lyrics engine — Spicy Lyrics as the reference

This is the technical blueprint behind Float Island's lyrics page. The reference
("kiblat") is **Spicy Lyrics**, a Spicetify extension by Spikerko that renders
Apple-Music-style karaoke lyrics inside the Spotify desktop client
(`github.com/Spikerko/spicy-lyrics`, AGPL-3.0). Its renderer has been
reverse-engineered publicly, down to every spring constant — precise enough to
port the *motion language* without copying a line of its source.

We are porting the **motion language**, not the code. Every value below is a
number we chose after measuring theirs; where we diverge, the divergence is
listed with its reason.

---

## 1. The engine, in five stages

Spicy's renderer is a pipeline. Same shape is what Float Island needs, so the
map is worth holding in the head:

| stage | Spicy | Float Island |
|---|---|---|
| **data** | TTML / community syncs, seconds → ms (`×1000` once, at build) | LRC from LRCLIB / local `.lrc`, already ms |
| **model** | track → lines → words → syllables, each with start + end | track → lines with a start only (no per-word timing) |
| **state** | `Active` / `Sung` / `NotSung` per unit, recomputed from the clock | derived per frame: `d = i - LyricIndex` |
| **render** | per-word DOM spans + gradients + shadows, line-level glow | Skia: clipped sweep + gradient + blurred bloom |
| **transport** | a spotify-lyrics-style low-pass clock, jitter-gated | `LivePosition()` extrapolated from SMTC + nudge |

The one structural gap is **stage 2**: LRC carries a line start and nothing
else, so word-level motion is out of reach until a word-timed format lands
(see §6). Everything else ports directly.

---

## 2. Spicy's constants (measured, not invented)

All times ms. Springs are `(frequency Hz, damping)` in Spicy's own notation.

| what | value | note |
|---|---|---|
| word scale spring | `0.88 Hz / 0.64` | the "pop" on each word |
| word y-offset spring | `1.45 Hz / 0.40` | words lift as they are sung |
| word glow spring | `1.18 Hz / 0.56` | bloom on the current word |
| **line glow curve** | spline `(0,0) (0.5,1) (1,0)` | zero at line start, **peak at the midpoint**, zero at line end |
| line glow spring | `1.00 Hz / 0.50` | drives the line-level bloom |
| line glow emission | `shadowBlur = 4 + 8g` px, `shadowAlpha = g × 50%` | `g` = line glow 0..1 |
| line-synced gradient | 180°, sung α `0.85`, unsung α `0.35` | gradient fills the sung run |
| word gradient | 90°, α `0.85` / `0.5`, **20% soft band** | the soft leading edge on each word |
| state alpha | `Active 1.0`, `NotSung 0.51`, `Sung 0.497` | sung rows sit *just* under unsung |
| depth of field | `B = 1.25`, `max = B×5 + B×0.465 ≈ 6.715` | blur on non-active rows |
| clock low-pass | `JITTER_RESYNC_THRESHOLD = 500 ms`, `JITTER_TIME_CONSTANT = 300 ms` | re-lock only on real drift |
| interlude | min gap 3 s (5 s for the "minimal" dot), dot pad `−550 ms` | the three-dot breathing gap |

Two of those carry the whole look:

- **The line glow peaks at the midpoint.** `sin(πp)` is an exact match for
  the spline above: `0` at `p=0`, `1` at `p=0.5`, `0` at `p=1`. One call,
  no easing table.
- **Sung vs NotSung differs by ~0.013.** It is not a bright/dark contrast.
  The page reads as *depth*, and the active row is the only bright thing.
  That is why the effect looks expensive and costs nothing.

---

## 3. What Float Island already had

- Line-synced LRC: `Lines` + `Times` in `Overlay/SkiaMode.cs`, parsed by
  `Services/LyricsService.cs`.
- `KaraokeProgress()` — 0..1 through the active line, from `LivePosition()`
  (`SkiaMode.cs`). This is our `p`. It is already jitter-safe because the
  clock is only *re-stamped* on SMTC events.
- `KaraokeText()` — a hard-edged clipped reveal. Correct, but the edge is
  a vertical cut and there is no bloom.
- Symmetric row alpha by distance (`255 / 158 / 110 / 70`), a page reveal
  stagger (`LyricsReveal`), and a line fade (`LineFade`).

So the *data* is there. What was missing is the motion language: the soft
leading edge, the midpoint bloom, the sung/unsung asymmetry, and the depth
of field.

---

## 4. Increment 1 — what shipped

Delivered in `Overlay/IslandRenderer.cs` and `Overlay/SkiaMode.cs`, no new
dependencies, no timing change:

1. **Soft-band karaoke sweep.** The bright run ends on a gradient, not a
   cut. Band width = `clamp(w × 0.10, 0.5 × size, 2.6 × size)` px, mapping
   Spicy's 20%-of-a-word band onto a whole line.
2. **Midpoint line bloom.** `LineGlowAt(p) = sin(πp)`, close enough to the
   spline to be indistinguishable; emitted as a blurred text shadow at
   `sigma = (4 + 8g) / 2 × scale` px and `alpha = g × 50%` — Spicy's exact
   emission, converted from px blur to Skia sigma.
3. **State asymmetry.** Active `1.0`; the nearest rows `0.62`; then `0.43`,
   `0.27`. Rows *above* the active line (sung) multiply by `0.82`, so the
   page leans forward the way Spicy's `0.497 / 0.51` does.
4. **Depth of field.** Rows `|d| ≥ 2` get `sigma = 0.45 × (|d| − 1) × scale`
   px of blur. Deliberately gentler than Spicy's `6.7` max: at 17.5 px type
   in a 176 px body, that much blur eats legibility, and a lyric you cannot
   read is not a lyric.
5. **Springed glow state.** `_lineGlow` / `_lineGlowVel` stepped by the
   renderer's existing `Step()` (stiffness 240, damping 25 — ≈ Spicy's
   `1.00 Hz / 0.50` settle), target `1` only while the lyrics page is up,
   a line is active, and playback is running. Released to `0` otherwise, so
   the bloom cannot hang after pause or page exit.

Everything respects `Settings.Current.EnableAnimations`: `Step()` already
snaps when animations are off, so the reduced-motion path is free.

Verify: `--skia-shot` writes `shots/lyrics.png`; the render log prints the
lit-pixel count for the lyric column (`[shot] lyrics reveal pixels`), so a
regression in the sweep shows up as a number, not a vibe.

---

## 5. Roadmap

| phase | what | why it is worth it |
|---|---|---|
| **2** | **Interlude dots.** Detect a leading gap ≥ 3 s before a line and breathe three dots in the empty row (pad `−550 ms`). | LRC gives us line *starts*, so a gap before a line is exactly what an instrumental break looks like. High look-per-line-of-code. |
| **3** | **Word-level sweep.** Split a line on whitespace, distribute `p` across words weighted by character count, and give each word its own `sin(πp)` pop. | This is the single biggest visual jump — but it is a *guess* at word timing, so it ships behind a setting, labelled "estimated", on by default only for lines under ~40 chars. |
| **4** | **True word timing (TTML).** See §6. | Removes the estimate; unlocks syllable work. |
| **5** | **Clock discipline.** Add Spicy's low-pass (`500 ms` resync threshold, `300 ms` time constant) around `LivePosition()`. | Our clock already only re-stamps on SMTC events, but SMTC *can* report a stale position after a seek. A low-pass kills the resulting one-frame snap. |

---

## 6. The honest gap: LRC has no word timing

Spicy's word-by-word motion needs **TTML** (Apple's timed-text format), where
every `<span>` carries `begin`/`end` per word or syllable. LRC does not. We
cannot invent word timing that is not in the file — we can only estimate it.

Three ways to close it, in order of cost:

1. **Estimate** (phase 3) — even distribution across a line, weighted by
   character count. Wrong on held notes, right on the 80% case. Cheap.
2. **Derive from TTML when the provider has it** — LRCLIB serves LRC only.
   A second provider interface (`ILyricsProvider`, already in
   `Services/LyricsService.cs`) can return word spans; the renderer only
   needs `Times[i]` to become a list of `(word, start, end)`.
3. **Community sync** — heavier, and out of scope for the app.

The renderer's shape already accommodates (2): the sweep is driven by a
closure over `p`, so a per-word `p` array drops in without touching the
layout code.

---

## 7. What we deliberately did not copy

- **The DOM.** Spicy spans per word in the browser. We clip and gradient a
  single Skia text call. Cheaper, and it keeps the island's frame budget.
- **The clock low-pass (for now).** It is phase 5 — our clock is already
  event-stamped, so the low-pass is a *hardening* step, not a fix.
- **The full depth of field.** `6.7` px of blur reads as bokeh on a
  phone-sized Spotify pane; it reads as "out of focus" on a 176 px island.
  We cap at roughly a third of it.

---

## See also

- `Overlay/IslandRenderer.cs` — `KaraokeLine`, `LineGlowAt`, the lyric page loop in `DrawExpanded`.
- `Overlay/SkiaMode.cs` — `KaraokeProgress`, `Step`, the `_lineGlow` spring.
- `Services/LyricsService.cs` — providers and LRC parsing.
- Upstream reference: `docs.tx24.dev/docs/spicy-lyrics.html` (reverse-engineered engine walkthrough).
