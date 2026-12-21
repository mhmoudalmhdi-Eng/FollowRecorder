using System.Drawing;
using System.Drawing.Imaging;
using FollowCore;
using Vortice.Direct2D1;
using Vortice.Direct3D11;

namespace FollowRecorder.Engine;

/// <summary>Draws any moment of a project with its current edits. Used by the preview and by export.</summary>
sealed class ProjectRenderer : IDisposable
{
    private readonly Gpu gpu; private readonly RecordingProject project;
    private readonly IFrameSource screen; private readonly VideoReader? webcam; private readonly CursorLibrary cursors; private readonly Compositor compositor;
    private EditState edit; private EditList edits; private CameraPath camera; private string cameraKey;
    private readonly (int W, int H)? exactBaseSize;
    private SmoothCursorPath? smoothCursor;
    private ID2D1Bitmap? watermarkBitmap; private string? watermarkPath;
    private readonly CardMedia introMedia, outroMedia;
    // Renderer-owned scratch frame for crossfades (outgoing picture).
    private ID3D11Texture2D? tempTexture; private ID2D1Bitmap1? tempTarget, tempSource; private Size tempSize;

    public ProjectRenderer(Gpu gpu, RecordingProject project, EditState edit, (int W, int H)? exactBaseSize = null)
    {
        (this.gpu, this.project, this.edit, this.exactBaseSize) = (gpu, project, edit, exactBaseSize);
        edits = new EditList(edit.Segments, edit.Freezes);
        screen = FrameSources.Open(gpu, project.PathOf(project.ScreenFile)); // 4.0: lossless master (.frs) or a video
        if (project.WebcamFile != null && File.Exists(project.PathOf(project.WebcamFile)))
            try { webcam = new VideoReader(gpu, project.PathOf(project.WebcamFile)); } catch (Exception e) { AppLog.Write("Webcam track: " + e.Message); }
        cursors = new CursorLibrary(gpu, null); cursors.Load(project); compositor = new Compositor(gpu);
        (camera, cameraKey) = (BuildCamera(project, edit, exactBaseSize), KeyOf(edit));
        if (project.Events.Cursor.Count > 0)
            smoothCursor = new SmoothCursorPath(project.Events, project.Width, project.Height, project.Duration);
        LoadWatermark(edit.Watermark);
        introMedia = new CardMedia(gpu, project, "Intro");
        outroMedia = new CardMedia(gpu, project, "Outro");
        introMedia.Sync(edit.Intro);
        outroMedia.Sync(edit.Outro);
    }

    public bool HasWebcam => webcam != null;

    private static string KeyOf(EditState e) => $"{e.AspectW}:{e.AspectH}|{e.FrameScale}|{e.Follow}|{e.Smoothness}|{e.EdgeMargin}|{e.FramePanSeconds}|" +
        string.Join(";", e.Zooms.Select(z => $"{z.Start},{z.End},{z.Factor},{z.FocusX},{z.FocusY}"));

    public static CameraPath BuildCamera(RecordingProject p, EditState e, (int W, int H)? exactBaseSize = null) =>
        new(p.Events, p.Width, p.Height, p.Duration, e.Aspect, e.FrameScale, e.Zooms, e.Follow && p.Events.Cursor.Count > 0, smoothness: e.Smoothness, edgeMargin: e.EdgeMargin, panSeconds: e.FramePanSeconds, exactBaseSize: exactBaseSize);

    public void Apply(EditState state)
    {
        edit = state; edits = new EditList(state.Segments, state.Freezes);
        string key = KeyOf(state);
        if (key != cameraKey) { camera = BuildCamera(project, state, exactBaseSize); cameraKey = key; }
        LoadWatermark(state.Watermark);
        introMedia.Sync(state.Intro);
        outroMedia.Sync(state.Outro);
    }

