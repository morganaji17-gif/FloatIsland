using FloatIsland.Models;

namespace FloatIsland.Overlay;

/// <summary>
/// Pure timing and control maths extracted from <c>SkiaMode</c> so <c>--selftest</c> can pin
/// them without a window: the lyric-offset resolution, the SMTC drift bleed, the clock
/// projection and the settings-slider mapping.
/// </summary>
internal static class IslandTiming
{
    public const int MaxOffsetMs = 5000;

    /// <summary>Global nudge plus the track's own nudge (null when it has none), clamped to
    /// the ±5 s window that <c>AdjustLyricsSync</c> and settings normalization share.</summary>
    public static int ResolveOffsetMs(int globalMs, int? trackMs) =>
        Math.Clamp(globalMs + (trackMs ?? 0), -MaxOffsetMs, MaxOffsetMs);

    /// <summary>Fraction of a pending SMTC clock drift to apply this frame (Spicy
    /// JITTER_TIME_CONSTANT = 0.30 s exponential bleed). Zero dt applies nothing.</summary>
    public static double DriftBleedStep(double driftMs, double dtSec)
    {
        if (dtSec <= 0 || !double.IsFinite(dtSec)) return 0;
        return driftMs * (1.0 - Math.Exp(-dtSec / 0.30));
    }

    /// <summary>Where the playback clock is now, given the last anchor and whether the
    /// clock is running. Paused or unanchored returns the anchor untouched.</summary>
    public static TimeSpan Project(TimeSpan position, double positionStampSec, bool playing, double nowSec)
    {
        if (!playing || positionStampSec <= 0) return position;
        double dt = Math.Max(0.0, nowSec - positionStampSec);
        return position + TimeSpan.FromSeconds(dt);
    }

    /// <summary>Maps a pointer x to a 0..1 slider fraction over a row whose track is inset by
    /// half a knob on each side. A row too narrow for the track yields 0.</summary>
    public static float SliderFraction(float x, float left, float width, float knobPx)
    {
        float span = width - 2 * knobPx;
        if (span <= 1) return 0f;
        return Math.Clamp((x - left - knobPx) / span, 0f, 1f);
    }

    /// <summary>Quantises a slider fraction to the row's value range and step.</summary>
    public static double SliderValue(double fraction, double min, double max, double step)
    {
        double raw = min + Math.Clamp(fraction, 0.0, 1.0) * (max - min);
        return Math.Round(Math.Round(raw / step) * step, 6);
    }

    /// <summary>Volume step per wheel notch (120 = one notch). Four percent per notch.</summary>
    public const float VolumeStep = 0.04f;

    /// <summary>New master volume scalar after a wheel event: each full notch moves 4%,
    /// clamped to 0..1; partial/high-resolution deltas scale proportionally.</summary>
    public static float WheelVolume(float current, int delta) =>
        Math.Clamp(current + delta / 120f * VolumeStep, 0f, 1f);

    /// <summary>Fast 8 ms cadence while animating/playing/interacting; slow 50 ms idle cadence
    /// when the island is paused, settled and untouched so the timer stops burning CPU.</summary>
    public const int FastFrameMs = 8;
    public const int IdleFrameMs = 50;

    public static int FrameIntervalMs(bool playing, bool settled, bool interacting) =>
        (playing || !settled || interacting) ? FastFrameMs : IdleFrameMs;

    /// <summary>Cycles the visualizer style (Bars → Dots → Pulse → Bars).</summary>
    public static VisualizerStyle NextVisualizerStyle(VisualizerStyle style) =>
        style switch
        {
            VisualizerStyle.Bars => VisualizerStyle.Dots,
            VisualizerStyle.Dots => VisualizerStyle.Pulse,
            _ => VisualizerStyle.Bars,
        };

    /// <summary>Shift+wheel timing nudge: one notch = 100 ms, scaled by whole notches.</summary>
    public const int WheelNudgeStepMs = 100;

    public static int WheelNudgeMs(int delta)
    {
        if (delta == 0) return 0;
        int notches = Math.Max(1, (int)Math.Round(Math.Abs(delta) / 120.0));
        return Math.Sign(delta) * WheelNudgeStepMs * notches;
    }

    /// <summary>Applies one timing step to a stored offset, clamped to the same ±5 s window
    /// the settings normalization enforces.</summary>
    public static int NudgeOffset(int currentMs, int stepMs, int maxMs = MaxOffsetMs) =>
        Math.Clamp(currentMs + stepMs, -maxMs, maxMs);

    /// <summary>Next value in an enum's declared order, wrapping at the end. The Settings
    /// choice pills (language, player source, anchor, hotkey modifier) cycle on this, so the
    /// enum declaration order is the user-visible cycle.</summary>
    public static T NextEnum<T>(T current) where T : struct, Enum
    {
        var values = (T[])Enum.GetValues(typeof(T));
        if (values.Length == 0) return current;
        int index = Array.IndexOf(values, current);
        return values[(index + 1) % values.Length];
    }
}
