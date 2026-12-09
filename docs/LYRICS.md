# Lyrics engine — Spicy Lyrics as the reference

This is the technical blueprint behind Float Island's lyrics page and collapsed lyric pill.
Both render surfaces share the same active-line timing, word sweep and bloom path; the pill uses
its compact semibold type size. The reference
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
| **data** | TTML / community syncs, seconds → ms (`×1000` once, at build) | LRC from LRCLIB / local `.lrc`, already ms; enhanced LRC carries inline word tags |
| **model** | track → lines → words → syllables, each with start + end | track → lines → words; line end *estimated* (§4.3), word timing exact only when the sheet has it |
| **state** | `Active` / `Sung` / `NotSung` per unit, recomputed from the clock | derived per frame: `d = i - LyricIndex`, and `p` per word |
| **render** | per-word DOM spans + gradients + shadows, line-level glow | per-word Skia text runs: clipped sweep + gradient + blurred bloom |
| **transport** | a spotify-lyrics-style low-pass clock, jitter-gated | `LivePosition()` extrapolated from SMTC + nudge |

The remaining structural gap is **stage 2**: a line's *end* is not in the file,
and word timing is only there in the enhanced form - so both are estimated where
they are missing, with the estimate named as such (§6). Everything else ports
directly.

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

## 4. What has shipped

### 4.1 Increment 1 — the line's motion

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
lit-versus-tail pixel count for the lyric column (`[shot] lyrics sweep pixels`),
so a regression in the sweep shows up as a number, not a vibe.

### 4.2 Increment 2 — word by word

The line is now laid out as words, each with its own span across the line's
window (`LyricWordSpan`, `From`/`To` in 0..1):

- **Spans.** Enhanced LRC (`[00:12.00]<00:12.00>Hello <00:12.60>world`) gives
  real word starts and is parsed by `ParseWords`. Without them
  (`EstimateWords`) each word gets a share of the window weighted by its length
  plus a constant for the breath after it - a word's width is the only signal a
  plain LRC sheet carries.
- **Per-word sweep.** Every word repeats the increment-1 treatment at its own
  scale: unsung base, sung run clipped to that word's progress, soft band
  `clamp(0.35w, 0.35size, 1.6size)` on the leading edge.
- **The word in flight pops.** A lift of `1.5 * sin(pi*p) * scale` px and a
  bloom at `sigma = 0.16 * size`, `alpha = 40% * sin(pi*p)` - Spicy's word
  springs (0.88/0.64 scale, 1.45/0.40 offset, 1.18/0.56 glow) collapsed into a
  single peak per word, because we have no per-word spring state to keep.
- **Word-boundary truncation.** A line that does not fit now ends on a whole
  word plus an ellipsis, instead of being cut mid-glyph.

### 4.3 Increment 3 — the line window and the interlude

The single most important data fix, because it is what makes any of the above
correct on a real song: **LRC gives a line's start and nothing else.**