    private void LoadWatermark(WatermarkStyle style)
    {
        string? path = style.Visible ? style.ImagePath : null;
        if (string.Equals(path, watermarkPath, StringComparison.OrdinalIgnoreCase)) return;
        watermarkBitmap?.Dispose(); watermarkBitmap = null; watermarkPath = path;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            using var raw = new Bitmap(path);
            using var p = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(p)) g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
            watermarkBitmap = Compositor.Upload(gpu, p);
        }
        catch (Exception e) { AppLog.Write("Watermark load: " + e.Message); }
    }

    /// <summary>An intro/outro card picture: a still image loaded once, or a video seeked per frame.</summary>
    private sealed class CardMedia(Gpu gpu, RecordingProject project, string label) : IDisposable
    {
        private string? key;
        private ID2D1Bitmap? image;
        private VideoReader? video;

        public void Sync(IntroOutroItem? item)
        {
            string? wanted = item is { Enabled: true } && !string.IsNullOrWhiteSpace(item.File)
                ? $"{item.File}|{item.IsVideo}" : null;
            if (string.Equals(wanted, key, StringComparison.OrdinalIgnoreCase)) return;
            image?.Dispose(); image = null;
            video?.Dispose(); video = null;
            key = wanted;
            if (wanted == null || item == null) return;
            string path = project.PathOf(item.File!);
            try
            {
                if (!File.Exists(path)) { AppLog.Write($"{label} card file not found: {path}"); return; }
                if (item.IsVideo)
                {
                    video = new VideoReader(gpu, path);
                }
                else
                {
                    using var raw = new Bitmap(path);
                    using var p = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(p)) g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
                    image = Compositor.Upload(gpu, p);
                }
            }
            catch (Exception e)
            {
                // A broken card must never crash preview/export: it renders black.
                AppLog.Write($"{label} card load failed ({path}): {e.Message}");
                image?.Dispose(); image = null;
                video?.Dispose(); video = null;
            }
        }

        /// <summary>The card picture at phase time t, or null for a black card.</summary>
        public ID2D1Bitmap? At(double t)
        {
            if (video != null)
            {
                try { video.SeekTo(Math.Max(0, t)); return video.Bitmap; }
                catch (Exception e) { AppLog.Write($"{label} card seek: {e.Message}"); return null; }
            }
            return image;
        }

        public void Dispose() { image?.Dispose(); video?.Dispose(); }
    }

    public RectD CropAt(double source) => camera.At(source);

    /// <param name="wholeScreen">Show the complete recording instead of the framed part.</param>
    /// <param name="outputMainTime">
    /// Main-output time of this frame when known (export/preview timeline). Annotations
    /// are evaluated there and the caption is chosen by output mapping, so both keep
    /// progressing during a freeze; null derives it from the source time.
    /// </param>
    /// <param name="blackOpacity">Fade-to-black overlay for transitions.</param>
    public void Draw(ID2D1Bitmap1 target, Size output, double t, bool wholeScreen = false,
        double? outputMainTime = null, double blackOpacity = 0)
    {
        screen.SeekTo(t); bool cam = webcam != null && edit.Webcam.Visible; if (cam) webcam!.SeekTo(t);
        var events = project.Events;
        var (x, y) = edit.SmoothCursor && smoothCursor != null ? smoothCursor.PositionAt(t) : events.PositionAt(t);
        int shape = events.ShapeAt(t);
        var ripples = new List<RippleMark>(); string? key = null; double keyAge = 99;
        if (edit.Ripple)
            foreach (var c in events.Clicks) { if (c.T > t) break; if (t - c.T < Compositor.RippleSeconds) ripples.Add(new RippleMark(c.X, c.Y, t - c.T, c.Right)); }
        if (edit.Keys)
            for (int i = events.Keys.Count - 1; i >= 0; i--) if (events.Keys[i].T <= t) { key = events.Keys[i].Label; keyAge = t - events.Keys[i].T; break; }
        double mainT = outputMainTime ?? edits.ToOutput(t);
        Caption? activeCaption = null; double captionTime = t;
        if (outputMainTime is { } omt)
        {
            foreach (var c in edit.Captions)
            {
                double os = edits.ToOutput(c.Start), oe = edits.ToOutput(c.End);
                if (oe > os && omt >= os && omt < oe)
                {
                    activeCaption = c;
                    // Progress through the caption in output time, so the word
                    // highlight keeps moving while the picture is frozen.
                    captionTime = c.Start + (omt - os) / (oe - os) * (c.End - c.Start);
                    break;
                }
            }
        }
        else
        {
            foreach (var c in edit.Captions) if (t >= c.Start && t < c.End) { activeCaption = c; break; }
        }

        var crop = wholeScreen ? new RectD(0, 0, project.Width, project.Height) : camera.At(t);
        // 3.3.1 / 3.4.0: fractional crop while moving unless CrispPan is enabled for pixel-locked pans.
        if (!wholeScreen && edit.CrispPan && edit.Canvas.Background == CanvasBackground.None)
            crop = VideoFormats.SnapNativeCrop(crop, project.Width, project.Height, output.Width, output.Height);
        double baseW = Math.Min(project.Width, project.Height * edit.Aspect.Value) * Math.Clamp(edit.FrameScale, 0.1, 1);
        double zoomLevel = wholeScreen ? 1.0 : Math.Max(1.0, baseW / Math.Max(1.0, crop.W));

        List<RectD>? blurs = null;
        if (!wholeScreen && edit.Blurs.Count > 0)
            foreach (var b in edit.Blurs)
                if (t >= b.Start && t < b.End)
                { blurs ??= []; blurs.Add(new RectD(b.X, b.Y, b.W, b.H)); }

        compositor.Draw(target, output, new Scene
        {
            Screen = screen.Bitmap, ScreenSize = new Size(project.Width, project.Height),
            Crop = crop,
            Cursor = project.SeparateCursor && edit.ShowCursor && shape >= 0 ? cursors.Image(shape) : null,
            CursorX = x, CursorY = y, CursorScale = edit.CursorScale,
            Halo = edit.Halo, Ripples = ripples,
            KeyLabel = keyAge < 1.6 ? key : null, KeyOpacity = Math.Clamp((1.6 - keyAge) / 0.3, 0, 1),
            TactileKeys = edit.TactileKeys,
            Webcam = cam && !wholeScreen ? webcam!.Bitmap : null, WebcamStyle = edit.Webcam, ZoomLevel = zoomLevel,
            Caption = wholeScreen ? null : activeCaption?.Text, ActiveCaption = activeCaption, CaptionTime = captionTime, CaptionStyle = edit.CaptionStyle,
            Canvas = wholeScreen ? null : edit.Canvas,
            BlurBoxes = blurs,
            WatermarkBitmap = wholeScreen ? null : watermarkBitmap, WatermarkStyle = edit.Watermark,
            Annotations = wholeScreen ? null : edit.Annotations,
            AnnotationTime = mainT,
            BlackOpacity = blackOpacity
        });
    }

    private enum Phase { Intro, Main, Outro }

    /// <summary>
    /// Draw one frame of the full output timeline: intro card, edited main span
    /// (freezes hold the picture, annotations/captions run in main-output time),
    /// outro card, with the configured boundary and cut transitions.
    /// </summary>
    public void DrawOutput(ID2D1Bitmap1 target, Size output, double outputT)
    {
        double introDur = OutputTimeline.IntroDuration(edit);
        double outroDur = OutputTimeline.OutroDuration(edit);
        double mainDur = edits.Duration;
        double total = introDur + mainDur + outroDur;
        double t = total > 0 ? Math.Clamp(outputT, 0, Math.Max(0, total - 0.0001)) : 0;

        // Boundary transitions are centred on the boundary: the first half still
        // shows the outgoing phase, the second half the incoming one.
        if (introDur > 0 && mainDur > 0 && edit.Intro is { } introItem
            && TryTransition(target, output, t, introDur, introItem.Transition, introItem.EffectiveTransition,
                Phase.Intro, Phase.Main, introDur, mainDur))
            return;
        if (outroDur > 0 && mainDur > 0 && edit.Outro is { } outroItem
            && TryTransition(target, output, t, introDur + mainDur, outroItem.Transition, outroItem.EffectiveTransition,
                Phase.Main, Phase.Outro, introDur, mainDur))
            return;

        if (t < introDur) { DrawCard(target, output, introMedia, t, 0); return; }
        if (t >= introDur + mainDur) { DrawCard(target, output, outroMedia, t - introDur - mainDur, 0); return; }

        double mainT = t - introDur;
        if (edit.CutTransition != TransitionKind.None && edit.CutTransitionSeconds > 0.001
            && TryCutTransition(target, output, mainT))
            return;
        DrawMain(target, output, mainT, 0);
    }

    private void DrawMain(ID2D1Bitmap1 target, Size output, double mainT, double blackOpacity)
    {
        double clamped = Math.Clamp(mainT, 0, edits.Duration);
        double source = edits.ToSource(Math.Min(edits.Duration, clamped + 0.0001));
        Draw(target, output, source, wholeScreen: false, outputMainTime: clamped, blackOpacity: blackOpacity);
    }

    private void DrawCard(ID2D1Bitmap1 target, Size output, CardMedia media, double phaseT, double blackOpacity)
    {
        try
        {
            compositor.Clear(target);
            if (media.At(Math.Max(0, phaseT)) is { } bitmap)
                compositor.DrawBitmapOverlay(target, output, bitmap, 1);
            if (blackOpacity > 0.001) compositor.DrawBlackOverlay(target, output, blackOpacity);
        }
        catch (Exception e)
        {
            AppLog.Write("Intro/outro card draw: " + e.Message);
            try { compositor.Clear(target); } catch { }
        }
    }

    private void DrawPhase(ID2D1Bitmap1 target, Size output, Phase phase, double t,
        double introDur, double mainDur, double blackOpacity)
    {
        switch (phase)
        {
            case Phase.Intro: DrawCard(target, output, introMedia, Math.Clamp(t, 0, Math.Max(0, introDur - 0.001)), blackOpacity); break;
            case Phase.Outro: DrawCard(target, output, outroMedia, Math.Max(0, t - introDur - mainDur), blackOpacity); break;
            default: DrawMain(target, output, t - introDur, blackOpacity); break;
        }
    }

    /// <summary>Handles a boundary transition window; false when t is outside it.</summary>
    private bool TryTransition(ID2D1Bitmap1 target, Size output, double t, double boundary,
        TransitionKind kind, double duration, Phase outgoing, Phase incoming, double introDur, double mainDur)
    {
        if (kind == TransitionKind.None || duration <= 0.001) return false;
        double half = duration / 2;
        if (t < boundary - half || t >= boundary + half) return false;
        double p = (t - (boundary - half)) / duration; // 0..1 across the boundary
        if (kind == TransitionKind.FadeToBlack)
        {
            double black = p < 0.5 ? p * 2 : (1 - p) * 2;
            DrawPhase(target, output, t < boundary ? outgoing : incoming, t, introDur, mainDur, black);
            return true;
        }
        // Crossfade: incoming frame first, outgoing frame over it fading away.
        // Phase times clamp at the boundary, so each side holds its edge frame
        // while the other side is still playing.
        DrawPhase(target, output, incoming, Math.Max(t, boundary), introDur, mainDur, 0);
        EnsureTemp(output);
        DrawPhase(tempTarget!, output, outgoing, Math.Min(t, boundary - 0.001), introDur, mainDur, 0);
        compositor.DrawBitmapOverlay(target, output, tempSource!, 1 - p);
        return true;
    }

    /// <summary>Crossfade / fade-to-black centred on a cut inside the main span.</summary>
    private bool TryCutTransition(ID2D1Bitmap1 target, Size output, double mainT)
    {
        double duration = Math.Clamp(edit.CutTransitionSeconds, 0, 4);
        double half = duration / 2;
        double boundary = -1;
        var blocks = edits.Blocks().ToList();
        for (int i = 1; i < blocks.Count; i++)
        {
            var prev = blocks[i - 1]; var block = blocks[i];
            if (block.Frozen) continue; // entering a freeze is not a cut
            double expected = prev.SrcStart + (prev.Frozen ? 0 : prev.OutDuration * prev.Speed);
            if (Math.Abs(block.SrcStart - expected) < 0.01) continue; // continuous (speed change / freeze resume)
            if (Math.Abs(mainT - block.OutStart) < half) { boundary = block.OutStart; break; }
        }
        if (boundary < 0) return false;
        double p = (mainT - (boundary - half)) / duration;
        if (edit.CutTransition == TransitionKind.FadeToBlack)
        {
            double black = p < 0.5 ? p * 2 : (1 - p) * 2;
            DrawMain(target, output, mainT, black);
            return true;
        }
        // Dissolve between the last pre-cut frame and the incoming picture;
        // the outgoing side holds its edge frame while it fades.
        DrawMain(target, output, Math.Max(mainT, boundary), 0);
        EnsureTemp(output);
        DrawMain(tempTarget!, output, Math.Max(0, Math.Min(mainT, boundary - 0.001)), 0);
        compositor.DrawBitmapOverlay(target, output, tempSource!, 1 - p);
        return true;
    }

    private void EnsureTemp(Size output)
    {
        if (tempTexture != null && tempSize == output) return;
        tempTarget?.Dispose(); tempSource?.Dispose(); tempTexture?.Dispose();
        tempSize = output;
        tempTexture = gpu.CreateTexture(output.Width, output.Height);
        tempTarget = gpu.Wrap(tempTexture, true);
        tempSource = gpu.Wrap(tempTexture, false);
    }

    public void Dispose()
    {
        tempTarget?.Dispose(); tempSource?.Dispose(); tempTexture?.Dispose();
        introMedia.Dispose(); outroMedia.Dispose();
        watermarkBitmap?.Dispose(); screen.Dispose(); webcam?.Dispose(); cursors.Dispose(); compositor.Dispose();
    }
}

