using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using FollowCore;

namespace FollowRecorder.Engine;

enum RecordMode { Video, Project }

sealed class RecorderOptions
{
    public RecordMode Mode = RecordMode.Video;
    /// <summary>Final .mp4 file, or the project folder in project mode.</summary>
    public required string Target;
    public required Rectangle Monitor;
    public AspectRatio Aspect = new(9, 16);
    public Size Output = new(1080, 1920);
    public double FrameScale = 1;
    public bool Follow = true;
    public int Fps = 30;
    public VideoCodec Codec = VideoCodec.H264;
    public int Quality = 1;
    /// <summary>Native 1:1 selected: unzoomed crop must equal output pixels exactly.</summary>
    public bool NativePixels;
    public bool UseMicrophone = true, UseSystem;
    public string? MicrophoneId;
    public double MicVolume = 1, SystemVolume = 0.8, SystemOffset;
    public bool CleanVoice, AutoLevel;
    public bool Cursor = true, Halo, Ripple = true, Keys, AutoZoom;
    public bool SmoothCursor = true, TactileKeys = true;
    public double CursorScale = 1, ZoomFactor = 1.6, ZoomSeconds = FollowCore.AutoZoom.Seconds, EdgeMargin = CameraRig.DefaultMargin;
    /// <summary>Frame movement time in seconds; larger is calmer (0.38 default, 0.22 was pre-3.2.1).</summary>
    public double FramePanSeconds = CameraRig.DefaultPanSeconds;
    public bool UseWebcam; public string? WebcamLink; public WebcamStyle WebcamStyle = new();
    public StudioCanvasStyle Canvas = new();
    public WatermarkStyle Watermark = new();
    public bool AllowDuplication = true, AllowHardwareEncoder = true, CrispPan;
    /// <summary>Only this program is shown; everything else on the screen is hidden.</summary>
    public AppSource? App; public HideStyle Hide = HideStyle.Blur; public AwayAction Away = AwayAction.Pause; public bool HideCursorOutside = true;
    /// <summary>Fixed custom region to record, in pixels relative to the monitor's top-left
    /// corner; null (the default) is the existing mouse-follow / whole-screen behaviour,
    /// unchanged. When set, the crop never moves and click-zoom is a no-op.</summary>
    public CustomRegion? Region;
}

sealed record RecordingResult(string Path, bool IsProject, double Duration, int Frames, int Dropped, string Details, string? Warning, long Bytes = 0);

/// <summary>
/// Records one monitor. Picture, sound, cursor and clicks are all stamped with the same RecordingClock.
///  - Video mode: the follow frame, effects and webcam are drawn live into a finished MP4.
///  - Project mode: the whole monitor, microphone, system sound, webcam and cursor are kept
///    separately so framing, zoom and cuts can be decided later in the editor.
/// </summary>
sealed class Recorder : IDisposable
{
    private readonly RecorderOptions opt;
    private readonly RecordingClock clock = new();
    private readonly ConcurrentQueue<string> warnings = new();
    private Gpu? gpu; private ScreenSource? screen; private Compositor? compositor; private CursorLibrary? cursors;
    private VideoFileWriter? writer, camWriter; private TexturePool? pool, camPool; private Webcam? webcam;
    /// <summary>4.0: the lossless screen master of a project (null in Video mode).</summary>
    private MasterWriter? master;
    /// <summary>Highest rate the master samples the screen at; frames are only written when the screen changed.</summary>
    public const int MasterFps = 60;
    private AudioInput? mic, system; private InputHooks? hooks; private WavWriter? micWav, systemWav;
    private RecordingProject? project; private string temp = "";
    private volatile Exception? fatal;
    private double frameScale; private volatile float micPeak, systemPeak; private int dropped;
    private RectD crop; private Size output;
    /// <summary>The normalized custom region actually recorded, or null in follow mode. Set in Prepare.</summary>
    private CustomRegion? region;
    private RectD RegionRect => region is { } r ? new RectD(r.X, r.Y, r.W, r.H) : default;
    private volatile bool zoom, paused, started, away, micMuted; private double autoZoomUntil = -1;
    private Vortice.Direct2D1.ID2D1Bitmap? watermarkBitmap;
    private AppMask? mask; private AppView appView = AppView.Nothing; private List<RectD> shown = []; private long measuredAt, awaySince = -1;
    private volatile RectD[]? visibleNow; private volatile bool appForeground = true;
    private readonly object gate = new();

    public Recorder(RecorderOptions options) { opt = options; frameScale = options.FrameScale; }

