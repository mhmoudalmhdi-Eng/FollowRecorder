using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FollowCore;
using FollowRecorder.Engine;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Vortice.Direct2D1;
using Vortice.Direct3D11;

namespace FollowRecorder.UI;

/// <summary>
/// Plays the full output timeline: intro, then the edited recording (freeze frames
/// hold their picture while the sound keeps going), then the outro, with the same
/// drawing code and the same sound mix as the export. The position is tracked in
/// OUTPUT seconds (intro included); <see cref="Time"/> stays the recording (source)
/// time of the picture on screen, because splitting, zooms and captions work in
/// source time. During the intro <see cref="Time"/> is 0 and during the outro it
/// is the recording duration. Everything heavy happens on its own thread; finished
/// pictures are handed to a WriteableBitmap.
/// </summary>
sealed class PreviewPlayer : IDisposable
{
    private readonly RecordingProject project; private readonly Dispatcher ui; private readonly Thread thread; private readonly AutoResetEvent wake = new(false); private readonly object gate = new();
    private readonly SoundMix mix;
    private EditState edit; private EditList edits; private bool editChanged, viewChanged = true, seekChanged = true, whole; private int width = 360, height = 640;
    /// <summary>Position on the output timeline, in seconds (intro included).</summary>
    private double outputPosition;
    private volatile bool playing, closing, uiBusy; private WasapiOut? output; private double startedAt; private readonly Stopwatch watch = new();

    public WriteableBitmap? Bitmap { get; private set; }
    /// <summary>
    /// Recording (source) time of the picture on screen. 0 while the intro plays,
    /// the recording duration while the outro plays, and the held frame's source
    /// time while a freeze frame is shown.
    /// </summary>
    public double Time { get; private set; }
    /// <summary>Position on the output timeline (intro + main + outro), in seconds.</summary>
    public double OutputTime { get; private set; }
    /// <summary>Length of the whole output timeline, in seconds.</summary>
    public double TotalDuration { get { lock (gate) return TotalLocked(); } }
    /// <summary>The part of the recording that is inside the video at this moment.</summary>
    public RectD Crop { get; private set; }
    public bool Playing => playing;
    public double PlaybackSpeed { get; set; } = 1.0;
    public event Action? Frame;
    public event Action<string>? Failed;

