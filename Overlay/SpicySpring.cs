namespace FloatIsland.Overlay;

/// <summary>
/// Frame-rate-independent analytical damped harmonic oscillator (spring physics) matching
/// Spicy Lyrics' motion model (Fraktality's MIT-licensed <c>spr</c> formulation: frequency in Hz
/// and dimensionless damping ratio). Unlike explicit Euler integration, the closed-form solution
/// is unconditionally stable at any frame interval and produces identical trajectories across
/// 60 Hz, 120 Hz, and 240 Hz displays.
/// </summary>
internal struct SpicySpring
{
    private const float SleepOffsetSq = (1f / 3840f) * (1f / 3840f);
    private const float SleepVelocitySq = 1e-2f * 1e-2f;
    private const float Eps = 1e-5f;

    public float Position;
    public float Velocity;
    public float Goal;
    public float Frequency;
    public float Damping;

    public SpicySpring(float startPosition, float frequencyHz, float dampingRatio, float? goal = null)
    {
        Position = startPosition;
        Velocity = 0f;
        Goal = goal ?? startPosition;
        Frequency = frequencyHz;
        Damping = dampingRatio;
    }

    public void SetGoal(float goal, bool snap = false)
    {
        Goal = goal;
        if (snap)
        {
            Position = goal;
            Velocity = 0f;
        }
    }

    public float Step(float dt, bool animate = true)
    {
        if (!animate || dt <= 0f)
        {
            Position = Goal;
            Velocity = 0f;
            return Position;
        }

        float d = Damping;
        float f = Frequency * (2f * MathF.PI); // Hz -> rad/s
        float g = Goal;
        float p = Position;
        float v = Velocity;
        float o = p - g;

        if (MathF.Abs(d - 1f) < Eps)
        {
            // Critically damped
            float q = MathF.Exp(-f * dt);
            float w = dt * q;
            float c0 = q + w * f;
            float c2 = q - w * f;
            float c3 = w * f * f;

            p = o * c0 + v * w + g;
            v = v * c2 - o * c3;
        }
        else if (d < 1f)
        {
            // Underdamped
            float q = MathF.Exp(-d * f * dt);
            float c = MathF.Sqrt(MathF.Max(0f, 1f - d * d));
            float i = MathF.Cos(dt * f * c);
            float j = MathF.Sin(dt * f * c);

            float z;
            if (c > Eps)
            {
                z = j / c;
            }
            else
            {
                float a = dt * f;
                float cc = c * c;
                z = a + (a * a * cc * cc / 20f - cc) * (a * a * a) / 6f;
            }

            float y;
            if (f * c > Eps)
            {
                y = j / (f * c);
            }
            else
            {
                float b = f * c;
                float bb = b * b;
                y = dt + (dt * dt * bb * bb / 20f - bb) * (dt * dt * dt) / 6f;
            }

            p = (o * (i + z * d) + v * y) * q + g;
            v = (v * (i - z * d) - o * (z * f)) * q;
        }
        else
        {
            // Overdamped
            float c = MathF.Sqrt(MathF.Max(0f, d * d - 1f));
            float r1 = -f * (d + c);
            float r2 = -f * (d - c);
            float ec1 = MathF.Exp(r1 * dt);
            float ec2 = MathF.Exp(r2 * dt);

            float co2 = (v - o * r1) / (2f * f * c);
            float co1 = ec1 * (o - co2);

            p = co1 + co2 * ec2 + g;
            v = co1 * r1 + co2 * ec2 * r2;
        }

        Position = p;
        Velocity = v;
        return p;
    }

    public readonly bool CanSleep =>
        Velocity * Velocity <= SleepVelocitySq &&
        (Position - Goal) * (Position - Goal) <= SleepOffsetSq;
}

/// <summary>Snapshot of a single word's spring-driven visual state for rendering.</summary>
internal readonly record struct WordVisualState(float Scale, float YOffset, float Glow);