/// <summary>
/// The edited sound track over the full output timeline (intro + main + outro):
/// cuts, freezes, speed ramps, voice clean-up, music, voiceovers with ducking,
/// volume points, fades, loudness and limiter.
/// </summary>
sealed class SoundMix : IDisposable
{
    private const int Rate = AudioInput.Rate, Fade = 192; // 4 ms ramps hide the click at a cut
    private const double DuckRampSeconds = 0.03;
    private readonly RecordingProject project;
    private readonly WavTrack? mic, system;
    private WavTrack? music; private string? musicPath;
    private EditList edits; private EditState state;
    private VoiceCleaner cleaner = new(Rate); private Limiter limiter = new(Rate);
    private float[] m = [], s = [], mus = [], speedBuf = [];
    private float[]? duckEnvelope;

    private sealed class VoiceoverSlot(VoiceoverTrack track)
    {
        public VoiceoverTrack Track = track;
        public WavTrack? Wav;
        public VoiceCleaner Cleaner = new(Rate);
        public float[] Buf = [];
    }
    private readonly List<VoiceoverSlot> voiceovers = [];

    public long Position { get; private set; }
    public double Gain { get; set; } = 1;
    public long Length => (long)(OutputTimeline.Total(state, edits) * Rate);
    public bool HasSound => mic != null || system != null || music != null || voiceovers.Any(v => v.Wav != null);

