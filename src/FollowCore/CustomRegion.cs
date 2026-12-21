namespace FollowCore;

/// <summary>A fixed rectangle of the screen to record, in monitor pixels.
/// This sits alongside mouse-follow, it does not replace it: the follow
/// camera can still move inside a region larger than the output frame.
/// Sizes are kept even (encoders require it) and at least 64 px, or the
/// whole screen when the screen itself is smaller.</summary>
public sealed class CustomRegion
{
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }

    /// <summary>Ready-made region sizes offered to the user.</summary>
    public static readonly (int W, int H)[] Presets =
        [(1920, 1080), (1280, 720), (1080, 1080), (1080, 1350), (720, 1280)];

    public CustomRegion Clone() => (CustomRegion)MemberwiseClone();

    /// <summary>Nearest even number, at least 2 (same rule as the output
    /// sizes in VideoFormats).</summary>
    public static int Even(double v) =>
        double.IsFinite(v) ? Math.Max(2, (int)Math.Round(v / 2.0) * 2) : 2;

    /// <summary>A copy with even W/H (at least 64, or the screen size when
    /// the screen is smaller), fully inside the screen, X/Y clamped.
    /// This region is not changed.</summary>
    public CustomRegion Normalized(int screenW, int screenH)
    {
        int w = FitSide(W, screenW), h = FitSide(H, screenH);
        return new CustomRegion
        {
            W = w,
            H = h,
            X = Math.Clamp(X, 0, Math.Max(0, screenW - w)),
            Y = Math.Clamp(Y, 0, Math.Max(0, screenH - h)),
        };
    }

    /// <summary>A preset (or any size) centred on the screen. A size
    /// bigger than the screen is scaled down proportionally until it
    /// fits; a smaller size is never scaled up. Dimensions are even.</summary>
    public static CustomRegion Centered(int w, int h, int screenW, int screenH)
    {
        double scale = 1;
        if (w > 0 && h > 0 && screenW > 0 && screenH > 0)
            scale = Math.Min(1, Math.Min(screenW / (double)w, screenH / (double)h));
        int fitW = FitSide(Even(w * scale), screenW);
        int fitH = FitSide(Even(h * scale), screenH);
        return new CustomRegion
        {
            W = fitW,
            H = fitH,
            X = Math.Max(0, (screenW - fitW) / 2),
            Y = Math.Max(0, (screenH - fitH) / 2),
        };
    }

    /// <summary>A copy resized to w x h, keeping X/Y (clamped so the
    /// region stays on screen). When aspect is given it locks
    /// h = w * aspect (aspect = height / width), shrinking both sides
    /// proportionally if the locked size would leave the screen; the
    /// width drives, so pass the dragged width. Even dimensions.</summary>
    public CustomRegion WithSize(double w, double h, int screenW, int screenH, double? aspect)
    {
        if (aspect is double a && double.IsFinite(a) && a > 0 && double.IsFinite(w))
        {
            w = Math.Min(w, screenW);
            h = w * a;
            if (h > screenH) { h = screenH; w = h / a; }
        }
        return new CustomRegion { X = X, Y = Y, W = Even(w), H = Even(h) }
            .Normalized(screenW, screenH);
    }

    // Even, at least 64 (or the even screen size when smaller), never
    // wider than the screen.
    private static int FitSide(int side, int screen)
    {
        int max = Math.Max(2, screen & ~1);
        int min = Math.Min(64, max);
        return Math.Clamp(Even(side), min, max);
    }
}
