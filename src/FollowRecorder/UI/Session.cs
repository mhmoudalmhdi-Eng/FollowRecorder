using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using FollowCore;
using FollowRecorder.Engine;

namespace FollowRecorder.UI;

static class Screenshots
{
    public static Bitmap Grab(Rectangle area, bool cursor)
    {
        var b = new Bitmap(area.Width, area.Height); using var g = Graphics.FromImage(b); g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
        if (cursor) { var (p, handle) = CursorApi.Current(); if (handle != IntPtr.Zero && area.Contains(p)) using (var c = new System.Windows.Forms.Cursor(handle)) c.Draw(g, new Rectangle(p.X - area.X - c.HotSpot.X, p.Y - area.Y - c.HotSpot.Y, c.Size.Width, c.Size.Height)); }
        return b;
    }
}

/// <summary>
/// One recording from countdown to saved file: the frame on screen, the small bar, drawing and shortcuts.
/// Lives on the UI thread; the recorder itself runs on its own thread.
/// </summary>
sealed class Session
{
    private readonly Window main; private readonly FrameOverlay frame = new(); private readonly DispatcherTimer follow = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    private Recorder? recorder; private RecorderOptions? options; private MiniBar? bar; private DrawOverlay? drawing; private CancellationTokenSource? stop; private bool frameOn, frameAllowed;
    private bool restartRequested;
    public bool Busy { get; private set; }
    public bool FrameShown => frame.Visible;
    public Func<bool>? ShouldRestoreMain { get; set; }
    public Action? OnRecordingFinished { get; set; }
    /// <summary>Something the page shows has changed.</summary>
    public event Action? Changed;
    public event Action<RecordingResult>? Saved;
    public event Action<string>? Failed;

    public Session(Window main)
    {
        this.main = main; follow.Tick += (_, _) => PlaceFrame();
    }