    public SoundMix(RecordingProject project, EditState state)
    {
        this.project = project;
        this.state = state; edits = new EditList(state.Segments, state.Freezes);
        mic = Open(project, project.MicFile);
        system = Open(project, project.SystemFile);
        SyncMusic(state);
        SyncVoiceovers(state);
    }

    private static WavTrack? Open(RecordingProject p, string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        string path = p.PathOf(file);
        if (!File.Exists(path)) return null;
        try { return new WavTrack(path); } catch (Exception e) { AppLog.Write($"Sound track {file}: {e.Message}"); return null; }
    }

    private void SyncMusic(EditState next)
    {
        string? wanted = string.IsNullOrWhiteSpace(next.MusicFile) ? null : project.PathOf(next.MusicFile);
        if (string.Equals(wanted, musicPath, StringComparison.OrdinalIgnoreCase)) return;
        music?.Dispose(); music = null; musicPath = wanted; duckEnvelope = null;
        if (wanted != null && File.Exists(wanted))
        {
            try
            {
                music = new WavTrack(wanted);
                if (mic != null && next.MusicDucking) BuildDuckEnvelope();
            }
            catch (Exception e) { AppLog.Write($"Music track {wanted}: {e.Message}"); }
        }
    }

    /// <summary>Re-open voiceover files only when the list of files changed; settings always refresh.</summary>
    private void SyncVoiceovers(EditState next)
    {
        var wanted = next.Voiceovers ?? [];
        bool sameFiles = wanted.Count == voiceovers.Count
            && wanted.Zip(voiceovers).All(pair =>
                string.Equals(pair.First.File, pair.Second.Track.File, StringComparison.OrdinalIgnoreCase));
        if (sameFiles)
        {
            for (int i = 0; i < wanted.Count; i++) voiceovers[i].Track = wanted[i];
            return;
        }
        foreach (var slot in voiceovers) slot.Wav?.Dispose();
        voiceovers.Clear();
        foreach (var track in wanted)
        {
            var slot = new VoiceoverSlot(track);
            if (!string.IsNullOrWhiteSpace(track.File))
            {
                string path = project.PathOf(track.File);
                if (File.Exists(path))
                {
                    try { slot.Wav = new WavTrack(path); }
                    catch (Exception e) { AppLog.Write($"Voiceover track {track.File}: {e.Message}"); }
                }
                else AppLog.Write($"Voiceover file not found: {path}");
            }
            voiceovers.Add(slot);
        }
    }

