namespace FollowCore;

// ---------- 3.5.0 edit extras: annotations, freezes, voiceover, audio points,
// intro/outro. Times here are OUTPUT-main seconds: the edited timeline
// (cuts, speed ramps and freezes applied), excluding intro and outro,
// unless a member says otherwise. ----------

public enum AnnotationKind { Arrow, Rectangle, Spotlight, Callout, StepBadge }

/// <summary>One drawn note over the picture, shown between Start and End
/// (output-main seconds). Coordinates are relative 0..1 across the output
/// frame: an arrow goes X,Y -&gt; X2,Y2; rectangle / spotlight / callout use
/// the box X,Y..X2,Y2; a step badge is centred on X,Y.</summary>
public sealed class AnnotationItem
{
    public AnnotationKind Kind { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
    public double X { get; set; } = 0.2;
    public double Y { get; set; } = 0.2;
    public double X2 { get; set; } = 0.6;
    public double Y2 { get; set; } = 0.5;
    public string Text { get; set; } = "";
    public string Color { get; set; } = "#FFD93B";
    /// <summary>Line thickness in pixels at a 1080 short side.</summary>
    public double Thickness { get; set; } = 6;
    public bool Fill { get; set; }
    public double FillOpacity { get; set; } = 0.18;
    /// <summary>Corner radius in pixels at a 1080 short side.</summary>
    public double CornerRadius { get; set; } = 12;
    /// <summary>Text height as a fraction of the short side.</summary>
    public double FontSize { get; set; } = 0.045;
    public int StepNumber { get; set; } = 1;

    public AnnotationItem Clone() => (AnnotationItem)MemberwiseClone();

    /// <summary>0 outside [Start, End], fading in and out over 0.2 s.
    /// Items shorter than 0.4 s fade over half their length instead, so
    /// they still reach full opacity in the middle.</summary>
    public double OpacityAt(double t)
    {
        if (!double.IsFinite(t) || !double.IsFinite(Start) || !double.IsFinite(End)) return 0;
        if (t < Start || t > End || End <= Start) return 0;
        double fade = Math.Min(0.2, (End - Start) / 2);
        if (fade <= 0) return 1;
        return Math.Clamp(Math.Min((t - Start) / fade, (End - t) / fade), 0, 1);
    }

    /// <summary>Clamp everything into the ranges the renderer accepts:
    /// coordinates 0..1, End after Start, thickness 1..40, fill opacity
    /// 0..1, corner radius 0..100, font size 0.01..0.20, step number
    /// 1..999. Non-finite values fall back to the defaults.</summary>
    public void Normalize()
    {
        Start = double.IsFinite(Start) ? Math.Max(0, Start) : 0;
        End = double.IsFinite(End) ? End : Start + 1;
        if (End <= Start) End = Start + 0.1;
        X = Clamp01(X, 0.2); Y = Clamp01(Y, 0.2);
        X2 = Clamp01(X2, 0.6); Y2 = Clamp01(Y2, 0.5);
        Text ??= "";
        if (string.IsNullOrWhiteSpace(Color)) Color = "#FFD93B";
        Thickness = ClampOr(Thickness, 1, 40, 6);
        FillOpacity = ClampOr(FillOpacity, 0, 1, 0.18);
        CornerRadius = ClampOr(CornerRadius, 0, 100, 12);
        FontSize = ClampOr(FontSize, 0.01, 0.20, 0.045);
        StepNumber = Math.Clamp(StepNumber, 1, 999);
    }

    private static double Clamp01(double v, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(v, 0, 1) : fallback;

    private static double ClampOr(double v, double lo, double hi, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
}

/// <summary>Hold the picture still at one source moment. The freeze is
/// inserted in the output where that source moment falls in the kept
/// segments (inside a cut, at the cut point); see <see cref="EditList"/>.</summary>
public sealed class FreezeRegion
{
    /// <summary>Source-recording seconds of the held frame.</summary>
    public double SourceTime { get; set; }
    public double DurationSeconds { get; set; } = 3;

    /// <summary>DurationSeconds clamped to 0.1..15 (0 when not a number,
    /// which makes the freeze invalid and dropped by EditList).</summary>
    public double EffectiveDuration =>
        double.IsNaN(DurationSeconds) ? 0 : Math.Clamp(DurationSeconds, 0.1, 15);

    public FreezeRegion Clone() => (FreezeRegion)MemberwiseClone();
}

/// <summary>An extra voice track laid over the edited timeline, starting
/// at Start output-main seconds.</summary>
public sealed class VoiceoverTrack
{
    public string File { get; set; } = "";
    public double Start { get; set; }
    public double Volume { get; set; } = 1;
    /// <summary>Lower the original sound while this track plays.</summary>
    public bool DuckOriginal { get; set; } = true;
    public bool MuteOriginal { get; set; }

    public VoiceoverTrack Clone() => (VoiceoverTrack)MemberwiseClone();
}

/// <summary>One point of the original-audio volume curve.
/// Time is output-main seconds, Volume 0..2.</summary>
public sealed class AudioPoint
{
    public double Time { get; set; }
    public double Volume { get; set; } = 1;

    public AudioPoint Clone() => (AudioPoint)MemberwiseClone();
}

public static class AudioPoints
{
    /// <summary>Gain of the volume curve at output-main time t: 1 when
    /// there are no points, the first point's volume before it, the last
    /// point's volume after it, and linear in between. The list is sorted
    /// on a copy, never mutated. Volumes are clamped to 0..2.</summary>
    public static double GainAt(IReadOnlyList<AudioPoint>? points, double t)
    {
        if (points == null || points.Count == 0 || !double.IsFinite(t)) return 1;
        var sorted = points.Where(p => p != null && double.IsFinite(p.Time))
                           .OrderBy(p => p.Time).ToArray();
        if (sorted.Length == 0) return 1;
        if (t <= sorted[0].Time) return Gain(sorted[0]);
        if (t >= sorted[^1].Time) return Gain(sorted[^1]);
        for (int i = 1; i < sorted.Length; i++)
        {
            if (t > sorted[i].Time) continue;
            double span = sorted[i].Time - sorted[i - 1].Time;
            if (span <= 0) return Gain(sorted[i]);
            double f = (t - sorted[i - 1].Time) / span;
            return Gain(sorted[i - 1]) + (Gain(sorted[i]) - Gain(sorted[i - 1])) * f;
        }
        return Gain(sorted[^1]);
    }

    private static double Gain(AudioPoint p) =>
        double.IsFinite(p.Volume) ? Math.Clamp(p.Volume, 0, 2) : 1;
}

public enum TransitionKind { None, Crossfade, FadeToBlack }

/// <summary>An intro or outro clip: a still image shown for 2..5 s or a
/// video shown for 0.2..60 s, joined to the main video with a transition.</summary>
public sealed class IntroOutroItem
{
    public string? File { get; set; }
    public bool IsVideo { get; set; }
    public double DurationSeconds { get; set; } = 3;
    public TransitionKind Transition { get; set; } = TransitionKind.Crossfade;
    public double TransitionSeconds { get; set; } = 0.5;

    public bool Enabled => !string.IsNullOrWhiteSpace(File);

    public double EffectiveDuration => !Enabled ? 0
        : IsVideo ? ClampOr(DurationSeconds, 0.2, 60, 3)
                  : ClampOr(DurationSeconds, 2, 5, 3);

    public double EffectiveTransition => ClampOr(TransitionSeconds, 0.2, 1.5, 0.5);

    public IntroOutroItem Clone() => (IntroOutroItem)MemberwiseClone();

    private static double ClampOr(double v, double lo, double hi, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
}

/// <summary>The full output timeline: intro + main (the EditList, freezes
/// included) + outro. Annotations, voiceovers and audio points live in
/// main time; add IntroDuration to place them in full-output time.</summary>
public static class OutputTimeline
{
    public static double IntroDuration(EditState e) => e?.Intro?.EffectiveDuration ?? 0;
    public static double OutroDuration(EditState e) => e?.Outro?.EffectiveDuration ?? 0;

    public static double Total(EditState e, EditList edits) =>
        IntroDuration(e) + (edits?.Duration ?? 0) + OutroDuration(e);

    /// <summary>Main time for a full-output time. May be negative (inside
    /// the intro) or beyond the main duration (inside the outro);
    /// callers clamp.</summary>
    public static double MainTime(EditState e, double output) => output - IntroDuration(e);
}
