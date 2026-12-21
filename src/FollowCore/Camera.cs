namespace FollowCore;

/// <summary>Rectangle with sub-pixel precision, in screen pixels.</summary>
public readonly record struct RectD(double X, double Y, double W, double H)
{
    public double CenterX => X + W / 2;
    public double CenterY => Y + H / 2;
    public bool Contains(double px, double py) => px >= X && py >= Y && px < X + W && py < Y + H;
    public static RectD Lerp(RectD a, RectD b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.W + (b.W - a.W) * t, a.H + (b.H - a.H) * t);
}

/// <summary>
/// The virtual camera shared by live recording and the editor.
///
/// The frame holds perfectly still while the cursor works inside it and only
/// moves when the cursor enters a margin at the edge (dead-zone follow), so
/// that much of the picture always lies ahead of the mouse.
/// Hand tremor is filtered out before it can move the frame. While the mouse
/// pushes the frame, the frame aims ahead by the distance its own smoothing
/// lags behind, so the margin stays the same while the mouse moves; when the
/// mouse stops, the frame glides to a stop instead of halting or turning back.
/// Movement is a critically damped spring driven by real elapsed time, so it
/// looks identical at 20, 30 and 60 fps and after a dropped frame.
/// </summary>
public sealed class CameraRig(int screenW, int screenH)
{
    private double baseX, baseY, zoomX, zoomY, cx, cy, w, vx, vy, vw, bvx, bvy, lastZoom = 1;
    private bool ready;
    private Steady sx, sy;
    private double prevCursorX, prevCursorY;

    /// <summary>Default <see cref="EdgeMargin"/>, and the range offered to the user.</summary>
    public const double DefaultMargin = 0.25, MinMargin = 0.05, MaxMargin = 0.40;
    /// <summary>Outer part of the frame (fraction) where the cursor starts pushing the camera, so that what lies ahead stays in view.</summary>
    public double EdgeMargin { get; set; } = DefaultMargin;
    /// <summary>Even when the mouse moves faster than the camera, it stays this many pixels inside the left or top side…</summary>
    public double EdgeNear { get; set; } = 2;
    /// <summary>…and this many inside the right or bottom side, where the arrow itself needs room.</summary>
    public double EdgeFar { get; set; } = 20;
    /// <summary>Frame movement time offered to the user: default and range, in seconds.
    /// Larger is calmer/slower. The pre-3.2.1 fixed value was 0.22 s, which chased
    /// the mouse almost instantly; 0.38 s keeps teaching attention on the content
    /// and stops the encoder spending its bitrate on whole-screen motion.</summary>
    public const double DefaultPanSeconds = 0.38, MinPanSeconds = 0.15, MaxPanSeconds = 0.70;
    public static double ClampPanSeconds(double seconds) =>
        double.IsFinite(seconds) ? Math.Clamp(seconds, MinPanSeconds, MaxPanSeconds) : DefaultPanSeconds;
    /// <summary>Approximate seconds the camera needs to reach a new position.</summary>
    public double PanTime { get; set; } = DefaultPanSeconds;
    /// <summary>When set, the frame stays inside this part of the screen if it fits (a chosen program's window).</summary>
    public RectD? Area { get; set; }
    public double ZoomTime { get; set; } = 0.28;

    /// <param name="baseW">Frame width before zoom.</param>
    /// <param name="aspect">Output width / height; the returned frame always has exactly this ratio.</param>
    /// <param name="zoom">Target zoom (1 = the base frame).</param>
    /// <param name="focus">When set, the camera is locked on this point instead of following the cursor.</param>
    /// <summary>Current frame speed in px/s (for settle detection / diagnostics).</summary>
    public double Speed => Math.Sqrt(vx * vx + vy * vy);