    private void BuildDuckEnvelope()
    {
        if (mic == null) return;
        const int block = 480; // 10 ms at 48 kHz
        int n = (int)(mic.Frames / block);
        if (n <= 0) return;
        var levels = new float[n];
        var buf = new float[block * mic.Channels];
        for (int i = 0; i < n; i++)
        {
            mic.Read((long)i * block, buf);
            double sum = 0;
            for (int k = 0; k < buf.Length; k++) sum += buf[k] * buf[k];
            levels[i] = (float)Math.Sqrt(sum / buf.Length);
        }
        duckEnvelope = Silence.DuckingEnvelope(levels, 0.01);
    }

    public void Apply(EditState next)
    {
        state = next;
        edits = new EditList(next.Segments, next.Freezes);
        SyncMusic(next);
        SyncVoiceovers(next);
        if (next.MusicDucking && music != null && mic != null && duckEnvelope == null) BuildDuckEnvelope();
    }

    public void Seek(double output)
    {
        Position = Math.Clamp((long)(output * Rate), 0, Length);
        cleaner = new(Rate); limiter = new(Rate);
        foreach (var slot in voiceovers) slot.Cleaner = new(Rate);
    }

    private VoicePreset ActivePreset =>
        state.CleanVoice ? (state.VoicePreset == VoicePreset.Off ? VoicePreset.Clean : state.VoicePreset) : VoicePreset.Off;

    /// <summary>0..1 fade factor at time t for a span of the given length.</summary>
    private static double FadeFactor(double t, double span, double fadeIn, double fadeOut)
    {
        double g = 1;
        if (fadeIn > 0.001) g = Math.Min(g, Math.Clamp(t / fadeIn, 0, 1));
        if (fadeOut > 0.001) g = Math.Min(g, Math.Clamp((span - t) / fadeOut, 0, 1));
        return g;
    }

    /// <summary>
    /// Original-bus factor while a voiceover plays: 1 normally, ~0.15 when ducking,
    /// 0 when muting, with 30 ms ramps either side of the voiceover so it never clicks.
    /// </summary>
    private double VoiceoverDuckFactor(double outputT, double introDur)
    {
        double factor = 1;
        foreach (var slot in voiceovers)
        {
            if (slot.Wav == null || (!slot.Track.DuckOriginal && !slot.Track.MuteOriginal)) continue;
            double start = introDur + slot.Track.Start, end = start + slot.Wav.Seconds;
            if (outputT < start - DuckRampSeconds || outputT > end + DuckRampSeconds) continue;
            double cover = Math.Min(
                Math.Clamp((outputT - (start - DuckRampSeconds)) / DuckRampSeconds, 0, 1),
                Math.Clamp((end + DuckRampSeconds - outputT) / DuckRampSeconds, 0, 1));
            double target = slot.Track.MuteOriginal ? 0 : 0.15;
            factor = Math.Min(factor, 1 - (1 - target) * cover);
        }
        return factor;
    }

    /// <summary>Same curve as AudioPoints.GainAt, over a pre-sorted copy.</summary>
    private static double GainAtSorted(AudioPoint[] sorted, double t)
    {
        if (sorted.Length == 0) return 1;
        static double Gain(AudioPoint p) => double.IsFinite(p.Volume) ? Math.Clamp(p.Volume, 0, 2) : 1;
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

    /// <summary>Fills the span with stereo frames; past the end it is silent.</summary>
    public void Read(Span<float> stereo, bool master = true)
    {
        int frames = stereo.Length / 2; stereo.Clear();
        if (m.Length < frames) { m = new float[frames]; s = new float[frames * 2]; mus = new float[frames * 2]; }
        var voice = m.AsSpan(0, frames); var back = s.AsSpan(0, frames * 2); voice.Clear(); back.Clear();

        double introDur = OutputTimeline.IntroDuration(state);
        double mainDur = edits.Duration;
        double totalDur = OutputTimeline.Total(state, edits);
        long introFrames = (long)Math.Round(introDur * Rate);

        // Original mic/system, offset by the intro; freeze blocks stay silent.
        var blocks = edits.Blocks().ToList();
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.Frozen) continue;
            long at = introFrames + (long)Math.Round(block.OutStart * Rate);
            long length = (long)Math.Round(block.OutDuration * Rate);
            long a = Math.Max(Position, at), b = Math.Min(Position + frames, at + length);
            if (b <= a) continue;
            int o = (int)(a - Position), n = (int)(b - a);
            long source = (long)Math.Round(block.SrcStart * Rate) + (long)((a - at) * block.Speed);
            if (Math.Abs(block.Speed - 1.0) < 1e-4)
            {
                ReadTrack(mic, source, voice.Slice(o, n), 1);
                ReadTrack(system, source, back.Slice(o * 2, n * 2), 2);
            }
            else
            {
                ReadTrackResampled(mic, source, voice.Slice(o, n), 1, block.Speed);
                ReadTrackResampled(system, source, back.Slice(o * 2, n * 2), 2, block.Speed);
            }
            bool cutBefore = i > 0 && IsDiscontinuity(blocks[i - 1], block);
            bool cutAfter = i + 1 < blocks.Count && IsDiscontinuity(block, blocks[i + 1]);
            for (int k = 0; k < n; k++)
            {
                long inside = a - at + k, left = length - 1 - inside; float g = 1;
                if (cutBefore && inside < Fade) g = inside / (float)Fade; if (cutAfter && left < Fade) g = Math.Min(g, left / (float)Fade);
                if (g < 1) { voice[o + k] *= g; back[2 * (o + k)] *= g; back[2 * (o + k) + 1] *= g; }
            }
        }
        cleaner.Preset = ActivePreset;
        if (mic != null) cleaner.Process(voice);