/// <summary>
/// Per-word spring triplet mirroring Spicy Lyrics' <c>LyricsAnimator</c> constants:
/// Scale (0.88 Hz / 0.64), Y-Offset (1.45 Hz / 0.52), and Glow (1.18 Hz / 0.56).
/// </summary>
internal struct WordSpringState
{
    public SpicySpring Scale;
    public SpicySpring YOffset;
    public SpicySpring Glow;

    public static WordSpringState CreateResting() => new()
    {
        Scale = new SpicySpring(SpicyCurves.IdleScale, 0.88f, 0.64f),
        YOffset = new SpicySpring(SpicyCurves.IdleYOffset, 1.45f, 0.52f),
        Glow = new SpicySpring(0f, 1.18f, 0.56f),
    };

    public WordVisualState Step(float progress01, float dt, bool animate, bool emphasized = false)
    {
        float p = Math.Clamp(progress01, 0f, 1f);
        float targetScale = SpicyCurves.ScaleAt(p, emphasized);
        float targetYOffset = SpicyCurves.YOffsetAt(p, emphasized);
        float targetGlow = SpicyCurves.GlowAt(p);

        Scale.SetGoal(targetScale);
        YOffset.SetGoal(targetYOffset);
        Glow.SetGoal(targetGlow);

        return new WordVisualState(
            Scale.Step(dt, animate),
            YOffset.Step(dt, animate),
            Math.Clamp(Glow.Step(dt, animate), 0f, 1.25f));
    }
}

/// <summary>
/// Smooth target envelopes derived from Spicy Lyrics' <c>LyricsAnimator</c> splines:
/// Scale (0.95 -> 1.04 at 0.7 -> 1.0), YOffset (+0.01 -> -0.022 at 0.85 -> 0),
/// and Glow (0 -> 1 by 0.15, held to 0.6, fading to 0 by 1.0).
/// </summary>
internal static class SpicyCurves
{
    public const float IdleScale = 0.95f;
    public const float IdleYOffset = 0.01f;

    public static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(1e-5f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public static float EaseSinOut(float t) => MathF.Sin(Math.Clamp(t, 0f, 1f) * MathF.PI * 0.5f);

    /// <summary>Word scale envelope: rests at 0.95, pops gently to 1.04 (1.07 if held/emphasized),
    /// and settles cleanly to 1.0 when sung.</summary>
    public static float ScaleAt(float p, bool emphasized = false)
    {
        p = Math.Clamp(p, 0f, 1f);
        float peak = emphasized ? 1.065f : 1.04f;
        if (p <= 0f) return IdleScale;
        if (p >= 1f) return 1.0f;
        if (p < 0.7f)
            return IdleScale + (peak - IdleScale) * SmoothStep(0f, 0.7f, p);
        return peak + (1.0f - peak) * SmoothStep(0.7f, 1.0f, p);
    }

    /// <summary>Word vertical offset as a fraction of font size (negative = upward lift).</summary>
    public static float YOffsetAt(float p, bool emphasized = false)
    {
        p = Math.Clamp(p, 0f, 1f);
        float peak = emphasized ? -0.09f : -0.065f;
        if (p <= 0f) return IdleYOffset;
        if (p >= 1f) return 0f;
        if (p < 0.82f)
            return IdleYOffset + (peak - IdleYOffset) * SmoothStep(0f, 0.82f, p);
        return peak * (1f - SmoothStep(0.82f, 1.0f, p));
    }

    /// <summary>Word glow envelope: rises swiftly to 1.0 by p=0.15, holds to p=0.60,
    /// then smoothly decays to 0.0 by p=1.0.</summary>
    public static float GlowAt(float p)
    {
        p = Math.Clamp(p, 0f, 1f);
        if (p <= 0f || p >= 1f) return 0f;
        if (p < 0.15f) return SmoothStep(0f, 0.15f, p);
        if (p <= 0.60f) return 1f;
        return 1f - SmoothStep(0.60f, 1.0f, p);
    }
}