    public RectD Step(double dt, double baseW, double aspect, double zoom, double cursorX, double cursorY,
        (double X, double Y)? focus = null)
    {
        // Fixed-substep integration (3.3.1 smoothness): the capture loop's dt
        // jitters by several ms (polling + Sleep), and feeding that jitter
        // straight into the spring and the 1€ filter made the frame step
        // uneven from frame to frame even for a perfectly steady mouse.
        // Integrate in fixed 240 Hz substeps, interpolating the cursor
        // between the previous and current sample, so loop timing noise no
        // longer bends the camera path.
        if (!ready || dt <= 0) { var r = StepOnce(dt, baseW, aspect, zoom, cursorX, cursorY, focus); prevCursorX = cursorX; prevCursorY = cursorY; return r; }
        dt = Math.Min(dt, 0.25);
        int n = Math.Max(1, (int)Math.Ceiling(dt * 240));
        double h = dt / n;
        RectD result = default;
        for (int i = 1; i <= n; i++)
        {
            double f = (double)i / n;
            result = StepOnce(h, baseW, aspect, zoom,
                prevCursorX + (cursorX - prevCursorX) * f,
                prevCursorY + (cursorY - prevCursorY) * f, focus);
        }
        prevCursorX = cursorX; prevCursorY = cursorY;

        // Settle onto whole pixels (3.3.1, fixed 3.4.0): run once per frame after the
        // 240 Hz substep loop using total dt, and only sync baseX/baseY once snapped,
        // so it never fights mid-glide substeps.
        if (dt > 0 && focus == null && zoom <= 1.001
            && Math.Abs(w - Math.Round(w)) < 0.01 && Math.Abs(w / aspect - Math.Round(w / aspect)) < 0.01
            && Math.Abs(vx) < 18 && Math.Abs(vy) < 18
            && Math.Abs(sx.Speed) < 25 && Math.Abs(sy.Speed) < 25
            && Math.Abs(cx - lastTx) < 2.0 && Math.Abs(cy - lastTy) < 2.0
            && Math.Abs(Follow(cx, sx.Pos, w) - cx) < 0.01 && Math.Abs(Follow(cy, sy.Pos, w / aspect) - cy) < 0.01)
        {
            double snapX = Math.Round(cx - w / 2) + w / 2, snapY = Math.Round(cy - w / aspect / 2) + w / aspect / 2;
            double k = 1 - Math.Exp(-dt / 0.035);
            cx += (snapX - cx) * k; cy += (snapY - cy) * k;
            if (Math.Abs(snapX - cx) < 0.05) { cx = snapX; vx = 0; baseX = cx; bvx = 0; }
            if (Math.Abs(snapY - cy) < 0.05) { cy = snapY; vy = 0; baseY = cy; bvy = 0; }
            double cw = Math.Min(w, Math.Min(screenW, screenH * aspect)), ch = cw / aspect;
            result = new RectD(Math.Clamp(cx - cw / 2, 0, Math.Max(0, screenW - cw)),
                Math.Clamp(cy - ch / 2, 0, Math.Max(0, screenH - ch)), cw, ch);
        }
        return result;
    }

    private double lastTx, lastTy;

