using System.Text;
using SkiaSharp;

namespace FloatIsland.Overlay;

/// <summary>
/// Multi-script font fallback for SkiaSharp. PlusJakartaSans covers Latin scripts, while
/// Japanese, Korean, Chinese, Arabic, Thai, Cyrillic, Greek, Devanagari, and Emoji require
/// system fallback typefaces resolved via <see cref="SKFontManager.Default"/>.
/// Runs are cached per (style, codepoint) so pure Latin text hits an O(n) zero-allocation fast path,
/// and mixed/non-Latin text preserves exact karaoke gradient shaders and glow filters across runs.
/// </summary>
internal sealed class TextFallback : IDisposable
{
    private readonly Dictionary<(int weight, int codepoint), SKTypeface?> _cache = new();
    private readonly List<SKTypeface> _owned = new();
    private readonly object _gate = new();

    public readonly record struct Run(string Text, SKTypeface Typeface);

    /// <summary>Fast check: returns true when every character in <paramref name="text"/> is
    /// covered by <paramref name="primary"/> (so no fallback run splitting is needed).</summary>
    public static bool PrimaryCoversAll(SKTypeface primary, string text)
    {
        if (string.IsNullOrEmpty(text)) return true;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch < 0x80) continue; // ASCII is always covered by PlusJakartaSans
            if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                int cp = char.ConvertToUtf32(ch, text[i + 1]);
                if (primary.GetGlyph(cp) == 0) return false;
                i++;
            }
            else
            {
                if (primary.GetGlyph(ch) == 0) return false;
            }
        }
        return true;
    }

    public SKTypeface ResolveForCodepoint(SKTypeface primary, int codepoint)
    {
        if (codepoint < 0x80 || primary.GetGlyph(codepoint) != 0)
            return primary;

        int weight = primary.FontWeight;
        var key = (weight, codepoint);
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached))
                return cached ?? primary;

            var style = new SKFontStyle(weight, primary.FontWidth, primary.FontSlant);
            SKTypeface? matched = null;
            try
            {
                matched = SKFontManager.Default.MatchCharacter(null, style, null, codepoint);
                if (matched == null)
                    matched = SKFontManager.Default.MatchCharacter(codepoint);
            }
            catch
            {
                matched = null;
            }

            if (matched != null)
            {
                // Avoid retaining duplicate native handles when MatchCharacter returns a typeface
                // we already own, or keep it tracked for disposal.
                _owned.Add(matched);
            }
            _cache[key] = matched;
            return matched ?? primary;
        }
    }

    /// <summary>Splits <paramref name="text"/> into contiguous runs sharing the same typeface.</summary>
    public List<Run> SplitRuns(SKTypeface primary, string text)
    {
        var runs = new List<Run>();
        if (string.IsNullOrEmpty(text)) return runs;

        if (PrimaryCoversAll(primary, text))
        {
            runs.Add(new Run(text, primary));
            return runs;
        }

        SKTypeface? currentTf = null;
        var sb = new StringBuilder(text.Length);

        for (int i = 0; i < text.Length; i++)
        {
            int cp;
            int charCount = 1;
            char ch = text[i];
            if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                cp = char.ConvertToUtf32(ch, text[i + 1]);
                charCount = 2;
            }
            else
            {
                cp = ch;
            }

            // Keep neutral whitespace/punctuation with the current fallback run when possible
            // so CJK/Arabic/Thai spacing and kerning stay natural.
            SKTypeface tf;
            if (currentTf != null && char.IsWhiteSpace(ch) && currentTf.GetGlyph(cp) != 0)
                tf = currentTf;
            else
                tf = ResolveForCodepoint(primary, cp);

            if (currentTf != null && !ReferenceEquals(tf, currentTf) && sb.Length > 0)
            {
                runs.Add(new Run(sb.ToString(), currentTf));
                sb.Clear();
            }

            currentTf = tf;
            sb.Append(text, i, charCount);
            if (charCount == 2) i++;
        }

        if (sb.Length > 0 && currentTf != null)
            runs.Add(new Run(sb.ToString(), currentTf));

        return runs;
    }

    /// <summary>Measures <paramref name="text"/> width accurately across all fallback typefaces.</summary>
    public float MeasureText(SKPaint paint, string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        var primary = paint.Typeface ?? SKTypeface.Default;
        if (PrimaryCoversAll(primary, text))
            return paint.MeasureText(text);

        float total = 0f;
        var runs = SplitRuns(primary, text);
        var savedTf = paint.Typeface;
        try
        {
            foreach (var run in runs)
            {
                paint.Typeface = run.Typeface;
                total += paint.MeasureText(run.Text);
            }
        }
        finally
        {
            paint.Typeface = savedTf;
        }
        return total;
    }

    /// <summary>Draws <paramref name="text"/> across all fallback typefaces while preserving
    /// the caller's exact <see cref="SKPaint"/> (including world-space karaoke gradient shaders
    /// and blur filters).</summary>
    public void DrawText(SKCanvas canvas, string? text, float x, float y, SKPaint paint)
    {
        if (string.IsNullOrEmpty(text)) return;
        var primary = paint.Typeface ?? SKTypeface.Default;
        if (PrimaryCoversAll(primary, text))
        {
            canvas.DrawText(text, x, y, paint);
            return;
        }

        var runs = SplitRuns(primary, text);
        var savedTf = paint.Typeface;
        float cx = x;
        try
        {
            foreach (var run in runs)
            {
                paint.Typeface = run.Typeface;
                canvas.DrawText(run.Text, cx, y, paint);
                cx += paint.MeasureText(run.Text);
            }
        }
        finally
        {
            paint.Typeface = savedTf;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var tf in _owned) tf.Dispose();
            _owned.Clear();
            _cache.Clear();
        }
    }
}