        float mv = (float)(state.MicVolume * Gain), sv = (float)(state.SystemVolume * Gain);
        bool envelope = (state.AudioPoints is { Count: > 0 })
            || state.AudioFadeInSeconds > 0.001 || state.AudioFadeOutSeconds > 0.001
            || voiceovers.Any(v => v.Wav != null && (v.Track.DuckOriginal || v.Track.MuteOriginal));
        if (!envelope)
        {
            for (int i = 0; i < frames; i++) { stereo[2 * i] = voice[i] * mv + back[2 * i] * sv; stereo[2 * i + 1] = voice[i] * mv + back[2 * i + 1] * sv; }
        }
        else
        {
            // Sorted once per block: AudioPoints.GainAt sorts on every call,
            // which would allocate per sample in this loop.
            var points = state.AudioPoints is { Count: > 0 }
                ? state.AudioPoints.Where(p => p != null && double.IsFinite(p.Time)).OrderBy(p => p.Time).ToArray()
                : [];
            for (int i = 0; i < frames; i++)
            {
                double outputT = (Position + i) / (double)Rate;
                double mainT = outputT - introDur;
                double g = GainAtSorted(points, Math.Clamp(mainT, 0, mainDur))
                    * FadeFactor(mainT, mainDur, state.AudioFadeInSeconds, state.AudioFadeOutSeconds)
                    * VoiceoverDuckFactor(outputT, introDur);
                float fg = (float)g;
                stereo[2 * i] = (voice[i] * mv + back[2 * i] * sv) * fg;
                stereo[2 * i + 1] = (voice[i] * mv + back[2 * i + 1] * sv) * fg;
            }
        }

        // Voiceovers, each cleaned like the mic, placed in main-output time.
        foreach (var slot in voiceovers)
        {
            if (slot.Wav == null) continue;
            long start = introFrames + (long)Math.Round(slot.Track.Start * Rate);
            long a = Math.Max(Position, start), b = Math.Min(Position + frames, start + slot.Wav.Frames);
            if (b <= a) continue;
            int o = (int)(a - Position), n = (int)(b - a);
            if (slot.Buf.Length < n) slot.Buf = new float[n];
            var buf = slot.Buf.AsSpan(0, n); buf.Clear();
            ReadTrack(slot.Wav, a - start, buf, 1);
            slot.Cleaner.Preset = ActivePreset;
            slot.Cleaner.Process(buf);
            float vg = (float)(slot.Track.Volume * Gain);
            for (int k = 0; k < n; k++)
            {
                stereo[2 * (o + k)] += buf[k] * vg;
                stereo[2 * (o + k) + 1] += buf[k] * vg;
            }
        }

        // Music runs across the whole output (intro and outro included), looping.
        if (music != null && state.MusicVolume > 0.001 && music.Frames > 0)
        {
            var mSpan = mus.AsSpan(0, frames * 2);
            long mPos = Position % music.Frames;
            if (mPos + frames <= music.Frames) ReadTrack(music, mPos, mSpan, 2);
            else
            {
                int first = (int)(music.Frames - mPos);
                ReadTrack(music, mPos, mSpan.Slice(0, first * 2), 2);
                ReadTrack(music, 0, mSpan.Slice(first * 2), 2);
            }
            float baseGain = (float)(state.MusicVolume * Gain);
            bool musicFades = state.MusicFadeInSeconds > 0.001 || state.MusicFadeOutSeconds > 0.001;
            for (int i = 0; i < frames; i++)
            {
                double outputT = (Position + i) / (double)Rate;
                float duck = 1f;
                if (state.MusicDucking && duckEnvelope != null)
                {
                    double mainT = outputT - introDur;
                    if (mainT >= 0 && mainT < mainDur && !edits.IsFrozenAt(mainT, out _))
                    {
                        double srcT = edits.ToSource(mainT);
                        int blockIdx = Math.Clamp((int)(srcT * 100), 0, duckEnvelope.Length - 1);
                        duck = duckEnvelope[blockIdx];
                    }
                }
                float g = baseGain * duck;
                if (musicFades)
                    g *= (float)FadeFactor(outputT, totalDur, state.MusicFadeInSeconds, state.MusicFadeOutSeconds);
                stereo[2 * i] += mSpan[2 * i] * g;
                stereo[2 * i + 1] += mSpan[2 * i + 1] * g;
            }
        }