    private RectD StepOnce(double dt, double baseW, double aspect, double zoom, double cursorX, double cursorY,
        (double X, double Y)? focus = null)
    {
        zoom = Math.Max(1, zoom);
        baseW = Math.Min(baseW, Math.Min(screenW, screenH * aspect));
        double targetW = baseW / zoom, targetH = targetW / aspect;
        cursorX = Math.Clamp(cursorX, 0, screenW - 1);
        cursorY = Math.Clamp(cursorY, 0, screenH - 1);

        bool first = !ready;
        if (first) { baseX = zoomX = cursorX; baseY = zoomY = cursorY; sx = new(cursorX); sy = new(cursorY); }
        else { sx.Add(cursorX, dt); sy.Add(cursorY, dt); }
        // The normal frame keeps its own place during a zoom, so that it is still there afterwards.
        double baseH = baseW / aspect;
        double nx = ClampX(Follow(baseX, sx.Pos, baseW), baseW), ny = ClampY(Follow(baseY, sy.Pos, baseH), baseH);
        if (!first && dt > 0) { double a = 1 - Math.Exp(-dt / 0.06); bvx += a * ((nx - baseX) / dt - bvx); bvy += a * ((ny - baseY) / dt - bvy); }
        (baseX, baseY) = (nx, ny);
        // While the mouse pushes the frame, aim ahead by most of what the frame lags behind; the glide
        // below covers the rest when the mouse stops, so the margin is about the same moving and resting.
        // A calmer (larger) pan time lags more behind a moving mouse, so aim a
        // little further ahead to keep the same room in front of it while moving:
        // 0.75 at the old 0.22 s, about 0.86 at the 0.38 s default. The glide
        // distance below stays at the tuned scale so the resting margin is unchanged.
        double Ahead = PanTime <= 0.22 ? 0.75 : Math.Min(0.90, 0.75 + 0.25 * (1 - 0.22 / PanTime));
        double leadPan = Math.Min(PanTime, 0.50);
        double tx = ClampX(baseX + Math.Clamp(bvx * leadPan * Ahead, -baseW * 0.25, baseW * 0.25), baseW);
        double ty = ClampY(baseY + Math.Clamp(bvy * leadPan * Ahead, -baseH * 0.25, baseH * 0.25), baseH);
        bool following = focus == null && zoom <= 1.001 && lastZoom <= 1.001 && !first && dt > 0;
        if (following)
        {
            // When the mouse stops, the frame glides to rest where it would naturally stop, as long as the margin still holds there.
            if (Glide(ref baseX, ref bvx, cx, vx, tx, sx.Pos, baseW, true)) tx = baseX;
            if (Glide(ref baseY, ref bvy, cy, vy, ty, sy.Pos, baseH, false)) ty = baseY;
        }
        if (focus is { } f) (tx, ty) = (f.X, f.Y);
        else if (zoom > 1.001)
        {
            // Zooming in brings the point of interest to the middle of the frame.
            if (zoom > lastZoom + 0.01) { zoomX = sx.Pos; zoomY = sy.Pos; }
            (tx, ty) = (zoomX, zoomY) = (Follow(zoomX, sx.Pos, targetW), Follow(zoomY, sy.Pos, targetH));
        }
        lastZoom = zoom;
        tx = ClampX(tx, targetW);
        ty = ClampY(ty, targetH);

        if (first) { cx = tx; cy = ty; w = targetW; vx = vy = vw = 0; ready = true; }
        else if (dt > 0)
        {
            w = Damp(w, targetW, ref vw, ZoomTime, dt);
            cx = Damp(cx, tx, ref vx, PanTime, dt);
            cy = Damp(cy, ty, ref vy, PanTime, dt);
            if (focus == null && (Area is not { } area || area.Contains(cursorX, cursorY)))
            {
                // However fast the mouse moves, the cursor never leaves the picture (outside the chosen window it is not shown).
                double px = Push(cx, cursorX, w), py = Push(cy, cursorY, w / aspect);
                // Soft push (3.3.1): zeroing the spring velocity here caused a
                // stop/start jerk whenever a fast mouse hit the edge. Keep the
                // forward velocity; only cancel the component fighting the push.
                if (px != cx) { if ((px - cx) * vx < 0) vx = 0; cx = px; }
                if (py != cy) { if ((py - cy) * vy < 0) vy = 0; cy = py; }
            }
        }
        // A spring that has arrived stops completely: a still camera encodes smaller and never shimmers.
        if (Math.Abs(w - targetW) < 0.05 && Math.Abs(vw) < 1) { w = targetW; vw = 0; }
        if (Math.Abs(cx - tx) < 0.05 && Math.Abs(vx) < 1) { cx = tx; vx = 0; }
        if (Math.Abs(cy - ty) < 0.05 && Math.Abs(vy) < 1) { cy = ty; vy = 0; }

        lastTx = tx; lastTy = ty;

        double cw = Math.Min(w, Math.Min(screenW, screenH * aspect)), ch = cw / aspect;
        double x = Math.Clamp(cx - cw / 2, 0, Math.Max(0, screenW - cw));
        double y = Math.Clamp(cy - ch / 2, 0, Math.Max(0, screenH - ch));
        return new RectD(x, y, cw, ch);
    }

    /// <summary>Where the camera goes: the cursor pushes the frame once it is in the outer margin.</summary>
    private double Follow(double centre, double cursor, double size)
    {
        double m = size * Math.Clamp(EdgeMargin, 0, 0.45); return Math.Clamp(centre, cursor - size / 2 + m, cursor + size / 2 - m);
    }