    public PreviewPlayer(RecordingProject project, EditState state)
    {
        this.project = project; edit = state.Clone(); edits = new EditList(edit.Segments, edit.Freezes); mix = new SoundMix(project, edit); ui = Dispatcher.CurrentDispatcher;
        thread = new Thread(Loop) { IsBackground = true, Name = "FollowRecorder.Preview" }; thread.SetApartmentState(ApartmentState.MTA); thread.Start();
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    // ---- time mapping (call with gate held) ----------------------------------------------------------

    private double TotalLocked() => OutputTimeline.Total(edit, edits);

    /// <summary>Source time shown at an output time; intro maps to 0, outro to the recording end.</summary>
    private double SourceAtLocked(double output)
    {
        if (output < OutputTimeline.IntroDuration(edit)) return 0;
        double main = OutputTimeline.MainTime(edit, output);
        if (main >= edits.Duration) return project.Duration;
        return edits.ToSource(Math.Max(0, main));
    }

    /// <summary>Output time of a source time (intro offset included).</summary>
    private double OutputAtLocked(double source) =>
        OutputTimeline.IntroDuration(edit) + edits.ToOutput(Math.Clamp(source, 0, project.Duration));

    private void SetPositionLocked(double output)
    {
        outputPosition = Math.Clamp(output, 0, TotalLocked());
        OutputTime = outputPosition;
        Time = SourceAtLocked(outputPosition);
        seekChanged = true;
    }

    public void SetView(int w, int h, bool wholeScreen)
    {
        w = Math.Clamp(w / 2 * 2, 64, 2560); h = Math.Clamp(h / 2 * 2, 64, 2560);
        lock (gate) { if (w == width && h == height && whole == wholeScreen) return; (width, height, whole, viewChanged) = (w, h, wholeScreen, true); }
        wake.Set();
    }

    public void Apply(EditState state)
    {
        var copy = state.Clone(); bool structural;
        lock (gate)
        {
            // Cuts, freezes and intro/outro change the length or the mapping of the
            // output timeline; everything else only changes how a frame is drawn.
            bool cutsChanged = !copy.Segments.SequenceEqual(edit.Segments);
            bool freezesChanged = copy.Freezes.Count != edit.Freezes.Count ||
                copy.Freezes.Zip(edit.Freezes).Any(p => p.First.SourceTime != p.Second.SourceTime || p.First.DurationSeconds != p.Second.DurationSeconds);
            bool endsChanged = !SameEnd(copy.Intro, edit.Intro) || !SameEnd(copy.Outro, edit.Outro);
            structural = cutsChanged || freezesChanged || endsChanged;
            edit = copy; edits = new EditList(copy.Segments, copy.Freezes); editChanged = true;
            if (freezesChanged || structural) SetPositionLocked(outputPosition); // keep inside the new length
        }
        lock (mix) mix.Apply(copy);
        // Restart the sound at the same output moment when the timeline itself
        // moved (cuts, freezes, intro/outro), so picture and sound stay in step.
        if (playing && structural) { Pause(); SeekOutput(OutputTime); Play(); }
        wake.Set();
    }

    private static bool SameEnd(IntroOutroItem? a, IntroOutroItem? b) =>
        (a?.File ?? "") == (b?.File ?? "") && (a?.Enabled ?? false) == (b?.Enabled ?? false) &&
        (a?.IsVideo ?? false) == (b?.IsVideo ?? false) && (a?.DurationSeconds ?? 0) == (b?.DurationSeconds ?? 0) &&
        (a?.Transition ?? TransitionKind.None) == (b?.Transition ?? TransitionKind.None) &&
        (a?.TransitionSeconds ?? 0) == (b?.TransitionSeconds ?? 0);

    /// <summary>Seek to a recording (source) time; mapped through cuts, freezes and the intro.</summary>
    public void Seek(double source)
    {
        bool was = playing; if (was) Pause();
        lock (gate) SetPositionLocked(OutputAtLocked(source));
        if (was) Play(); wake.Set();
    }

    /// <summary>Seek to a position on the output timeline (intro included).</summary>
    public void SeekOutput(double output)
    {
        bool was = playing; if (was) Pause();
        lock (gate) SetPositionLocked(output);
        if (was) Play(); wake.Set();
    }

    public void Play()
    {
        if (playing) return;
        double at; lock (gate) { at = outputPosition; if (at >= TotalLocked() - 0.05) at = 0; SetPositionLocked(at); }
        startedAt = at; lock (mix) mix.Seek(at);
        if (mix.HasSound && Math.Abs(PlaybackSpeed - 1.0) < 0.01)
            try { output = new WasapiOut(AudioClientShareMode.Shared, 60); output.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(new Source(mix))); output.Play(); }
            catch (Exception e) { AppLog.Write("Preview sound: " + e.Message); output?.Dispose(); output = null; }
        timeBeginPeriod(1); watch.Restart(); playing = true; wake.Set();
    }

    public void Pause()
    {
        if (!playing) return;
        double t = LiveOutputTime(); playing = false; timeEndPeriod(1);
        lock (gate) SetPositionLocked(t);
        var o = output; output = null; try { o?.Stop(); o?.Dispose(); } catch (Exception e) { AppLog.Write("Preview sound: " + e.Message); }
        wake.Set();
    }

    private double LiveOutputTime()
    {
        var o = output;
        if (o != null && o.PlaybackState == PlaybackState.Playing && Math.Abs(PlaybackSpeed - 1.0) < 0.01) try { return startedAt + o.GetPosition() / (double)o.OutputWaveFormat.AverageBytesPerSecond; } catch { }
        return startedAt + watch.Elapsed.TotalSeconds * PlaybackSpeed;
    }