        if (master) limiter.Process(stereo);
        Position += frames;
    }

    /// <summary>True where the source jumps (a cut) or a freeze starts/ends: needs a click-hiding ramp.</summary>
    private static bool IsDiscontinuity(
        (double OutStart, double OutDuration, double SrcStart, double Speed, bool Frozen) prev,
        (double OutStart, double OutDuration, double SrcStart, double Speed, bool Frozen) next)
    {
        if (prev.Frozen || next.Frozen) return true;
        double expected = prev.SrcStart + prev.OutDuration * prev.Speed;
        return Math.Abs(next.SrcStart - expected) > 0.01;
    }

    private void ReadTrackResampled(WavTrack? track, long startPos, Span<float> output, int channels, double speed)
    {
        if (track == null) return;
        int outFrames = output.Length / channels;
        int srcFrames = (int)Math.Ceiling(outFrames * speed) + 2;
        int needed = srcFrames * channels;
        if (speedBuf.Length < needed) speedBuf = new float[needed];
        var src = speedBuf.AsSpan(0, needed);
        ReadTrack(track, startPos, src, channels);
        for (int i = 0; i < outFrames; i++)
        {
            double p = i * speed;
            int idx = Math.Clamp((int)p, 0, Math.Max(0, srcFrames - 2));
            float frac = (float)(p - idx);
            for (int c = 0; c < channels; c++)
            {
                float a = src[idx * channels + c];
                float b = src[(idx + 1) * channels + c];
                output[i * channels + c] = a + (b - a) * frac;
            }
        }
    }

    private float[] temp = [];
    private void ReadTrack(WavTrack? track, long position, Span<float> output, int channels)
    {
        if (track == null) return;
        if (track.Channels == channels) { track.Read(position, output); return; }
        int frames = output.Length / channels; if (temp.Length < frames * track.Channels) temp = new float[frames * track.Channels];
        track.Read(position, temp.AsSpan(0, frames * track.Channels));
        for (int i = 0; i < frames; i++)
            if (channels == 1) output[i] = (temp[2 * i] + temp[2 * i + 1]) / 2; else output[2 * i] = output[2 * i + 1] = temp[i];
    }

    /// <summary>
    /// Gain that brings the finished video to the level social platforms play at (-14 LUFS).
    /// Reads the whole output timeline, so intro/outro music and voiceovers count too.
    /// </summary>
    public static double LoudnessGain(RecordingProject project, EditState state, CancellationToken cancel)
    {
        if (!state.EvenLoudness) return 1;
        using var mix = new SoundMix(project, state); if (!mix.HasSound) return 1;
        var meter = new LoudnessMeter(); var block = new float[Rate / 5 * 2];
        while (mix.Position < mix.Length) { cancel.ThrowIfCancellationRequested(); mix.Read(block, master: false); meter.Add(block); }
        return meter.Integrated() is { } lufs ? Math.Pow(10, Math.Clamp(-14 - lufs, -15, 20) / 20) : 1;
    }

    public void Dispose()
    {
        mic?.Dispose(); system?.Dispose(); music?.Dispose();
        foreach (var slot in voiceovers) slot.Wav?.Dispose();
    }
}

sealed record ExportOptions(string Path, AspectRatio Aspect, int ShortSide, int Fps, VideoCodec Codec, int Quality)
{
    /// <summary>ShortSide == 0 outputs True Native 1:1 pixels for the recorded screen and aspect.</summary>
    public Size SizeFor(int sourceW = 0, int sourceH = 0)
    {
        var (w, h) = ShortSide == 0 && sourceW > 0 && sourceH > 0
            ? VideoFormats.NativeOutput(sourceW, sourceH, Aspect)
            : VideoFormats.OutputSize(Aspect, ShortSide == 0 ? 1080 : ShortSide);
        return new Size(w, h);
    }
}

static class Exporter
{
    /// <summary>
    /// 4.0: cleared while a recording runs, so a background export (the automatic MP4) waits and the
    /// recording keeps the whole machine. Set again when the recording ends.
    /// </summary>
    public static readonly ManualResetEventSlim Go = new(true);