`WritableEnd` estimates where the line's last word stops sounding -
`420 ms + 110 ms per character`, or the last inline word timestamp plus 520 ms
- and clamps it inside the gap to the next line. The sweep is measured over
that window, so a 30-second break no longer means a line that crawls for
30 seconds. What is left of the gap is an interlude: when the line is done and
the next one is more than **3 s** away (Spicy's floor), the slot that will hold
the next line shows three breathing dots instead (`InterludeDots`).

Verify: `--selftest` asserts the parser, the span maths, the character
weighting and all three window clamps; `--skia-shot` renders the same frame with
word spans and as a single line span and logs both lit-pixel counts, which must
differ - that is the check that the word path is actually the one drawing.

### 4.4 Cost

| surface | before | now |
|---|---|---|
| collapsed | 0.33 ms | 0.35 ms |
| player | 0.74 ms | 0.77 ms |
| lyrics | 0.87 ms | **1.20 ms** |

At 60 fps the lyrics page is ~7 % of one core. Word mode costs about 0.13 ms
over the single line sweep: ~7 words, each with a paint, a gradient shader and
a clip. `--skia-bench` times the word path, not the fallback.

---

## 5. Roadmap

| phase | what | why it is worth it |
|---|---|---|
| **1** | **Clock discipline.** Add Spicy's low-pass (`500 ms` resync threshold, `300 ms` time constant) around `LivePosition()`. | Our clock already only re-stamps on SMTC events, but SMTC *can* report a stale position after a seek. A low-pass kills the resulting one-frame snap. |
| **2** | **Syllable motion.** Hold the last syllable of a word a beat longer than its length suggests, and ease the word span so long words are not filled linearly. | Removes the one thing the estimate obviously gets wrong: a held note at the end of a word. |
| **3** | **TTML matched catalog.** Wired in 2.2.11: AMLL index lookup, a one-week local cache and matching-sheet fetch. Lookup is Spotify-ID-first when an ID is on the wire (2.2.12); the namespace-reset paragraph bug that dropped every real sheet is fixed there too. | Word starts, word ends and line ends are real; held notes stay held. |

---

## 6. The honest gap: LRC has no word timing

LRC has a line start, and enhanced LRC optionally adds a word start. Neither
format states the word's own end or the line's end. TTML does: each lyric
`<p>` carries its line `begin`/`end`, and each timed `<span>` carries the word's
`begin`/`end`. The live tiers are now:

1. **TTML** — `AmllTtmlProvider` resolves a track against the AMLL community
   database, caches the ~1.7 MB metadata index and a Spotify-ID index locally
   for a week, then fetches one matching sheet. Lookup is ID-first when a
   canonical `spotify:track:` URI is available (from the SMTC source identifier,
   or a media title/subtitle that carries the link), and falls back to
   conservative title + artist matching. `TtmlParser` matches lyric `<p>`
   paragraphs by local name, because AMLL resets the default TTML namespace with
   `<div xmlns="">` around the body; it uses the timed spans and their stated
   ends, so elapsed time is frozen at the end of a held word, not guessed from
   the next word's start. The actual line end also ends the sweep and gives the
   interlude the remainder. Local `.ttml` files beat `.lrc` for a matching track.
2. **Enhanced LRC** — `[00:12.00]<00:12.00>Hello <00:12.60>world`. Exact word
   starts; word ends are the next start, and the line end is estimated.
3. **Plain LRC** — character-weighted word starts across the estimated line
   window (§4.2). This is the approximation; it is no longer mistaken for a
   timed fact.

The renderer still consumes the same compact span contract. The source now
provides actual word and line end times when TTML has them:

```csharp
public sealed record LrcWord(string Text, TimeSpan Time, TimeSpan? End = null);
public sealed record LrcLine(TimeSpan Time, string Text,
                             IReadOnlyList<LrcWord>? Words = null,
                             TimeSpan? End = null);
public readonly record struct LyricWordSpan(string Text, float From, float To);
```

The AMLL TTML database is CC0 for contributor-authored material; the repository
notes that third-party source material follows its respective source terms. The
app fetches only a matching sheet and does not bundle the database.

---

## 7. Spicy Lyrics Analytical Spring Upgrade (Current)

- **Analytical Spring Physics (`Overlay/SpicySpring.cs`).** Ported Fraktality's MIT-licensed
  closed-form damped harmonic oscillator (`SpicySpring`) used by Spicy Lyrics (`Spring.ts`),
  eliminating explicit-Euler frame-rate dependence across 60/120/240 Hz displays.
- **Per-Word Spring Triplets.** Each word on the active line now runs its own analytical
  springs for **Scale** (`0.88 Hz / 0.64`), **Y-Offset** (`1.45 Hz / 0.52`), and **Glow**
  (`1.18 Hz / 0.56`) driven by Spicy Lyrics' target envelopes (`SpicyCurves`), with automatic
  emphasis boost on held notes (≥ 650 ms).
- **Full-Pass Soft Gradient Sweep.** The soft leading-edge gradient glides from `-band` to
  `w + band` across each word so letters start dim, illuminate smoothly across the gradient
  feather, and finish at 100% brightness (no dimmed tail).
- **Soft Viewport Fade & Dynamic Backdrop.** The lyrics viewport uses a vertical `DstIn` alpha
  fade mask at top and bottom edges, paired with a softly blurred ambient album-art glass
  backdrop and analytical spring scrolling (`1.65 Hz / 0.88`).

---

## See also

- `Overlay/IslandRenderer.cs` — `KaraokeLine`, `LineGlowAt`, the lyric page loop in `DrawExpanded`.
- `Overlay/SkiaMode.cs` — `KaraokeProgress`, `Step`, the `_lineGlow` spring.
- `Services/LyricsService.cs` — providers and LRC parsing.
- Upstream reference: `docs.tx24.dev/docs/spicy-lyrics.html` (reverse-engineered engine walkthrough).