    /// <summary>
    /// A moving frame whose target falls behind the point where it would come to rest
    /// takes that point as its place instead, so it slows down smoothly and never turns back.
    /// </summary>
    private bool Glide(ref double place, ref double placeSpeed, double centre, double speed, double target, double cursor, double size, bool horizontal)
    {
        if (Math.Abs(speed) < 1) return false;
        // Glide distance likewise stays at the tuned 0.22 s scale, so a calmer
        // pan time slows the approach without moving where the frame rests.
        double rest = horizontal ? ClampX(centre + speed * Math.Min(PanTime, 0.10) / 2, size) : ClampY(centre + speed * Math.Min(PanTime, 0.10) / 2, size);
        if ((rest - target) * Math.Sign(speed) <= 0 || Follow(rest, cursor, size) != rest) return false;
        place = rest; placeSpeed = 0; return true;
    }

    /// <summary>
    /// Cursor position without hand tremor, and its speed: the 1€ filter.
    /// A resting or slow hand is smoothed strongly; a fast move gets almost no delay.
    /// </summary>
    private struct Steady(double start)
    {
        private const double MinCutoff = 1.0, Beta = 0.02, SpeedCutoff = 1.2; // Hz, Hz per px/s, Hz
        private double raw = start;
        public double Pos = start, Speed = 0;

        public void Add(double value, double dt)
        {
            if (dt <= 0) return;
            dt = Math.Min(dt, 0.25);
            Speed += Alpha(SpeedCutoff, dt) * ((value - raw) / dt - Speed);
            raw = value;
            Pos += Alpha(MinCutoff + Beta * Math.Abs(Speed), dt) * (value - Pos);
        }

        private static double Alpha(double cutoff, double dt) => 1 / (1 + 1 / (2 * Math.PI * cutoff * dt));
    }

    /// <summary>Centre of a frame side of this length after the cursor has pushed it at the very edge.</summary>
    private double Push(double centre, double cursor, double size) =>
        Math.Clamp(centre, cursor - size / 2 + Math.Min(EdgeFar, size * 0.1), cursor + size / 2 - Math.Min(EdgeNear, size * 0.1));

    private static double ClampCenter(double c, double size, double full) =>
        size >= full ? full / 2 : Math.Clamp(c, size / 2, full - size / 2);

    /// <summary>Keeps the frame on the screen, and inside <see cref="Area"/> as far as it fits there.</summary>
    private double ClampX(double c, double size) => Keep(ClampCenter(c, size, screenW), size, Area is { } a ? (a.X, a.X + a.W) : null, screenW);
    private double ClampY(double c, double size) => Keep(ClampCenter(c, size, screenH), size, Area is { } a ? (a.Y, a.Y + a.H) : null, screenH);
    private static double Keep(double c, double size, (double Lo, double Hi)? area, double full)
    {
        if (area is not { } r || r.Hi - r.Lo < 1) return c;
        double lo = Math.Max(0, r.Lo), hi = Math.Min(full, r.Hi);
        if (hi - lo < 1) return c;
        c = size >= hi - lo ? (lo + hi) / 2 : Math.Clamp(c, lo + size / 2, hi - size / 2);
        return ClampCenter(c, size, full);
    }

    /// <summary>Critically damped spring, stable for any time step.</summary>
    private static double Damp(double current, double target, ref double velocity, double smoothTime, double dt)
    {
        double omega = 2 / Math.Max(0.0001, smoothTime), x = omega * dt;
        double decay = 1 / (1 + x + 0.48 * x * x + 0.235 * x * x * x);
        double change = current - target, temp = (velocity + omega * change) * dt;
        velocity = (velocity - omega * temp) * decay;
        double result = target + (change + temp) * decay;
        if (target > current == result > target) { result = target; velocity = 0; }
        return result;
    }
}

/// <summary>
/// The camera for a finished recording: every position is known in advance, so
/// the camera starts moving slightly before the cursor gets there.
/// </summary>
public sealed class CameraPath
{
    private const double Hz = 60;
    private readonly RectD[] frames;