    public static void Run(RecordingProject project, EditState state, ExportOptions options, IProgress<double>? progress, CancellationToken cancel, bool hardware = true)
    {
        var edit = state.Clone(); (edit.AspectW, edit.AspectH) = (options.Aspect.W, options.Aspect.H);
        var edits = new EditList(edit.Segments, edit.Freezes);
        double totalDuration = OutputTimeline.Total(edit, edits);
        int total = Math.Max(1, (int)Math.Round(totalDuration * options.Fps));
        var size = options.SizeFor(project.Width, project.Height);
        (int W, int H)? exactBase = options.ShortSide == 0
            && VideoFormats.NativeFits(project.Width, project.Height, options.Aspect)
            && size.Width <= project.Width && size.Height <= project.Height
            ? (size.Width, size.Height) : null;
        string temp = options.Path + ".exporting.mp4"; var watch = System.Diagnostics.Stopwatch.StartNew();
        double gain = SoundMix.LoudnessGain(project, edit, cancel);
        bool keepTemp = false; string gpuName = "";
        try
        {
            using (var gpu = Gpu.Fastest())
            using (var renderer = new ProjectRenderer(gpu, project, edit, exactBase))
            using (var mix = new SoundMix(project, edit) { Gain = gain })
            using (var writer = VideoFileWriter.Create(gpu, temp, size.Width, size.Height, options.Fps, options.Codec,
                VideoFileWriter.Bitrate(size.Width, size.Height, options.Fps, options.Codec, options.Quality), mix.HasSound, false, VideoFormats.KeyframeSeconds(options.Quality), hardware, options.Quality, realTime: false))
            using (var pool = new TexturePool(gpu, size.Width, size.Height))
            {
                gpuName = gpu.AdapterName;
                var block = new float[960 * 2]; long soundEnd = (long)(total / (double)options.Fps * AudioInput.Rate);
                for (int i = 0; i < total; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!Go.IsSet) Go.Wait(cancel);
                    double t = i / (double)options.Fps;
                    while (mix.HasSound && mix.Position < soundEnd && mix.Position / (double)AudioInput.Rate < t + 0.4)
                    {
                        long at = mix.Position; var part = block.AsSpan(0, (int)Math.Min(960, soundEnd - at) * 2);
                        mix.Read(part); writer.WriteAudio(part, at);
                    }
                    TexturePool.Frame? frame; int waited = 0;
                    while ((frame = pool.Rent()) == null)
                    {
                        cancel.ThrowIfCancellationRequested(); Thread.Sleep(1);
                        if (++waited > 20_000) throw new TimeoutException("The encoder stopped responding.");
                    }
                    renderer.DrawOutput(frame.Target, size, t + 0.0001); writer.WriteVideo(frame.Texture, t); frame.Return();
                    if (i % 10 == 0) progress?.Report(i / (double)total);
                }
                writer.Finish();
            }
            if (!VideoFileWriter.HasVideoSample(temp))
            {
                keepTemp = true;
                throw new IOException(Loc.T(
                    $"Export produced no playable video samples. The working file was kept at {temp}.",
                    $"لم يُنتج التصدير أي عينات فيديو قابلة للتشغيل. احتفظ البرنامج بالملف المؤقت في {temp}."));
            }
            File.Move(temp, options.Path, true); progress?.Report(1);
            AppLog.Write($"Exported '{System.IO.Path.GetFileName(options.Path)}' {size.Width}x{size.Height}@{options.Fps} on {gpuName} {totalDuration:0.0}s in {watch.Elapsed.TotalSeconds:0.0}s, gain {20 * Math.Log10(gain):0.0} dB");
        }
        catch { if (!keepTemp) { try { File.Delete(temp); } catch { } } throw; }
    }

    /// <summary>Render a single PNG thumbnail at source time t.</summary>
    public static void SaveSnapshot(RecordingProject project, EditState state, double sourceTime, string pngPath, int shortSide = 1080)
    {
        var (w, h) = VideoFormats.OutputSize(state.Aspect, shortSide);
        var size = new Size(w, h);
        using var gpu = Gpu.Default();
        using var renderer = new ProjectRenderer(gpu, project, state);
        using var target = gpu.CreateTexture(size.Width, size.Height);
        using var wrapped = gpu.Wrap(target, true);
        using var staging = gpu.CreateTexture(size.Width, size.Height, Vortice.Direct3D11.BindFlags.None, Vortice.Direct3D11.ResourceUsage.Staging, Vortice.Direct3D11.CpuAccessFlags.Read);
        renderer.Draw(wrapped, size, sourceTime);
        var pixels = new byte[size.Width * size.Height * 4];
        using (gpu.Lock())
        {
            gpu.Context.CopyResource(staging, target);
            var map = gpu.Context.Map(staging, 0, Vortice.Direct3D11.MapMode.Read);
            for (int y = 0; y < size.Height; y++) System.Runtime.InteropServices.Marshal.Copy(map.DataPointer + y * (int)map.RowPitch, pixels, y * size.Width * 4, size.Width * 4);
            gpu.Context.Unmap(staging, 0);
        }
        using var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        var bits = bmp.LockBits(new Rectangle(0, 0, size.Width, size.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
        bmp.UnlockBits(bits);
        bmp.Save(pngPath, ImageFormat.Png);
    }

    /// <summary>Make any video editable: the file is used where it is, its sound is extracted next to the project.</summary>
    public static RecordingProject Import(string video, string projectsFolder, CancellationToken cancel = default)
    {
        var (size, fps) = MediaFile.VideoInfo(video); double duration = MediaFile.Duration(video);
        string folder = Recorder.FreeName(System.IO.Path.Combine(projectsFolder, System.IO.Path.GetFileNameWithoutExtension(video) + RecordingProject.Extension)); Directory.CreateDirectory(folder);
        var project = new RecordingProject
        {
            Folder = folder, Name = System.IO.Path.GetFileNameWithoutExtension(video), ScreenFile = System.IO.Path.GetFullPath(video), Width = size.Width, Height = size.Height,
            Fps = Math.Clamp((int)Math.Round(fps), 10, 60), Duration = duration, SeparateCursor = false, Complete = true
        };
        var match = new[] { (9, 16), (16, 9), (1, 1), (4, 5), (3, 4), (4, 3), (21, 9) }.MinBy(a => Math.Abs(Math.Log(a.Item1 / (double)a.Item2 * size.Height / size.Width)));
        (project.Edit.AspectW, project.Edit.AspectH) = match;
        project.Edit.Follow = false; project.Edit.Ripple = false; project.Edit.CleanVoice = false; project.Edit.SystemVolume = 1; project.Edit.Segments = [new Segment(0, duration)];
        // One mixed track: treat it as the voice so pauses and captions work on it.
        if (MediaFile.ExtractAudio(video, System.IO.Path.Combine(folder, "microphone.wav"), cancel)) project.MicFile = "microphone.wav"; else File.Delete(System.IO.Path.Combine(folder, "microphone.wav"));
        project.Save(); return project;
    }
}