    public double Elapsed => clock.Seconds;
    public int Dropped => Volatile.Read(ref dropped);
    /// <summary>Loudest moment since the last call, for the level meters.</summary>
    public double TakeMicPeak() { float v = micPeak; micPeak = 0; return v; }
    public double TakeSystemPeak() { float v = systemPeak; systemPeak = 0; return v; }
    private readonly List<ZoomRegion> zoomsByHand = [];
    /// <summary>The zoom shortcut. It stays on until it is switched off; in a project it becomes a zoom on the timeline.</summary>
    public bool Zoom
    {
        get => zoom;
        set
        {
            if (opt.Region != null) return; // fixed custom region: zoom is a clear no-op, the crop never moves
            if (value == zoom) return; zoom = value; Volatile.Write(ref autoZoomUntil, -1); if (!ProjectMode || !started) return;
            lock (zoomsByHand) { if (value) zoomsByHand.Add(new ZoomRegion { Start = clock.Seconds, End = double.MaxValue, Factor = opt.ZoomFactor }); else if (zoomsByHand.Count > 0) zoomsByHand[^1].End = clock.Seconds; }
        }
    }
    public bool Paused { get => paused; set { paused = value; ApplyClock(); } }
    public bool MicMuted { get => micMuted; set => micMuted = value; }
    public void AddBookmark(string label = "")
    {
        if (!ProjectMode || !started || project == null) return;
        lock (project.Events.Bookmarks)
            project.Events.Bookmarks.Add(new BookmarkSample(clock.Seconds, string.IsNullOrWhiteSpace(label) ? $"Bookmark {project.Events.Bookmarks.Count + 1}" : label));
    }
    /// <summary>The chosen program is minimized or covered.</summary>
    public bool AppAway => away;
    /// <summary>The recording waits while the chosen program is away.</summary>
    public bool WaitingForApp => away && opt.Away == AwayAction.Pause;
    private void ApplyClock() { if (!started) return; if (paused || WaitingForApp) clock.Stop(); else clock.Start(); }
    public double FrameScale { get => Volatile.Read(ref frameScale); set => Volatile.Write(ref frameScale, Math.Clamp(value, 0.15, 1)); }
    /// <summary>Recorded area in screen coordinates, for the frame shown to the user.</summary>
    public Rectangle CurrentCrop
    {
        get { RectD c; lock (gate) c = crop; return ScreenRect(c); }
    }
    /// <summary>
    /// The frame for the on-screen outline, advanced to this very moment. The capture crop only changes once per
    /// video frame (33 ms at 30 fps), while the outline is redrawn every display refresh, so it is
    /// extrapolated from the last two crops (at most one frame ahead) and moves evenly.
    /// </summary>
    public Rectangle SmoothCrop
    {
        get
        {
            RectD c, p; double at, prevAt; lock (gate) { c = crop; p = prevCrop; at = cropAt; prevAt = prevCropAt; }
            double span = at - prevAt, now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            if (prevAt > 0 && span > 0.001 && span < 0.25)
            {
                double k = Math.Clamp((now - at) / span, 0, 1);
                c = new RectD(c.X + (c.X - p.X) * k, c.Y + (c.Y - p.Y) * k, c.W + (c.W - p.W) * k, c.H + (c.H - p.H) * k);
            }
            return ScreenRect(c);
        }
    }
    /// <summary>Rounds the four edges, not the origin and size separately, so no edge jumps by a pixel while zooming.</summary>
    private Rectangle ScreenRect(RectD c)
    {
        int left = opt.Monitor.X + (int)Math.Round(c.X), top = opt.Monitor.Y + (int)Math.Round(c.Y);
        int right = opt.Monitor.X + (int)Math.Round(c.X + c.W), bottom = opt.Monitor.Y + (int)Math.Round(c.Y + c.H);
        return new Rectangle(left, top, right - left, bottom - top);
    }
    private RectD prevCrop; private double cropAt, prevCropAt;
    private void SetCrop(RectD value)
    {
        double now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        lock (gate) { prevCrop = crop; prevCropAt = cropAt; crop = value; cropAt = now; }
    }
    public string TempPath => temp;
    public string EncoderName { get; private set; } = "";
    public string CaptureName => screen?.Method ?? "";
    public bool ProjectMode => opt.Mode == RecordMode.Project;

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    private static long FreeSpace(string path) => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;