    public static Rectangle Monitor => (System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == Settings.Now.Monitor) ?? System.Windows.Forms.Screen.PrimaryScreen!).Bounds;
    /// <summary>The monitor actually captured: the chosen program's monitor when one is selected.</summary>
    internal static Rectangle CaptureMonitor
    {
        get
        {
            if (Settings.Now.UseCustomRegion && Settings.Now.LastRegion != null) return Monitor; // a region lives on the chosen monitor
            var exe = Settings.Now.AppExe;
            IntPtr window = string.IsNullOrEmpty(exe) ? IntPtr.Zero : WindowList.Find(exe, ChosenWindow);
            return window == IntPtr.Zero ? Monitor : System.Windows.Forms.Screen.FromHandle(window).Bounds;
        }
    }
    public static AspectRatio Aspect => AspectOn(CaptureMonitor);
    public static System.Drawing.Size OutputSize => OutputOn(CaptureMonitor);
    /// <summary>The custom region on this monitor, or null when mouse-follow/program/whole-screen is the source.</summary>
    internal static CustomRegion? RegionOn(Rectangle m) =>
        Settings.Now.UseCustomRegion ? Settings.Now.LastRegion?.Normalized(m.Width, m.Height) : null;
    internal static AspectRatio AspectOn(Rectangle m)
    {
        var c = Settings.Now.Current;
        if (RegionOn(m) is { } r) return new AspectRatio(r.W, r.H);
        return c.WholeScreen ? new AspectRatio(m.Width, m.Height) : new AspectRatio(c.AspectW, c.AspectH);
    }
    internal static System.Drawing.Size OutputOn(Rectangle m)
    {
        var c = Settings.Now.Current;
        if (RegionOn(m) is { } r)
        {
            // Native 1:1 is the region itself; a chosen short side scales the fixed crop, keeping its shape.
            var (rw, rh) = c.ShortSide == 0 ? VideoFormats.ProjectCaptureSize(r.W, r.H) : VideoFormats.OutputSize(new AspectRatio(r.W, r.H), c.ShortSide);
            return new(rw, rh);
        }
        var (w, h) = c.ShortSide == 0
            ? VideoFormats.NativeOutput(m.Width, m.Height, AspectOn(m))
            : (c.WholeScreen ? VideoFormats.FullScreenOutput(m.Width, m.Height, c.ShortSide) : VideoFormats.OutputSize(AspectOn(m), c.ShortSide));
        return new(w, h);
    }

    /// <summary>The window chosen in the picker while the program runs; the next time the newest window of the same program is used.</summary>
    public static IntPtr ChosenWindow { get; set; }

    /// <summary>The program to record, or null for the whole screen. Throws when that program is not open.</summary>
    public static AppSource? ChosenApp()
    {
        var s = Settings.Now; if (s.UseCustomRegion && s.LastRegion != null) return null; // region source, not a program
        if (string.IsNullOrEmpty(s.AppExe)) return null;
        var window = WindowList.Find(s.AppExe, ChosenWindow); string name = s.AppName ?? s.AppExe;
        if (window == IntPtr.Zero) throw new InvalidOperationException(Loc.T($"{name} is not open. Open it first, or choose something else to record.", $"البرنامج {name} غير مفتوح. افتحه أولًا، أو اختر شيئًا آخر لتسجيله."));
        ChosenWindow = window; return new AppSource(s.AppExe, name, window, s.AppOnlyWindow);
    }

    // ---- frame on screen -------------------------------------------------------------------------------------

    private void Resize(double factor)
    {
        var c = Settings.Now.Current; c.FrameScale = Math.Clamp(c.FrameScale * factor, 0.15, 1);
        if (recorder != null) { recorder.FrameScale = c.FrameScale; projectRig = null; }
        Changed?.Invoke();
    }

    private void PlaceFrame()
    {
        if (!frameOn || recorder is not { } r) return;
        // A custom region's border is the fixed crop itself, in video and project mode alike.
        if (options?.Region != null) { if (r.SmoothCrop is { Width: > 8 } regionCrop) frame.SetCropRectangle(regionCrop); else return; }
        else if (r.ProjectMode) FollowInProject(); else if (r.SmoothCrop is { Width: > 8 } crop) frame.SetCropRectangle(crop); else return;
        if (!frame.Visible) frame.Show();
    }

    // In project mode nothing is cropped, but the frame still shows what will be inside the video later.
    private CameraRig? projectRig; private long projectTick;
    private void FollowInProject()
    {
        var m = options!.Monitor; projectRig ??= new CameraRig(m.Width, m.Height) { EdgeMargin = options.EdgeMargin, PanTime = CameraRig.ClampPanSeconds(options.FramePanSeconds) }; long now = Environment.TickCount64; double dt = projectTick == 0 ? 0 : (now - projectTick) / 1000.0; projectTick = now;
        var p = System.Windows.Forms.Cursor.Position; double width = Math.Min(m.Width, m.Height * options.Aspect.Value) * (recorder?.FrameScale ?? 1);
        var c = projectRig.Step(dt, width, options.Aspect.Value, recorder is { Zoom: true } ? options.ZoomFactor : 1, p.X - m.X, p.Y - m.Y);
        { int l = m.X + (int)Math.Round(c.X), t = m.Y + (int)Math.Round(c.Y); frame.SetCropRectangle(new Rectangle(l, t, m.X + (int)Math.Round(c.X + c.W) - l, m.Y + (int)Math.Round(c.Y + c.H) - t)); }
    }

    // ---- commands --------------------------------------------------------------------------------------------

    public void Run(Command command)
    {
        switch (command)
        {
            case Command.Record: if (recorder != null) Stop(); else if (!Busy) _ = Record(); break;
            case Command.Pause: if (recorder != null) recorder.Paused = !recorder.Paused; break;
            case Command.Zoom: if (recorder != null) recorder.Zoom = !recorder.Zoom; break;
            case Command.Frame: if (recorder != null && frameAllowed) { frameOn = !frameOn; if (!frameOn) frame.Hide(); } break;
            case Command.Bigger: Resize(1.06); break;
            case Command.Smaller: Resize(1 / 1.06); break;
            case Command.Draw: Draw(); break;
            case Command.Screenshot: TakeScreenshot(); break;
            case Command.Bookmark: recorder?.AddBookmark(); break;
        }
    }

    public void Stop() => stop?.Cancel();

    public void Restart()
    {
        if (recorder == null || stop == null) return;
        restartRequested = true;
        stop.Cancel();
    }

    private void Draw()
    {
        if (drawing != null) { drawing.Close(); return; }
        drawing = new DrawOverlay(recorder != null ? options!.Monitor : System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).Bounds, bar);
        drawing.Closed += (_, _) => drawing = null; drawing.Show();
    }

    private async void TakeScreenshot()
    {
        bool hide = recorder == null && main.IsVisible && main.WindowState != WindowState.Minimized; var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).Bounds;
        if (hide) { main.Hide(); await Task.Delay(220); }
        var draw = drawing; if (draw != null) { draw.ShowBar(false); await Task.Delay(60); }
        Bitmap? picture = null;
        try { picture = Screenshots.Grab(area, cursor: Settings.Now.Current.Cursor); } catch (Exception e) { Failed?.Invoke(e.Message); } finally { if (hide) main.Show(); if (draw != null && draw == drawing) draw.ShowBar(true); }
        if (picture == null) return;
        if (recorder != null)
        {
            // While recording the editor would end up in the video: save quietly, annotate later.
            using (picture) try { string folder = Path.Combine(Settings.Now.Folder, "Screenshots"); Directory.CreateDirectory(folder); picture.Save(Path.Combine(folder, $"Screenshot {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png"), System.Drawing.Imaging.ImageFormat.Png); }
                catch (Exception e) { AppLog.Write("Screenshot: " + e.Message); }
            return;
        }
        var editor = new ScreenshotEditor(picture); editor.Closed += (_, _) => picture.Dispose(); editor.Show(); editor.Activate();
    }

    private static RecorderOptions BuildOptions()
    {
        var s = Settings.Now; var c = s.Current; var app = ChosenApp();
        // A program is recorded on the monitor where its window is.
        var monitor = app != null ? System.Windows.Forms.Screen.FromHandle(app.Window).Bounds : Monitor; string name = $"{(string.IsNullOrWhiteSpace(c.Name) ? "Recording" : c.Name)} {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
        name = string.Join("_", name.Split(Path.GetInvalidFileNameChars())); bool project = c.Mode == RecordMode.Project;
        var region = RegionOn(monitor);
        return new RecorderOptions
        {
            Mode = c.Mode, Target = Path.Combine(s.Folder, name + (project ? RecordingProject.Extension : ".mp4")), Monitor = monitor, Aspect = AspectOn(monitor), Output = OutputOn(monitor), FrameScale = c.FrameScale, Follow = region == null && !c.WholeScreen, Region = region,
            Fps = c.Fps, Codec = c.Codec, Quality = c.Quality, NativePixels = c.ShortSide == 0, AllowHardwareEncoder = s.AllowHardwareEncoder, UseMicrophone = s.UseMicrophone, MicrophoneId = s.MicrophoneId, MicVolume = s.MicVolume, UseSystem = s.UseSystem, SystemVolume = s.SystemVolume, SystemOffset = s.SystemOffsetMs / 1000.0,
            CleanVoice = s.CleanVoice, AutoLevel = s.AutoLevel, Cursor = c.Cursor, SmoothCursor = c.SmoothCursor, TactileKeys = c.TactileKeys, CursorScale = c.CursorScale, Halo = c.Halo, Ripple = c.Ripple, Keys = c.Keys, AutoZoom = c.AutoZoom, ZoomFactor = c.ZoomFactor, ZoomSeconds = c.ZoomSeconds, EdgeMargin = c.EdgeMargin, FramePanSeconds = c.FramePanSeconds, CrispPan = c.CrispPan,
            UseWebcam = s.UseWebcam, WebcamLink = s.WebcamLink, WebcamStyle = s.Webcam.Clone(),
            Canvas = c.Canvas.Clone(), Watermark = c.Watermark.Clone(),
            App = app, Hide = s.Hide, Away = s.Away, HideCursorOutside = s.HideCursorOutside
        };
    }

    public async Task Record()
    {
        if (Busy) return; Busy = true; Changed?.Invoke();
        RecordingResult? result = null; Exception? problem = null; bool doRestart = false;
        try
        {
            options = BuildOptions(); Directory.CreateDirectory(Settings.Now.Folder);
            if (main.IsVisible) main.WindowState = WindowState.Minimized;
            var next = new Recorder(options); var ready = Task.Run(next.Prepare);
            bool go;
            try { go = await Countdown.Run(options.Monitor, Settings.Now.Countdown, ready); }
            catch { await Task.Run(() => { try { next.Discard(); } finally { next.Dispose(); } }); throw; }
            if (!go) { await ready.ContinueWith(_ => { next.Discard(); next.Dispose(); }); return; }
            stop = new CancellationTokenSource(); recorder = next; projectRig = null; projectTick = 0; restartRequested = false;
            frameAllowed = (options.Follow || options.Region != null) && frame.HideFromRecording(); frameOn = frameAllowed && Settings.Now.ShowFrame; frame.Aspect = options.Aspect; frame.SafeZones = Settings.Now.Current.SafeZones;
            bar = new MiniBar(next, options, Run, Restart, frameAllowed ? () => frameOn : null); if (frameAllowed) follow.Start();
            var token = stop.Token;
            result = await Task.Factory.StartNew(() => next.Run(token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            doRestart = restartRequested;
            if (doRestart)
            {
                await Task.Run(() =>
                {
                    try
                    {
                        if (result.IsProject && Directory.Exists(result.Path)) Directory.Delete(result.Path, true);
                        else if (File.Exists(result.Path)) File.Delete(result.Path);
                    }
                    catch { }
                    next.Dispose();
                });
                result = null;
            }
            else
            {
                recorder = null; bar.Close(); await Task.Run(next.Dispose);
            }
        }
        catch (Exception e) { problem = e; AppLog.Write("Recording failed: " + e); }
        finally
        {
            recorder?.Dispose(); recorder = null; follow.Stop(); bar?.Close(); bar = null; drawing?.Close(); stop?.Dispose(); stop = null; Busy = false; restartRequested = false;
            frame.Hide();
            if (!doRestart)
            {
                if (ShouldRestoreMain?.Invoke() != false) { main.Show(); main.WindowState = WindowState.Normal; main.Activate(); }
                OnRecordingFinished?.Invoke();
            }
            Changed?.Invoke();
        }
        if (doRestart) { _ = Record(); return; }
        if (result != null) Saved?.Invoke(result); else if (problem != null) Failed?.Invoke(problem.Message);
    }

    public void Close() { stop?.Cancel(); frame.Dispose(); }
}
