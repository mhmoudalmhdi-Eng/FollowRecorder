namespace FollowCore;

/// <summary>
/// Sums and differences of rectangles: which parts of the screen show the chosen program,
/// and which parts have to be hidden.
/// </summary>
public static class Regions
{
    public static bool IsEmpty(this RectD r) => r.W <= 0 || r.H <= 0;

    public static RectD Intersect(RectD a, RectD b)
    {
        double x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y), r = Math.Min(a.X + a.W, b.X + b.W), bottom = Math.Min(a.Y + a.H, b.Y + b.H);
        return r > x && bottom > y ? new RectD(x, y, r - x, bottom - y) : default;
    }

    /// <summary>What is left of <paramref name="a"/> after cutting out <paramref name="b"/>: at most four pieces.</summary>
    public static IEnumerable<RectD> Subtract(RectD a, RectD b)
    {
        var cut = Intersect(a, b);
        if (cut.IsEmpty()) { if (!a.IsEmpty()) yield return a; yield break; }
        double ar = a.X + a.W, ab = a.Y + a.H, cr = cut.X + cut.W, cb = cut.Y + cut.H;
        if (cut.Y > a.Y) yield return new RectD(a.X, a.Y, a.W, cut.Y - a.Y);                 // above
        if (cb < ab) yield return new RectD(a.X, cb, a.W, ab - cb);                           // below
        if (cut.X > a.X) yield return new RectD(a.X, cut.Y, cut.X - a.X, cut.H);             // left
        if (cr < ar) yield return new RectD(cr, cut.Y, ar - cr, cut.H);                       // right
    }

    public static List<RectD> Subtract(IEnumerable<RectD> pieces, RectD cut) => [.. pieces.SelectMany(p => Subtract(p, cut))];

    /// <summary>Area minus everything in <paramref name="cuts"/>.</summary>
    public static List<RectD> Outside(RectD area, IEnumerable<RectD> cuts)
    {
        List<RectD> left = area.IsEmpty() ? [] : [area];
        foreach (var c in cuts) { if (left.Count == 0) break; left = Subtract(left, c); }
        return left;
    }

    /// <summary>
    /// Windows listed from the top of the screen down. The parts of the chosen program's windows
    /// that no other window covers.
    /// </summary>
    public static List<RectD> Visible(IEnumerable<(RectD Rect, bool Chosen)> topToBottom)
    {
        var visible = new List<RectD>(); var covering = new List<RectD>();
        foreach (var (rect, chosen) in topToBottom)
        {
            if (rect.IsEmpty()) continue;
            if (chosen) visible.AddRange(Outside(rect, covering));
            covering.Add(rect);
        }
        return visible;
    }

    /// <summary>Parts that are in both lists, so a window that just appeared or just left is hidden either way.</summary>
    public static List<RectD> Intersect(IReadOnlyList<RectD> a, IReadOnlyList<RectD> b)
    {
        var both = new List<RectD>();
        foreach (var x in a) foreach (var y in b) { var r = Intersect(x, y); if (!r.IsEmpty()) both.Add(r); }
        return both;
    }

    public static double Area(IEnumerable<RectD> rects) => rects.Sum(r => r.W * r.H);
    public static bool Contains(IEnumerable<RectD> rects, double x, double y) => rects.Any(r => r.Contains(x, y));
}