    /// <summary>Open every device before the countdown ends, so recording starts exactly on time.</summary>
    public void Prepare()
    {
        if (FreeSpace(opt.Target) < 1_000_000_000) throw new IOException(Loc.T("Less than 1 GB is free on the recording drive. Free some space or choose another folder.", "المساحة المتاحة على قرص التسجيل أقل من 1 جيجابايت. أخلِ بعض المساحة أو اختر مجلدًا آخر."));
        gpu = Gpu.ForMonitor(opt.Monitor);
        screen = new ScreenSource(gpu, opt.Monitor, opt.AllowDuplication);
        compositor = new Compositor(gpu);
        bool sound = opt.UseMicrophone || opt.UseSystem;
        output = opt.Output;
        // Custom region: clamped/evened against this monitor once, then fixed for the whole
        // recording. Null keeps every existing follow/whole-screen path exactly as before.
        region = opt.Region?.Normalized(opt.Monitor.Width, opt.Monitor.Height);
        if (region != null) SetCrop(RegionRect); // the on-screen frame shows the region from the start
        if (ProjectMode)
        {
            // 4.0: the exact pixels of the monitor (or of the custom region), 1:1 at any size: the
            // lossless master has no encoder size limit, so a 5120x1440 screen is no longer reduced.
            var (pw, ph) = region != null ? (region.W, region.H) : (opt.Monitor.Width, opt.Monitor.Height);
            output = new Size(pw, ph);
            Directory.CreateDirectory(opt.Target);
            project = new RecordingProject
            {
                Folder = opt.Target, Name = Path.GetFileNameWithoutExtension(opt.Target),
                Width = region?.W ?? opt.Monitor.Width, Height = region?.H ?? opt.Monitor.Height,
                Fps = opt.Fps, ScreenFile = ScreenMaster.DefaultFileName,
                MicFile = opt.UseMicrophone ? "microphone.wav" : null, SystemFile = opt.UseSystem ? "system.wav" : null
            };
            var e = project.Edit;
            // A region project holds only the region, so it opens in the editor as the full
            // fixed frame (follow can still be switched on there); cursor events below are
            // stored relative to the region origin so preview/export line up with the picture.
            (e.AspectW, e.AspectH, e.Follow, e.FrameScale) = region != null
                ? (region.W, region.H, false, opt.FrameScale)
                : (opt.Aspect.W, opt.Aspect.H, opt.Follow, opt.FrameScale);
            (e.EdgeMargin, e.FramePanSeconds, e.CrispPan) = (opt.EdgeMargin, CameraRig.ClampPanSeconds(opt.FramePanSeconds), opt.CrispPan);
            (e.ShowCursor, e.Halo, e.Ripple, e.Keys, e.CursorScale) = (opt.Cursor, opt.Halo, opt.Ripple, opt.Keys, opt.CursorScale);
            (e.SmoothCursor, e.TactileKeys) = (opt.SmoothCursor, opt.TactileKeys);
            (e.MicVolume, e.SystemVolume, e.CleanVoice, e.Webcam) = (opt.MicVolume, opt.SystemVolume, opt.CleanVoice, opt.WebcamStyle.Clone());
            e.Canvas = opt.Canvas.Clone();
            e.Watermark = opt.Watermark.Clone();
            temp = project.PathOf(project.ScreenFile);
            cursors = new CursorLibrary(null, opt.Target); project.CursorShapes = cursors.Shapes;
            project.Save();
        }
        else
        {
            // Native 1:1 in a custom region means the output is the region itself,
            // pixel-for-pixel (only capped at the encoder's 4096 limit). Any other
            // chosen output size is kept and the fixed crop is scaled to it as usual.
            if (region != null && opt.NativePixels)
            {
                var (rw, rh) = VideoFormats.ProjectCaptureSize(region.W, region.H);
                output = new Size(rw, rh);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(opt.Target))!);
            temp = opt.Target + ".recording.mp4"; cursors = new CursorLibrary(gpu, null);
        }
        AppLog.Write($"Capture {opt.Monitor.Width}x{opt.Monitor.Height} -> {output.Width}x{output.Height}@{opt.Fps}; mode={opt.Mode}, native={opt.NativePixels}, frame={opt.FrameScale:0.##}, studio={opt.Canvas.Background}, hardwareEncoderAllowed={opt.AllowHardwareEncoder}" + (region != null ? $", region={region.X},{region.Y} {region.W}x{region.H}" : ""));
        Recovery.Begin(temp, opt.Target, ProjectMode);
        if (ProjectMode)
        {
            master = new MasterWriter(gpu, temp, output.Width, output.Height);
            EncoderName = master.Description;
        }
        else
        {
            writer = VideoFileWriter.Create(gpu, temp, output.Width, output.Height, opt.Fps, opt.Codec,
                VideoFileWriter.Bitrate(output.Width, output.Height, opt.Fps, opt.Codec, opt.Quality),
                sound, fragmented: true, keyframeSeconds: VideoFormats.KeyframeSeconds(opt.Quality), opt.AllowHardwareEncoder, opt.Quality, realTime: true);
            EncoderName = writer.Description;
        }
        pool = new TexturePool(gpu, output.Width, output.Height);
        if (opt.UseMicrophone) mic = new AudioInput(false, opt.MicrophoneId, clock);
        if (opt.UseSystem) system = new AudioInput(true, null, clock) { Offset = opt.SystemOffset };
        if (ProjectMode && mic != null) micWav = new WavWriter(project!.PathOf(project.MicFile!), AudioInput.Rate, 1);
        if (ProjectMode && system != null) systemWav = new WavWriter(project!.PathOf(project.SystemFile!), AudioInput.Rate, 2);
        if (opt.UseWebcam) webcam = new Webcam(opt.WebcamLink);
        if (!ProjectMode && opt.Watermark.Visible && !string.IsNullOrWhiteSpace(opt.Watermark.ImagePath) && File.Exists(opt.Watermark.ImagePath))
        {
            try
            {
                using var raw = new Bitmap(opt.Watermark.ImagePath);
                using var p = new Bitmap(raw.Width, raw.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(p)) g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
                watermarkBitmap = Compositor.Upload(gpu, p);
            }
            catch (Exception ex) { AppLog.Write("Live watermark: " + ex.Message); }
        }
        if (ProjectMode || opt.Ripple || opt.Keys || opt.AutoZoom) hooks = new InputHooks(clock, ProjectMode || opt.Keys);
        if (opt.App != null) { mask = new AppMask(opt.App, opt.Monitor); AppLog.Write($"Recording only '{opt.App.Exe}'{(opt.App.OnlyWindow ? " (one window)" : "")}, others {opt.Hide}, away {opt.Away}"); }
    }

    /// <summary>Where the chosen program can be seen; it pauses the recording while the program is away.</summary>
    private void Watch(bool first = false)
    {
        long now = Environment.TickCount64; if (!first && now - measuredAt < 15) return; measuredAt = now;
        var v = mask!.Measure();
        // A window that has only just appeared or gone may not match the screen picture yet: hide it in both cases.
        shown = first ? v.Visible : Regions.Intersect(appView.Visible, v.Visible); appView = v;
        if (v.Away) { if (awaySince < 0) awaySince = now; } else awaySince = -1;
        bool gone = awaySince >= 0 && (first || now - awaySince > 350);
        if (gone && opt.Away == AwayAction.Hide) shown = [];
        visibleNow = [.. shown]; appForeground = v.Foreground;
        if (gone != away) { away = gone; ApplyClock(); AppLog.Write(gone ? "The chosen program is away." : "The chosen program is back."); }
    }

    public RecordingResult Run(CancellationToken stop)
    {
        var queue = new BlockingCollection<(TexturePool.Frame Frame, double T)>(4);
        int written = 0;
        var writing = new Thread(() =>
        {
            foreach (var (frame, t) in queue.GetConsumingEnumerable())
                try { if (fatal == null) { writer!.WriteVideo(frame.Texture, t); Interlocked.Increment(ref written); } }
                catch (Exception e) { fatal ??= e; AppLog.Write("Writing failed: " + e); }
                finally { frame.Return(); }
        }) { IsBackground = true, Name = "FollowRecorder.Writer" };
        double end = -1; // set when the picture is complete; sound continues up to exactly there
        var sound = new Thread(() =>
        {
            try { PumpAudio(() => Volatile.Read(ref end)); }
            catch (Exception e) { fatal ??= e; AppLog.Write("Sound failed: " + e); }
        }) { IsBackground = true, Name = "FollowRecorder.Sound", Priority = ThreadPriority.AboveNormal };
        var events = ProjectMode
            ? new Thread(() => SampleCursor(() => Volatile.Read(ref end) >= 0)) { IsBackground = true, Name = "FollowRecorder.Cursor" } : null;
        // 4.0: the camera is encoded on its own thread, so it never delays the screen capture.
        var camera = ProjectMode && webcam != null
            ? new Thread(() => CameraLoop(() => Volatile.Read(ref end) >= 0)) { IsBackground = true, Name = "FollowRecorder.Camera" } : null;

        int last = -1;
        timeBeginPeriod(1);
        try
        {
            // The first frame must show the desktop, not black.
            for (int i = 0; i < 100 && !screen!.HasPicture; i++) { screen.Update(); if (!screen.HasPicture) Thread.Sleep(10); }
            if (mask != null) Watch(true);
            started = true; ApplyClock();
            writing.Start(); sound.Start(); events?.Start(); camera?.Start();
            if (ProjectMode) MasterLoop(stop, ref last); else CaptureLoop(stop, queue, ref last);
        }
        catch (Exception e) { fatal ??= e; AppLog.Write("Recording stopped by an error: " + e); }
        finally
        {
            timeEndPeriod(1);
            Volatile.Write(ref end, (last + 1) / (double)opt.Fps);
            queue.CompleteAdding();
            if (writing.IsAlive && !writing.Join(60_000)) fatal ??= new TimeoutException("The encoder stopped responding.");
            if (sound.IsAlive) sound.Join(10_000);
            if (events?.IsAlive == true) events.Join(3_000);
            if (camera?.IsAlive == true) camera.Join(5_000);
            clock.Stop();
        }
        return Complete(last + 1, Volatile.Read(ref written));
    }

    private void CaptureLoop(CancellationToken stop, BlockingCollection<(TexturePool.Frame, double)> queue, ref int last)
    {
        int fps = opt.Fps; double lastT = 0; long diskCheck = Environment.TickCount64;
        using var track = ProjectMode ? null : new CursorTrack(clock); // 3.3.2: mouse position at each frame's own presentation time
        var rig = new CameraRig(opt.Monitor.Width, opt.Monitor.Height) { EdgeFar = opt.Cursor ? 14 * opt.CursorScale : 2, EdgeMargin = opt.EdgeMargin, PanTime = CameraRig.ClampPanSeconds(opt.FramePanSeconds) }; // room for the arrow itself
        var ripples = new List<RippleMark>(); string? key = null; double keyAt = -10;
        byte[] camPixels = []; long camSeen = 0; double camNext = 0;
        var whole = new RectD(0, 0, opt.Monitor.Width, opt.Monitor.Height);
        while (!stop.IsCancellationRequested && fatal == null)
        {
            if (mask != null) Watch();
            double t = clock.Seconds; int index = (int)(t * fps);
            if (index <= last) { Thread.Sleep(clock.Running ? 1 : 15); continue; }
            if (last >= 0 && index > last + 1) Interlocked.Add(ref dropped, index - last - 1);

            if (Environment.TickCount64 - diskCheck > 5000)
            {
                diskCheck = Environment.TickCount64;
                if (FreeSpace(temp) < 400_000_000) { warnings.Enqueue(Loc.T("The disk is almost full, so the recording was stopped and saved.", "أوشك القرص على الامتلاء، فأُوقف التسجيل وحُفظ.")); break; }
            }
            var frame = queue.Count >= queue.BoundedCapacity ? null : pool!.Rent();
            screen!.Update();
            if (frame == null) { Interlocked.Increment(ref dropped); last = index; continue; }

            if (ProjectMode)
            {
                var projectCrop = region != null ? RegionRect : whole;
                compositor!.Draw(frame.Target, output, new Scene { Screen = screen.Bitmap, ScreenSize = opt.Monitor.Size, Crop = projectCrop, Visible = mask != null ? shown : null, Hide = opt.Hide });
                if (webcam != null && t >= camNext && webcam.CopyLatest(ref camPixels, ref camSeen)) { camNext = t + 1 / 31.0; WriteWebcam(camPixels, t); }
                SetCrop(projectCrop);
            }
            else
            {
                var (position, handle) = CursorApi.Current();
                // Where the mouse was at exactly index / fps, not at the loop's jittered wake-up time (fractional, so it also moves evenly).
                var (px, py) = track != null ? track.At(index / (double)fps) : ((double)position.X, (double)position.Y);
                double mx = px - opt.Monitor.X, my = py - opt.Monitor.Y;
                var visible = mask != null ? shown : null;
                var samplePt = new Point((int)Math.Round(px), (int)Math.Round(py));
                // In a custom region the cursor is drawn only while it is inside the region.
                bool here = opt.Monitor.Contains(samplePt) && (region == null || RegionRect.Contains(mx, my))
                    && (visible == null || !opt.HideCursorOutside || Regions.Contains(visible, mx, my));
                while (hooks?.Clicks.TryDequeue(out var click) == true)
                {
                    if (!opt.Monitor.Contains(click.Position)) continue;
                    if (region != null && !RegionRect.Contains(click.Position.X - opt.Monitor.X, click.Position.Y - opt.Monitor.Y)) continue; // a click outside the region
                    if (visible != null && !Regions.Contains(visible, click.Position.X - opt.Monitor.X, click.Position.Y - opt.Monitor.Y)) continue; // a click in another program
                    // Age holds the click time here; it becomes a real age when drawn.
                    if (opt.Ripple) ripples.Add(new RippleMark(click.Position.X - opt.Monitor.X, click.Position.Y - opt.Monitor.Y, click.T, click.Right));
                    if (region == null && opt.AutoZoom && (!zoom || Volatile.Read(ref autoZoomUntil) >= 0)) { zoom = true; Volatile.Write(ref autoZoomUntil, click.T + opt.ZoomSeconds); }
                }
                while (hooks?.Keys.TryDequeue(out var k) == true) if (mask == null || appView.Foreground) { key = k.Label; keyAt = k.T; }
                double until = Volatile.Read(ref autoZoomUntil);
                if (until >= 0 && t > until) { zoom = false; Volatile.Write(ref autoZoomUntil, -1); }
                ripples.RemoveAll(r => t - r.Age > Compositor.RippleSeconds);

                // True Native 1:1 (3.2.0): when it fits the encoder limit, the
                // unzoomed 100% crop is exactly the output size, so the compositor
                // takes its pixel-for-pixel branch instead of a fractional rescale.
                bool exactNative = opt.Follow && opt.NativePixels && VideoFormats.NativeFits(opt.Monitor.Width, opt.Monitor.Height, opt.Aspect)
                    && output.Width <= opt.Monitor.Width && output.Height <= opt.Monitor.Height;
                double baseW = !opt.Follow ? opt.Monitor.Width
                    : (exactNative ? output.Width : Math.Min(opt.Monitor.Width, opt.Monitor.Height * opt.Aspect.Value)) * FrameScale;
                double aspect = !opt.Follow ? opt.Monitor.Width / (double)opt.Monitor.Height
                    : exactNative ? output.Width / (double)output.Height : opt.Aspect.Value;
                RectD area;
                if (region != null)
                {
                    // Fixed custom region: no follow, no zoom movement — the same
                    // whole-pixel crop every frame (1:1 when Native output matches it).
                    area = RegionRect;
                }
                else
                {
                    rig.Area = mask != null && !appView.Bounds.IsEmpty() ? appView.Bounds : null;
                    // Nominal frame dt (3.3.1 smoothness): frames are presented at
                    // index/fps, so integrate the camera with that fixed step, not
                    // the capture loop's jittered wake-up time (t - lastT varied
                    // by several ms and made every frame step uneven).
                    area = rig.Step(last < 0 ? 0 : (index - last) / (double)fps, baseW, aspect, zoom ? opt.ZoomFactor : 1, mx, my);
                    // 3.3.1 / 3.4.0: smooth sub-pixel panning by default (rig eases onto a whole
                    // pixel at rest). Users who prefer maximum moving text crispness can enable CrispPan.
                    if (opt.CrispPan && exactNative && opt.Canvas.Background == CanvasBackground.None)
                        area = VideoFormats.SnapNativeCrop(area, opt.Monitor.Width, opt.Monitor.Height, output.Width, output.Height);
                }
                SetCrop(area);
                compositor!.Draw(frame.Target, output, new Scene
                {
                    Screen = screen.Bitmap, ScreenSize = opt.Monitor.Size, Crop = area,
                    Cursor = opt.Cursor && here ? cursors!.Image(cursors.IdOf(handle)) : null,
                    CursorX = mx, CursorY = my, CursorScale = opt.CursorScale, Halo = opt.Halo,
                    Ripples = ripples.ConvertAll(r => r with { Age = t - r.Age }),
                    KeyLabel = opt.Keys && t - keyAt < 1.6 ? key : null, KeyOpacity = Math.Clamp((1.6 - (t - keyAt)) / 0.3, 0, 1),
                    TactileKeys = opt.TactileKeys,
                    Webcam = webcam?.Bitmap(gpu!), WebcamStyle = opt.WebcamStyle, ZoomLevel = region == null && zoom ? opt.ZoomFactor : 1.0,
                    Canvas = opt.Canvas,
                    WatermarkBitmap = watermarkBitmap, WatermarkStyle = opt.Watermark,
                    Visible = visible, Hide = opt.Hide
                });
            }
            queue.Add((frame, index / (double)fps));
            last = index; lastT = t;
        }
    }

    /// <summary>
    /// 4.0 project capture, the way screen recorders like Camtasia do it: the exact pixels, 1:1, a frame
    /// only when the screen changed (variable frame rate, up to <see cref="MasterFps"/>), stamped with
    /// the moment Windows showed it. The cursor is not in the picture; it is recorded apart (SampleCursor).
    /// </summary>
    private void MasterLoop(CancellationToken stop, ref int last)
    {
        double gap = 1.0 / MasterFps, written = -1; bool pending = true, refusedLast = false; long diskCheck = Environment.TickCount64;
        var area = region != null ? new Rectangle(region.X, region.Y, region.W, region.H) : new Rectangle(0, 0, opt.Monitor.Width, opt.Monitor.Height);
        var crop = region != null ? RegionRect : new RectD(0, 0, opt.Monitor.Width, opt.Monitor.Height);
        SetCrop(crop);
        while (!stop.IsCancellationRequested && fatal == null)
        {
            if (mask != null) Watch();
            double now = clock.Seconds;
            int wait = !clock.Running ? 15 : refusedLast ? 2 : pending ? (int)Math.Clamp(Math.Ceiling((written + gap - now) * 1000), 0, 15) : 15;
            if (screen!.Update(wait)) pending = true;
            if (mask != null) pending = true; // the visible part of the chosen program can change without a new desktop picture
            if (!clock.Running) continue;     // paused, or waiting for the chosen program
            now = clock.Seconds; last = Math.Max(last, (int)(now * opt.Fps));

            if (Environment.TickCount64 - diskCheck > 5000)
            {
                diskCheck = Environment.TickCount64;
                if (FreeSpace(temp) < 400_000_000) { warnings.Enqueue(Loc.T("The disk is almost full, so the recording was stopped and saved.", "أوشك القرص على الامتلاء، فأُوقف التسجيل وحُفظ.")); break; }
            }
            if (!pending || (written >= 0 && now - written < gap - 0.001)) continue;

            // The moment the picture was really on the screen, not when this loop woke up.
            double t = now;
            if (screen.LastPresentQpc != 0)
            {
                double onScreen = clock.SecondsAt((long)(screen.LastPresentQpc * (10_000_000.0 / System.Diagnostics.Stopwatch.Frequency)));
                if (onScreen <= now && onScreen > written) t = onScreen;
            }
            t = Math.Max(t, written + 0.0005);

            TexturePool.Frame? composed = null; bool accepted;
            if (mask != null)
            {
                // Recording one program: hide everything else in the master too.
                composed = pool!.Rent();
                if (composed == null) { refusedLast = true; continue; }
                compositor!.Draw(composed.Target, output, new Scene { Screen = screen.Bitmap, ScreenSize = opt.Monitor.Size, Crop = crop, Visible = shown, Hide = opt.Hide });
                accepted = master!.Submit(composed.Texture, new Rectangle(0, 0, output.Width, output.Height), t);
                composed.Return();
            }
            else accepted = master!.Submit(screen.Texture, area, t);
            refusedLast = !accepted;
            if (accepted) { written = t; pending = false; }
        }
        last = Math.Max(last, (int)(clock.Seconds * opt.Fps));
    }

    /// <summary>Project mode: the newest camera picture about 30 times a second, while the recording runs.</summary>
    private void CameraLoop(Func<bool> finished)
    {
        byte[] pixels = []; long seen = 0; double next = 0;
        while (!finished() && webcam != null && fatal == null)
        {
            double now = clock.Seconds;
            if (clock.Running && now >= next && webcam.CopyLatest(ref pixels, ref seen)) { next = now + 1 / 31.0; WriteWebcam(pixels, now); }
            else Thread.Sleep(4);
        }
    }

    private Vortice.Direct2D1.ID2D1Bitmap? camBitmap; private bool camStarted;
    private void WriteWebcam(byte[] pixels, double t)
    {
        try
        {
            int w = VideoFormats.Even(webcam!.Width), h = VideoFormats.Even(webcam.Height);
            if (camWriter == null)
            {
                project!.WebcamFile = "webcam.mp4";
                camWriter = VideoFileWriter.Create(gpu!, project.PathOf(project.WebcamFile), w, h, 30, VideoCodec.H264,
                    VideoFileWriter.Bitrate(w, h, 30, VideoCodec.H264, 1), false, true, 1, opt.AllowHardwareEncoder);
                camPool = new TexturePool(gpu!, w, h, 12);
            }
            if (camPool!.Rent() is not { } frame) return;
            camBitmap = Webcam.UploadBgra(gpu!, camBitmap, pixels, webcam.Width, webcam.Height);
            compositor!.Draw(frame.Target, new Size(w, h), new Scene
            { Screen = camBitmap, ScreenSize = new Size(webcam.Width, webcam.Height), Crop = new RectD(0, 0, webcam.Width, webcam.Height) });
            if (!camStarted) { camStarted = true; t = 0; } // the first picture also covers the moment before the camera woke up
            camWriter.WriteVideo(frame.Texture, t); frame.Return();
        }
        catch (Exception e)
        {
            AppLog.Write("Webcam recording: " + e.Message); warnings.Enqueue(Loc.T("The camera stopped during the recording; the rest was recorded without it.", "توقفت الكاميرا أثناء التسجيل، وسُجّل باقي الفيديو من دونها."));
            webcam?.Dispose(); webcam = null;
        }
    }

    private void SampleCursor(Func<bool> finished)
    {
        var ev = project!.Events; Point lastP = new(int.MinValue, 0); int lastShape = -2; long saved = Environment.TickCount64; double lastT = -1;
        while (!finished())
        {
            if (clock.Running)
            {
                var (p, handle) = CursorApi.Current(); double t = clock.Seconds;
                var visible = visibleNow;
                // Event coordinates are relative to the recorded picture: the monitor
                // normally, the custom region's origin in region mode.
                int ox = opt.Monitor.X + (region?.X ?? 0), oy = opt.Monitor.Y + (region?.Y ?? 0);
                bool inRegion = region == null || RegionRect.Contains(p.X - opt.Monitor.X, p.Y - opt.Monitor.Y);
                bool shownHere = inRegion && (visible == null || !opt.HideCursorOutside || Regions.Contains(visible, p.X - opt.Monitor.X, p.Y - opt.Monitor.Y));
                int shape = opt.Monitor.Contains(p) && shownHere ? cursors!.IdOf(handle) : -1;
                if (p != lastP || shape != lastShape)
                {
                    // Close a rest period first, so the cursor does not drift towards its next position.
                    if (lastT >= 0 && t - lastT > 0.03) ev.Cursor.Add(new CursorSample(t - 0.008, lastP.X - ox, lastP.Y - oy, lastShape));
                    ev.Cursor.Add(new CursorSample(t, p.X - ox, p.Y - oy, shape)); (lastP, lastShape, lastT) = (p, shape, t);
                }
                while (hooks!.Clicks.TryDequeue(out var c))
                    if (opt.Monitor.Contains(c.Position)
                        && (region == null || RegionRect.Contains(c.Position.X - opt.Monitor.X, c.Position.Y - opt.Monitor.Y))
                        && (visible == null || Regions.Contains(visible, c.Position.X - opt.Monitor.X, c.Position.Y - opt.Monitor.Y)))
                        ev.Clicks.Add(new ClickSample(c.T, c.Position.X - ox, c.Position.Y - oy, c.Right));
                while (hooks.Keys.TryDequeue(out var k)) if (mask == null || appForeground) ev.Keys.Add(new KeySample(k.T, k.Label));
                if (Environment.TickCount64 - saved > 8_000)
                {
                    saved = Environment.TickCount64;
                    try { project.SaveEvents(); project.Save(); } catch (Exception e) { AppLog.Write("Saving events: " + e.Message); }
                }
            }
            Thread.Sleep(7);
        }
    }

    private void PumpAudio(Func<double> end)
    {
        if (mic == null && system == null) return;
        const int block = 960; const double latency = 0.25; // sound may arrive this late and still be in place
        var m = new float[block]; var s = new float[block * 2]; var mix = new float[block * 2]; long at = 0, drainUntil = 0;
        var cleaner = opt.CleanVoice ? new VoiceCleaner(AudioInput.Rate) : null;
        var level = opt.AutoLevel ? new AutoLevel(AudioInput.Rate) : null;
        var limiter = new Limiter(AudioInput.Rate);
        while (fatal == null)
        {
            double finish = end(); long goal;
            if (finish < 0)
            {
                goal = (long)((clock.Seconds - latency) * AudioInput.Rate);
                if (at + block > goal) { Thread.Sleep(8); continue; }
            }
            else
            {
                if (drainUntil == 0) drainUntil = Environment.TickCount64 + 300; // let the last sounds arrive
                if (Environment.TickCount64 < drainUntil) { Thread.Sleep(10); continue; }
                goal = (long)(finish * AudioInput.Rate);
                if (at >= goal) return;
            }
            int n = (int)Math.Min(block, goal - at);
            var ms = m.AsSpan(0, n); var ss = s.AsSpan(0, n * 2); ms.Clear(); ss.Clear();
            mic?.Timeline.Read(ms); system?.Timeline.Read(ss);
            if (micMuted) ms.Clear();
            foreach (var v in ms) if (Math.Abs(v) > micPeak) micPeak = Math.Abs(v);
            foreach (var v in ss) if (Math.Abs(v) > systemPeak) systemPeak = Math.Abs(v);
            if (ProjectMode) { micWav?.Write(ms); systemWav?.Write(ss); }
            else
            {
                cleaner?.Process(ms); level?.Process(ms);
                for (int i = 0; i < n; i++)
                {
                    float v = (float)(ms[i] * opt.MicVolume);
                    mix[2 * i] = v + (float)(ss[2 * i] * opt.SystemVolume); mix[2 * i + 1] = v + (float)(ss[2 * i + 1] * opt.SystemVolume);
                }
                limiter.Process(mix.AsSpan(0, n * 2)); writer!.WriteAudio(mix.AsSpan(0, n * 2), at);
            }
            at += n;
        }
    }

    private RecordingResult Complete(int ticks, int written)
    {
        string details = $"{EncoderName} · {CaptureName} · {written}/{ticks} frames submitted"; double duration = ticks / (double)opt.Fps;
        bool noMic = mic?.Received == 0;
        CloseDevices();
        Exception? finishing = null;
        if (master != null)
        {
            try { master.Finish(); } catch (Exception e) { finishing = e; AppLog.Write("Completing the screen master failed: " + e.Message); }
            written = master.Written;
            details = $"{EncoderName} · {CaptureName} · {master.Written} pictures written of {master.Submitted} sampled, {master.Refused} skipped while busy";
            master.Dispose(); master = null;
        }
        else
        {
            try { writer!.Finish(); } catch (Exception e) { finishing = e; AppLog.Write("Completing the file failed: " + e.Message); }
            writer!.Dispose(); writer = null;
        }
        try { camWriter?.Finish(); } catch (Exception e) { AppLog.Write("Completing the webcam failed: " + e.Message); }
        camWriter?.Dispose(); camWriter = null;
        if (written == 0)
        {
            Discard();
            throw new InvalidOperationException(Loc.T("No video frames were saved. If the encoder could not start writing, try 30 fps or turn off Hardware video encoding in Settings. See the app log for details.",
                "لم يُحفظ أي إطار فيديو. إذا لم يبدأ المشفّر الكتابة، جرّب 30 إطارًا/ث أو عطّل تسريع ترميز الفيديو من الإعدادات. راجع سجل البرنامج للتفاصيل."), fatal ?? finishing);
        }

        string path = opt.Target;
        if (ProjectMode)
        {
            // The master is already final: it is written in place and readable at every moment.
            project!.ScreenFile = ScreenMaster.DefaultFileName; project.Duration = duration; project.Complete = true;
            project.Edit.Segments = [new Segment(0, duration)];
            // Click-zoom is off in a fixed custom region, so no click zooms are baked into its project.
            lock (zoomsByHand) project.Edit.Zooms = AutoZoom.Combine(region == null && opt.AutoZoom ? AutoZoom.FromClicks(project.Events.Clicks, duration, opt.ZoomFactor, opt.ZoomSeconds) : [], zoomsByHand, duration);
            project.SaveEvents(); project.Save();
        }
        else { path = FreeName(opt.Target); FinalizeFile(temp, path); }
        Recovery.End(temp);
        if (noMic) warnings.Enqueue(Loc.T("No sound arrived from the microphone. Check the Windows privacy settings and the selected device.", "لم يصل أي صوت من الميكروفون. راجع إعدادات الخصوصية في ويندوز والجهاز المختار."));
        if ((fatal ?? finishing) is { } problem) warnings.Enqueue(Loc.T("The recording stopped early; everything before that was saved. Reason:", "توقف التسجيل قبل أوانه، وحُفظ كل ما سبق ذلك. السبب:") + " " + problem.Message);
        if (VideoFormats.ShouldWarnSkipped(Dropped, ticks)) warnings.Enqueue(Loc.T($"{Dropped} frames were skipped. If the video stutters, try 30 fps before reducing the resolution.",
            $"تم تخطي {Dropped} إطارًا. إذا كانت الحركة متقطعة، جرّب 30 إطارًا/ث قبل خفض الدقة."));
        long bytes = 0;
        try { string savedFile = ProjectMode ? Path.Combine(opt.Target, ScreenMaster.DefaultFileName) : path; if (File.Exists(savedFile)) bytes = new FileInfo(savedFile).Length; } catch { }
        AppLog.Write($"Saved '{Path.GetFileName(path)}' {duration:0.00}s {bytes / 1e6:0.00} MB {written}/{ticks} submitted frames, dropped {Dropped}, {details}{(warnings.IsEmpty ? "" : " | " + string.Join(" | ", warnings))}");
        return new RecordingResult(path, ProjectMode, duration, written, Dropped, details, warnings.IsEmpty ? null : string.Join("\n", warnings.Distinct()), bytes);
    }

    /// <summary>Turn the crash-safe working file into a normal MP4; if that fails keep the working file, which plays as well.</summary>
    internal static double FinalizeFile(string working, string final)
    {
        try { double duration = VideoFileWriter.Remux(working, final); File.Delete(working); return duration; }
        catch (Exception e)
        {
            AppLog.Write("Remux failed: " + e.Message);
            try { File.Delete(final); } catch { }
            if (!VideoFileWriter.HasVideoSample(working))
                throw new IOException(Loc.T($"The MP4 could not be finalized. The working file was kept at {working}; it may be recoverable, but is not a finished recording.",
                    $"تعذّر إنهاء ملف MP4. احتفظ البرنامج بالملف المؤقت في {working}؛ قد يمكن استعادته، لكنه ليس تسجيلًا جاهزًا."), e);
            File.Move(working, final, false);
            return 0;
        }
    }

    internal static string FreeName(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    private void CloseDevices()
    {
        hooks?.Dispose(); hooks = null; mic?.Dispose(); mic = null; system?.Dispose(); system = null;
        micWav?.Dispose(); micWav = null; systemWav?.Dispose(); systemWav = null; webcam?.Dispose(); webcam = null;
    }

    /// <summary>Cancelled before anything was recorded: leave nothing behind.</summary>
    public void Discard()
    {
        CloseDevices(); master?.Dispose(); master = null; writer?.Dispose(); writer = null; camWriter?.Dispose(); camWriter = null;
        try
        {
            if (ProjectMode) { if (project != null && Directory.Exists(project.Folder)) Directory.Delete(project.Folder, true); }
            else if (temp != "") File.Delete(temp);
        }
        catch (Exception e) { AppLog.Write("Clean-up: " + e.Message); }
        if (temp != "") Recovery.End(temp);
    }

    public void Dispose()
    {
        CloseDevices(); master?.Dispose(); writer?.Dispose(); camWriter?.Dispose(); camBitmap?.Dispose(); watermarkBitmap?.Dispose(); pool?.Dispose(); camPool?.Dispose();
        cursors?.Dispose(); compositor?.Dispose(); screen?.Dispose(); gpu?.Dispose();
    }
}
