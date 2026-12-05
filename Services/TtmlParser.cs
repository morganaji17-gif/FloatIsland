using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace FloatIsland.Services;

/// <summary>
/// Apple's TTML (timed text), as the AMLL community database publishes it: <c>&lt;p&gt;</c>
/// lines whose <c>&lt;span&gt;</c> children are words, each carrying its own <c>begin</c>
/// <b>and</b> <c>end</c>. That is the whole reason for wiring this format - LRC gives a line's
/// start and makes everything after it a guess, while a TTML sheet states the real word starts,
/// the real word ends (so a held note is a hold, not a linear fill) and the real line end.
///
/// Not every <c>&lt;span&gt;</c> is sung text: <c>x-translation</c> and <c>x-roman</c> hold a
/// translation/romanisation of the line, and <c>x-bg</c> wraps backing vocals that overlap the
/// lead. All three are skipped - the first two are not lyrics, and the third would interleave
/// two voices inside one line's sweep.
/// </summary>
internal static class TtmlParser
{
    private static readonly XNamespace Tt = "http://www.w3.org/ns/ttml";
    private static readonly XNamespace Ttm = "http://www.w3.org/ns/ttml#metadata";

    private static readonly HashSet<string> SkippedRoles =
        new(StringComparer.OrdinalIgnoreCase) { "x-translation", "x-roman", "x-bg" };

    internal static List<LrcLine> Parse(string? ttml)
    {
        var lines = new List<LrcLine>();
        if (string.IsNullOrWhiteSpace(ttml)) return lines;

        XDocument doc;
        try { doc = XDocument.Parse(ttml, LoadOptions.None); }
        catch (Exception ex) { Log.Debug($"TTML parse: {ex.Message}"); return lines; }

        foreach (var p in doc.Descendants(Tt + "p"))
        {
            var begin = TimeOf(p.Attribute("begin"));
            if (begin is not { } start) continue;
            var end = TimeOf(p.Attribute("end"));

            var words = new List<LrcWord>();
            if (HasTimedWord(p)) Collect(p, words);
            words.RemoveAll(w => w.Text.Trim().Length == 0);

            string text = words.Count > 0 ? string.Concat(words.Select(w => w.Text)).Trim() : StripRoles(p);
            if (text.Length == 0) continue;

            lines.Add(new LrcLine(start, text, words.Count > 0 ? words : null, end));
        }

        return lines.OrderBy(l => l.Time).ToList();
    }

    /// <summary>True when the line carries at least one timed span outside a skipped role -
    /// i.e. it is word-by-word, not the line-by-line flavour of the format.</summary>
    private static bool HasTimedWord(XElement p) =>
        p.Descendants().Any(e => e.Attribute("begin") != null && !IsSkipped(e));

    /// <summary>Walks a container in document order, turning timed spans into words and folding
    /// the text between them into the word it follows - which is how each word keeps the exact
    /// separator (or lack of one) the source used.</summary>
    private static void Collect(XContainer node, List<LrcWord> words)
    {
        foreach (var child in node.Nodes())
        {
            if (child is XText text)
            {
                if (words.Count > 0 && text.Value.Length > 0)
                    words[^1] = words[^1] with { Text = words[^1].Text + text.Value };
                continue;
            }
            if (child is not XElement el || IsSkipped(el)) continue;

            if (el.Elements().Any()) Collect(el, words);                 // a wrapper: keep walking
            else if (TimeOf(el.Attribute("begin")) is { } b)
                words.Add(new LrcWord(el.Value, b, TimeOf(el.Attribute("end"))));
            else Collect(el, words);                                     // an untimed span: plain text
        }
    }

    private static bool IsSkipped(XElement el) =>
        el.Attribute(Ttm + "role")?.Value is { } role && SkippedRoles.Contains(role);

    /// <summary>The line's own text with every non-lyric span dropped, for a TTML sheet that is
    /// line-by-line rather than word-by-word.</summary>
    private static string StripRoles(XElement node)
    {
        var sb = new StringBuilder();
        foreach (var child in node.Nodes())
        {
            if (child is XText t) sb.Append(t.Value);
            else if (child is XElement el && !IsSkipped(el)) sb.Append(StripRoles(el));
        }

        var parts = sb.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts);
    }

    /// <summary>TTML clock time: <c>mm:ss.fff</c>, <c>hh:mm:ss.fff</c>, <c>,</c> for the fraction,
    /// and the offset form (<c>1.5h</c> / <c>90m</c> / <c>5.25s</c> / <c>250ms</c>). Frame-based
    /// timecodes are not parsed - guessing the frame rate would be inventing timing.</summary>
    internal static TimeSpan? TimeOf(XAttribute? attr) => attr == null ? null : ParseTime(attr.Value);

    internal static TimeSpan? ParseTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();

        if (v.EndsWith("ms", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(v[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
            return TimeSpan.FromMilliseconds(ms);

        if (v.Length > 1 && v[^1] is 'h' or 'm' or 's' &&
            double.TryParse(v[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            return v[^1] switch
            {
                'h' => TimeSpan.FromHours(n),
                'm' => TimeSpan.FromMinutes(n),
                _ => TimeSpan.FromSeconds(n),
            };

        var parts = v.Split(':');
        if (parts.Length is < 2 or > 3) return null;

        int hour = 0;
        if (parts.Length == 3)
        {
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out hour)) return null;
        }
        if (!int.TryParse(parts[^2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int min)) return null;

        var secPart = parts[^1].Replace(',', '.');
        if (!double.TryParse(secPart, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec)) return null;

        return TimeSpan.FromHours(hour) + TimeSpan.FromMinutes(min) + TimeSpan.FromSeconds(sec);
    }
}