    private sealed class Source(SoundMix mix) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(AudioInput.Rate, 2);
        public int Read(float[] buffer, int offset, int count) { lock (mix) mix.Read(buffer.AsSpan(offset, count / 2 * 2)); return count; }
    }

    private void Loop()
    {
        Gpu? gpu = null; ProjectRenderer? renderer = null; ID3D11Texture2D? target = null, staging = null; ID2D1Bitmap1? wrapped = null; byte[] pixels = []; int w = 0, h = 0; double shown = -1;
        try
        {
            gpu = Gpu.Default(); renderer = new ProjectRenderer(gpu, project, edit);
            while (!closing)
            {
                wake.WaitOne(playing ? 3 : 500); if (closing) break;
                if (uiBusy) continue; // the last picture has not been shown yet
                double outT, t; bool wholeNow, draw;
                lock (gate)
                {
                    draw = viewChanged || seekChanged || editChanged; if (editChanged) renderer.Apply(edit);
                    if (playing)
                    {
                        double o = LiveOutputTime(), total = TotalLocked();
                        if (o >= total) { SetPositionLocked(Math.Max(0, total - 0.001)); ui.InvokeAsync(Pause); }
                        else SetPositionLocked(o);
                        outT = outputPosition;
                        // Redraw on output time, not source time: a freeze holds the
                        // source frame while annotations and transitions still move.
                        draw |= Math.Abs(outT - shown) >= 0.9 / Math.Max(project.Fps, 30);
                    }
                    else outT = outputPosition;
                    t = SourceAtLocked(outT);
                    if (viewChanged && (w != width || h != height))
                    {
                        (w, h) = (width, height); wrapped?.Dispose(); target?.Dispose(); staging?.Dispose(); target = gpu.CreateTexture(w, h); wrapped = gpu.Wrap(target, true);
                        staging = gpu.CreateTexture(w, h, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
                    }
                    editChanged = viewChanged = seekChanged = false; wholeNow = whole;
                }
                if (!draw) continue;
                var size = new System.Drawing.Size(w, h);
                if (wholeNow) renderer.Draw(wrapped!, size, t, true); // whole screen: the plain recording frame
                else renderer.DrawOutput(wrapped!, size, outT);
                shown = outT; if (pixels.Length != w * h * 4) pixels = new byte[w * h * 4];
                using (gpu.Lock())
                {
                    gpu.Context.CopyResource(staging!, target!); var map = gpu.Context.Map(staging!, 0, MapMode.Read);
                    for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(map.DataPointer + y * (int)map.RowPitch, pixels, y * w * 4, w * 4);
                    gpu.Context.Unmap(staging!, 0);
                }
                var crop = renderer.CropAt(t); uiBusy = true; int pw = w, ph = h; var data = pixels;
                double frameOut = outT, frameSource = t;
                ui.InvokeAsync(() =>
                {
                    if (Bitmap == null || Bitmap.PixelWidth != pw || Bitmap.PixelHeight != ph) Bitmap = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Bgr32, null);
                    Bitmap.WritePixels(new Int32Rect(0, 0, pw, ph), data, pw * 4, 0); Time = frameSource; OutputTime = frameOut; Crop = crop; uiBusy = false; wake.Set(); Frame?.Invoke();
                }, DispatcherPriority.Render);
            }
        }
        catch (Exception e) { AppLog.Write("Preview stopped: " + e); if (!closing) ui.InvokeAsync(() => Failed?.Invoke(e.Message)); }
        finally { wrapped?.Dispose(); target?.Dispose(); staging?.Dispose(); renderer?.Dispose(); gpu?.Dispose(); }
    }

    public void Dispose() { Pause(); closing = true; wake.Set(); thread.Join(3000); lock (mix) mix.Dispose(); }
}
