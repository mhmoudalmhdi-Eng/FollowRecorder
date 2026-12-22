namespace FollowCore;

/// <summary>An aspect ratio such as 9:16 (Reels) or 16:9 (YouTube).</summary>
public readonly record struct AspectRatio(int W, int H)
{
    public double Value => (double)W / H;
    public override string ToString() => $"{W}:{H}";

    /// <summary>Smallest whole-pixel unit with exactly this ratio (21:9 reduces to 7:3).</summary>
    public (int w, int h) Unit
    {
        get
        {
            int g = Gcd(W, H);
            return (W / g, H / g);
        }
    }
    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
}

/// <summary>
/// Pure math for output sizes and aspect-locked capture frames.
/// Quality is expressed as the short side of the video, so 720 means
/// 720x1280 for 9:16, 1280x720 for 16:9, 720x720 for 1:1, and so on.
/// Capture frames are quantized to whole ratio units (for example 603x1072
/// is exactly 9:16), so the picture is never stretched, not even by a pixel.
/// </summary>
public static class VideoFormats
{
    public static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2.0) * 2);

    /// <summary>Exact output size for an aspect ratio at a quality tier (short side in pixels).</summary>
    public static (int w, int h) OutputSize(AspectRatio aspect, int shortSide)
    {
        // Hardware encoders refuse pictures longer than 4096 pixels (21:9 in 4K would be 5040).
        double longSide = shortSide * (double)Math.Max(aspect.W, aspect.H) / Math.Min(aspect.W, aspect.H);
        if (longSide > MaxSide) { shortSide = (int)(shortSide * MaxSide / longSide); longSide = MaxSide; }
        return aspect.W <= aspect.H ? (Even(shortSide), Even(longSide)) : (Even(longSide), Even(shortSide));
    }

    /// <summary>Longest side H.264 hardware encoders accept.</summary>
    public const int MaxSide = 4096;

    /// <summary>Output size for a full-screen recording scaled so its short side matches the tier.</summary>
    public static (int w, int h) FullScreenOutput(int screenW, int screenH, int shortSide)
    {
        double scale = (double)shortSide / Math.Min(screenW, screenH);
        return (Even(screenW * scale), Even(screenH * scale));
    }

    /// <summary>
    /// Exact 1:1 native pixel output size for the capture frame on this monitor (even dimensions, clamped to MaxSide).
    /// Every screen pixel maps 1:1 to a video pixel when unzoomed — zero fractional scaling blur.
    /// </summary>
    public static (int w, int h) NativeOutput(int screenW, int screenH, AspectRatio aspect)
    {
        var (cw, ch) = MaxCrop(screenW, screenH, aspect);
        double k = Math.Min(1.0, (double)MaxSide / Math.Max(cw, ch));
        // Never round a side up past the screen itself (3.2.0, from the 3.0.1 audit).
        return (Math.Min(Even(cw * k), Math.Max(2, screenW & ~1)),
                Math.Min(Even(ch * k), Math.Max(2, screenH & ~1)));
    }

    /// <summary>
    /// 4.1: how many video pixels show one screen pixel (each way) in an "as on the screen" export: 2 when the
    /// encoder can take it, otherwise 1. MP4 (4:2:0) stores one colour sample per 2x2 video pixels, so at 1:1 thin
    /// coloured lines and ClearType text lose their colour; at 2x every screen pixel has its own colour sample.
    /// </summary>
    public static int ScreenScale(int nativeW, int nativeH)
        => Math.Max(nativeW, nativeH) * 2 <= MaxSide && Macroblocks(nativeW * 2, nativeH * 2) <= 36_864 ? 2 : 1;

    /// <summary>Output size of an "as on the screen" export: the native frame, every screen pixel doubled when possible.</summary>
    public static (int w, int h) ScreenOutput(int screenW, int screenH, AspectRatio aspect)
    {
        var (w, h) = NativeOutput(screenW, screenH, aspect); int k = ScreenScale(w, h);
        return (w * k, h * k);
    }

    private static int Macroblocks(int w, int h) => (w + 15) / 16 * ((h + 15) / 16);

    /// <summary>Lowest H.264 level (x10) from 4.2 up whose frame size and speed limits fit this video.</summary>
    public static int H264Level(int width, int height, int fps)
    {
        int mb = Macroblocks(width, height); long rate = (long)mb * fps;
        return mb <= 8_704 && rate <= 522_240 ? 42 : mb <= 22_080 && rate <= 589_824 ? 50 : mb <= 36_864 && rate <= 983_040 ? 51 : 52;
    }

    /// <summary>Whether Native can use a pixel-for-pixel crop without reducing a large source to the encoder limit.</summary>
    public static bool NativeFits(int screenW, int screenH, AspectRatio aspect)
    {
        var (w, h) = MaxCrop(screenW, screenH, aspect);
        return Math.Max(w, h) <= MaxSide;
    }

    /// <summary>Project-mode full-screen capture size, capped at the encoder limit, never above the screen.</summary>
    public static (int w, int h) ProjectCaptureSize(int screenW, int screenH)
    {
        double scale = Math.Min(1, (double)MaxSide / Math.Max(screenW, screenH));
        return (Math.Min(Even(screenW * scale), Math.Max(2, screenW & ~1)),
                Math.Min(Even(screenH * scale), Math.Max(2, screenH & ~1)));
    }

    /// <summary>Visible skipped-frame warning threshold: at least 5% of clock slots, and at least 3 frames.</summary>
    public static bool ShouldWarnSkipped(int dropped, int ticks) => dropped >= Math.Max(3, ticks / 20);

    private static int MaxUnits(int screenW, int screenH, AspectRatio aspect)
    {
        var (uw, uh) = aspect.Unit;
        return Math.Max(1, Math.Min(screenW / uw, screenH / uh));
    }

    private static int MinUnits(AspectRatio aspect, int maxUnits)
    {
        var (uw, uh) = aspect.Unit;
        // Keep the short side at least ~160px so the frame stays usable.
        int units = (int)Math.Ceiling(160.0 / Math.Min(uw, uh));
        return Math.Clamp(units, 1, maxUnits);
    }

    private static (int w, int h) FromUnits(AspectRatio aspect, int units)
    {
        var (uw, uh) = aspect.Unit;
        return (units * uw, units * uh);
    }

    /// <summary>Largest rectangle with exactly the given aspect that fits inside the screen.</summary>
    public static (int w, int h) MaxCrop(int screenW, int screenH, AspectRatio aspect)
        => FromUnits(aspect, MaxUnits(screenW, screenH, aspect));

    /// <summary>
    /// Capture frame at a fraction (0..1) of the largest frame that fits the screen.
    /// A smaller fraction means a tighter frame and therefore more zoom when the
    /// frame is scaled up to the output size. The aspect ratio never changes.
    /// </summary>
    public static (int w, int h) CropAtScale(int screenW, int screenH, AspectRatio aspect, double scale)
    {
        int max = MaxUnits(screenW, screenH, aspect);
        int units = (int)Math.Round(max * Math.Clamp(scale, 0.1, 1.0));
        return FromUnits(aspect, Math.Clamp(units, MinUnits(aspect, max), max));
    }

    /// <summary>
    /// Resize a frame to a desired width while locking the aspect ratio exactly
    /// and keeping it inside the screen. Used when the user drags a corner of
    /// the preview frame: however large or small they make it, the ratio holds.
    /// </summary>
    public static (int w, int h) ResizeKeepingAspect(double desiredWidth, int screenW, int screenH, AspectRatio aspect)
    {
        int max = MaxUnits(screenW, screenH, aspect);
        var (uw, _) = aspect.Unit;
        int units = (int)Math.Round(desiredWidth / uw);
        return FromUnits(aspect, Math.Clamp(units, MinUnits(aspect, max), max));
    }

    // ---------- encoder calibration (3.2.2 / 3.4.0 fidelity-first) ----------
    // Image fidelity comes first for dense fine linework, diagrams, and small UI text.
    // Tiers: 0.12 / 0.20 / 0.30 bits per pixel at 30 fps (standard 4:2:0 HEVC ×0.65),
    // Peak-Constrained VBR with peak = 2.0× mean, capped at 50 Mbit/s, GOP 3/2/1 s.
    // Square 1080×1080/30: Smaller Mean 4.20 / Peak 8.40 (~31.5 MB/min),
    // Balanced Mean 7.00 / Peak 14.00 (~52.5 MB/min), Best Mean 10.50 / Peak 21.00 (~78.8 MB/min).
    // Full Color 4:4:4 HEVC keeps the 1.0× tiers (three full color planes, no chroma subsampling).
    // Platform upload copies stay pinned separately via PlatformBitrate / PlatformMaxBitrate.

    /// <summary>Mean encoder bitrate (bit/s) for an output size, fps, codec and quality tier (0 small, 1 balanced, 2 best).</summary>
    public static int EncoderBitrate(int width, int height, int fps, bool hevc, int quality)
    {
        double perPixel = quality switch { 0 => 0.12, 2 => 0.30, _ => 0.20 } * (hevc ? 0.65 : 1);
        double rate = width * (double)height * 30 * Math.Pow(Math.Max(1, fps) / 30.0, 0.6) * perPixel;
        return (int)Math.Clamp(rate, 700_000, 50_000_000);
    }

    /// <summary>Mean encoder bitrate (bit/s) for Full Color 4:4:4 HEVC (uses full 1.0× tiers for three full color planes).</summary>
    public static int EncoderBitrate444(int width, int height, int fps, int quality)
        => EncoderBitrate(width, height, fps, hevc: false, quality);

    /// <summary>Peak cap for Peak-Constrained VBR: room for a busy moment, never a flood.</summary>
    public static int EncoderMaxBitrate(int meanBitrate) => (int)Math.Min(meanBitrate * 2.0, 50_000_000);

    /// <summary>Upload-copy bitrate: pinned to the platform spec (the old
    /// Balanced 0.11 bits/pixel), deliberately NOT following the 3.2.2
    /// fidelity-first tiers — the upload copy is for platforms, not archive.</summary>
    public static int PlatformBitrate(int width, int height, int fps)
        => (int)Math.Clamp(width * (double)height * 30 * Math.Pow(Math.Max(1, fps) / 30.0, 0.6) * 0.11, 700_000, 50_000_000);

    /// <summary>Peak cap for platform upload copies: tighter than archive fidelity so platforms re-compress less.</summary>
    public static int PlatformMaxBitrate(int meanBitrate) => (int)Math.Min(meanBitrate * 1.6, 10_000_000);

    /// <summary>Keyframe spacing in seconds per quality tier. Best keeps a tight 1 s recovery after pans.</summary>
    public static double KeyframeSeconds(int quality) => quality switch { 0 => 3, 2 => 1, _ => 2 };

    /// <summary>How much the output stretches the captured pixels. 1 = every screen pixel is one video pixel.</summary>
    public static double UpscaleFactor(int cropShortSide, int outputShortSide)
        => cropShortSide <= 0 ? 1 : (double)outputShortSide / cropShortSide;

    /// <summary>0 = 1:1 sharpest, 1 = mild upscale, 2 = large upscale (lines will soften).</summary>
    public static int DetailLevel(double upscaleFactor) => upscaleFactor <= 1.05 ? 0 : upscaleFactor <= 1.6 ? 1 : 2;

    /// <summary>
    /// Output size for a platform upload copy: short side capped at <paramref name="maxShortSide"/>
    /// (720 for Reels/TikTok/Shorts, 1080 for YouTube), never larger than the source,
    /// aspect preserved, even dimensions.
    /// </summary>
    public static (int w, int h) PlatformOutputSize(int sourceW, int sourceH, int maxShortSide = 720)
    {
        int shortSide = Math.Min(maxShortSide, Math.Min(sourceW, sourceH));
        double k = (double)shortSide / Math.Min(sourceW, sourceH);
        return (Even(sourceW * k), Even(sourceH * k));
    }

    /// <summary>
    /// Snap an unzoomed Native 1:1 crop to integer source pixels within screen bounds so the
    /// compositor takes its pixel-for-pixel branch even while panning. Shared by live capture and export.
    /// </summary>
    public static RectD SnapNativeCrop(RectD area, int screenW, int screenH, int outW, int outH)
    {
        if (outW <= screenW && outH <= screenH && Math.Abs(area.W - outW) < 0.05 && Math.Abs(area.H - outH) < 0.05)
            return new RectD(
                Math.Clamp(Math.Round(area.X), 0, screenW - outW),
                Math.Clamp(Math.Round(area.Y), 0, screenH - outH),
                outW, outH);
        return area;
    }

    /// <summary>
    /// 4.1: for a whole-number scale (1x, 2x…) move the frame onto whole output pixels, so every screen pixel covers
    /// exactly scale x scale video pixels, also while the frame moves (at 2x it moves in half-pixel steps).
    /// </summary>
    public static RectD SnapToOutput(RectD area, int screenW, int screenH, int outW, int outH)
    {
        double k = outW / Math.Max(1, area.W), n = Math.Round(k);
        if (n < 1 || Math.Abs(area.W * n - outW) > 0.1 || Math.Abs(area.H * n - outH) > 0.1) return area;
        double w = outW / n, h = outH / n;
        if (w > screenW || h > screenH) return area;
        return new RectD(Math.Clamp(Math.Round(area.X * n) / n, 0, screenW - w), Math.Clamp(Math.Round(area.Y * n) / n, 0, screenH - h), w, h);
    }

    /// <summary>Frame size after applying an extra zoom factor (smaller frame = more zoom), ratio exact.</summary>
    public static (int w, int h) ZoomCrop(int baseW, int baseH, double zoomFactor, AspectRatio aspect)
    {
        zoomFactor = Math.Max(1.0, zoomFactor);
        var (uw, _) = aspect.Unit;
        int units = Math.Max(1, (int)Math.Round(baseW / zoomFactor / uw));
        return FromUnits(aspect, units);
    }
}
