namespace FollowCore;

public readonly record struct CursorSample(double T, float X, float Y, int Shape);
public readonly record struct ClickSample(double T, float X, float Y, bool Right);
public readonly record struct KeySample(double T, string Label);
public readonly record struct BookmarkSample(double T, string Label);

/// <summary>Timed privacy blur rectangle in normalized 0..1 coordinates of the output frame.</summary>
public sealed class BlurRegion
{
    public double Start { get; set; }
    public double End { get; set; }
    public double X { get; set; } = 0.35;
    public double Y { get; set; } = 0.35;
    public double W { get; set; } = 0.30;
    public double H { get; set; } = 0.14;
    public BlurRegion Clone() => (BlurRegion)MemberwiseClone();
}

/// <summary>Everything the mouse and keyboard did during a recording, in seconds and monitor pixels.</summary>
public sealed class RecordedEvents
{
    public List<CursorSample> Cursor { get; set; } = [];
    public List<ClickSample> Clicks { get; set; } = [];
    public List<KeySample> Keys { get; set; } = [];
    public List<BookmarkSample> Bookmarks { get; set; } = [];

    /// <summary>Index of the last cursor sample at or before t, or -1.</summary>
    public int IndexAt(double t)
    {
        int lo = 0, hi = Cursor.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (Cursor[mid].T <= t) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return found;
    }

    public (double X, double Y) PositionAt(double t)
    {
        if (Cursor.Count == 0) return (0, 0);
        int i = IndexAt(t);
        if (i < 0) return (Cursor[0].X, Cursor[0].Y);
        if (i + 1 >= Cursor.Count) return (Cursor[i].X, Cursor[i].Y);
        var a = Cursor[i]; var b = Cursor[i + 1];
        double span = b.T - a.T;
        // Samples are only stored when something changed; a long gap means the cursor rested at a.
        if (span > 0.1) return t > b.T - 0.02 ? (b.X, b.Y) : (a.X, a.Y);
        double k = span <= 0 ? 1 : Math.Clamp((t - a.T) / span, 0, 1);
        return (a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k);
    }

    /// <summary>Cursor shape id at t; -1 means hidden.</summary>
    public int ShapeAt(double t)
    {
        int i = IndexAt(t);
        return i < 0 ? (Cursor.Count > 0 ? Cursor[0].Shape : -1) : Cursor[i].Shape;
    }
}

/// <summary>
/// Precomputed zero-lag smoothed cursor path for the editor and exports (3.3.2).
/// The whole recording is known, so the speed-adaptive 1€ smoothing runs forward and then
/// backward over its own result: the phase lags of the two passes cancel, the tremor is
/// removed just as well, and the cursor arrives at a click exactly when the click happens
/// (the old forward-only filter trailed the click ripple by about a tenth of a second).
/// </summary>
public sealed class SmoothCursorPath
{
    private const double Hz = 60;
    private readonly (float X, float Y)[] points;

    public SmoothCursorPath(RecordedEvents events, int screenW, int screenH, double duration)
    {
        int count = Math.Max(1, (int)Math.Ceiling(duration * Hz) + 1);
        points = new (float, float)[count];
        if (events.Cursor.Count == 0) return;

        const double dt = 1.0 / Hz, minCut = 2.2, beta = 0.035;
        static double Alpha(double cut) => 1.0 / (1.0 + 1.0 / (2.0 * Math.PI * cut * dt));
        var rx = new double[count]; var ry = new double[count]; var alpha = new double[count];
        for (int i = 0; i < count; i++)
        {
            var raw = events.PositionAt(i * dt);
            rx[i] = Math.Clamp(raw.X, 0, Math.Max(1, screenW - 1));
            ry[i] = Math.Clamp(raw.Y, 0, Math.Max(1, screenH - 1));
        }
        for (int i = 0; i < count; i++)
        {
            // Speed from the neighbours on both sides (the path is not live, so it may look ahead).
            int lo = Math.Max(0, i - 1), hi = Math.Min(count - 1, i + 1);
            double span = Math.Max(1, hi - lo) * dt;
            double speed = Math.Sqrt((rx[hi] - rx[lo]) * (rx[hi] - rx[lo]) + (ry[hi] - ry[lo]) * (ry[hi] - ry[lo])) / span;
            alpha[i] = Alpha(minCut + beta * speed);
        }
        var px = new double[count]; var py = new double[count];
        px[0] = rx[0]; py[0] = ry[0];
        for (int i = 1; i < count; i++)
        {
            px[i] = px[i - 1] + alpha[i] * (rx[i] - px[i - 1]);
            py[i] = py[i - 1] + alpha[i] * (ry[i] - py[i - 1]);
        }
        for (int i = count - 2; i >= 0; i--)
        {
            px[i] = px[i + 1] + alpha[i] * (px[i] - px[i + 1]);
            py[i] = py[i + 1] + alpha[i] * (py[i] - py[i + 1]);
        }
        for (int i = 0; i < count; i++) points[i] = ((float)px[i], (float)py[i]);
    }

    public (double X, double Y) PositionAt(double t)
    {
        if (points.Length == 0) return (0, 0);
        double p = Math.Clamp(t * Hz, 0, points.Length - 1);
        int i = (int)p;
        if (i + 1 >= points.Length) return (points[i].X, points[i].Y);
        double k = p - i;
        return (points[i].X + (points[i + 1].X - points[i].X) * k,
                points[i].Y + (points[i + 1].Y - points[i].Y) * k);
    }
}

public sealed class ZoomRegion
{
    public double Start { get; set; }
    public double End { get; set; }
    public double Factor { get; set; } = 1.6;
    /// <summary>Fixed centre in monitor pixels; null follows the cursor.</summary>
    public double? FocusX { get; set; }
    public double? FocusY { get; set; }
    public ZoomRegion Clone() => (ZoomRegion)MemberwiseClone();
}