    public CameraPath(RecordedEvents events, int screenW, int screenH, double duration, AspectRatio aspect,
        double frameScale, IReadOnlyList<ZoomRegion> zooms, bool follow, double lookahead = 0.1,
        double smoothness = 1, double edgeMargin = CameraRig.DefaultMargin, double panSeconds = 0,
        (int W, int H)? exactBaseSize = null)
    {
        int count = Math.Max(1, (int)Math.Ceiling(duration * Hz) + 1);
        frames = new RectD[count];
        double camAspect = exactBaseSize is { } eb ? eb.W / (double)eb.H : aspect.Value;
        double baseW = exactBaseSize is { } eb2
            ? eb2.W * Math.Clamp(frameScale, 0.1, 1)
            : Math.Min(screenW, screenH * aspect.Value) * Math.Clamp(frameScale, 0.1, 1);
        // panSeconds is the frame movement time the recording was made with (3.2.1+);
        // 0 means an older project, which keeps the old 0.22 s base. The editor's
        // smoothness slider scales whichever base applies, capped so high calmness ×
        // high smoothness never stalls the camera.
        double panBase = panSeconds > 0 ? CameraRig.ClampPanSeconds(panSeconds) : 0.22;
        double effectivePan = Math.Clamp(panBase * smoothness, 0.08, 1.20);
        var rig = new CameraRig(screenW, screenH) { PanTime = effectivePan, ZoomTime = 0.3 * smoothness, EdgeMargin = edgeMargin };
        var ordered = zooms.OrderBy(z => z.Start).ToArray();
        int zi = 0;
        for (int i = 0; i < count; i++)
        {
            double t = i / Hz;
            while (zi < ordered.Length && ordered[zi].End <= t) zi++;
            var zone = zi < ordered.Length && ordered[zi].Start <= t ? ordered[zi] : null;
            (double X, double Y) cursor = follow ? events.PositionAt(t + lookahead) : (screenW / 2.0, screenH / 2.0);
            if (!follow && zone != null) cursor = events.PositionAt(t + lookahead);
            (double, double)? focus = zone is { FocusX: { } fx, FocusY: { } fy } ? (fx, fy) : null;
            frames[i] = rig.Step(1 / Hz, baseW, camAspect, zone?.Factor ?? 1, cursor.X, cursor.Y,
                focus ?? (!follow && zone == null ? cursor : null));
        }
    }

    public RectD At(double t)
    {
        double p = Math.Clamp(t * Hz, 0, frames.Length - 1);
        int i = (int)p;
        return i + 1 < frames.Length ? RectD.Lerp(frames[i], frames[i + 1], p - i) : frames[i];
    }
}

public static class AutoZoom
{
    /// <summary>Seconds a zoom stays after the last click, unless the user chooses another time.</summary>
    public const double Seconds = 1.5;

    /// <summary>One zoom region per burst of clicks, starting just before the first click.</summary>
    /// <param name="hold">Seconds the zoom stays after a click.</param>
    public static List<ZoomRegion> FromClicks(IEnumerable<ClickSample> clicks, double duration, double factor,
        double hold = Seconds, double lead = 0.45, double joinGap = 0.5)
    {
        var zones = new List<ZoomRegion>();
        foreach (var click in clicks.OrderBy(c => c.T))
        {
            double start = Math.Max(0, click.T - lead), end = Math.Min(duration, click.T + hold);
            if (end - start < 0.3) continue;
            if (zones.Count > 0 && start - zones[^1].End < joinGap) zones[^1].End = Math.Max(zones[^1].End, end);
            else zones.Add(new ZoomRegion { Start = start, End = end, Factor = factor });
        }
        return zones;
    }

    /// <summary>Zooms made with the shortcut during the recording win over automatic ones at the same time.</summary>
    public static List<ZoomRegion> Combine(IEnumerable<ZoomRegion> automatic, IEnumerable<ZoomRegion> byHand, double duration)
    {
        var hand = byHand.Select(z => { var c = z.Clone(); c.End = Math.Min(c.End, duration); return c; }).Where(z => z.End - z.Start >= 0.3).ToList();
        return [.. automatic.Where(a => !hand.Any(h => a.Start < h.End && h.Start < a.End)).Concat(hand).OrderBy(z => z.Start)];
    }
}
