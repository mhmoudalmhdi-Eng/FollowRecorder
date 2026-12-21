// Integration tests that use the real graphics card, encoder, desktop and sound devices.
// usage: EngineTests <command> <output folder> [options]
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using FollowCore;
using FollowRecorder;
using FollowRecorder.Engine;

namespace EngineTests;

static class Program
{
    [DllImport("user32.dll")] static extern void mouse_event(uint f, int x, int y, uint d, IntPtr e);
    static Rectangle Monitor => System.Windows.Forms.Screen.PrimaryScreen!.Bounds;

    [STAThread]
    static int Main(string[] a)
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        AppLog.Echo = true; string dir = a[1]; if (!File.Exists(dir)) Directory.CreateDirectory(dir);
        try
        {
            switch (a[0])
            {
                case "encode": Encode(dir); break;
                case "fidelity": return Fidelity.Run(dir);
                case "master": return Fidelity.Master(dir);
                case "throughput": return Fidelity.Throughput(dir);
                case "quality": Quality(dir); break;
                case "hooks": Hooks(); break;
                case "devices": Devices(dir); break;
                case "record": Record(dir, a[2] == "project" ? RecordMode.Project : RecordMode.Video, int.Parse(a[3]), double.Parse(a[4]), int.Parse(a[5]), a.Contains("nodxgi"), a.Contains("sw"), a.Contains("pause"), a.Contains("all"), a.Contains("cam")); break;
                case "edit": Edit(dir); break;
                case "export": // export <project folder> <out.mp4> [ratio W:H] [short side] [H264|Hevc|Hevc444]: a real project through the editor's renderer
                    {
                        var q = RecordingProject.Load(dir); var r = a.Length > 3 ? a[3].Split(':') : ["16", "9"];
                        var watch = Stopwatch.StartNew();
                        Exporter.Run(q, q.Edit, new ExportOptions(a[2], new(int.Parse(r[0]), int.Parse(r[1])), a.Length > 4 ? int.Parse(a[4]) : 1080, 60, a.Length > 5 ? Enum.Parse<VideoCodec>(a[5]) : VideoCodec.H264, 2), null, default);
                        Console.WriteLine($"exported {a[2]} from {q.ScreenFile} ({q.Duration:0.00} s) in {watch.Elapsed.TotalSeconds:0.0} s");
                        break;
                    }
                case "model": // downloads a speech model into FOLLOWRECORDER_HOME: model <folder> ggml-base.bin
                    var chosen = SpeechModels.Find(a[2]); var clock = System.Diagnostics.Stopwatch.StartNew(); double seen = 0;
                    SpeechModels.Download(chosen, new Progress<double>(v => seen = Math.Max(seen, v)), default).GetAwaiter().GetResult();
                    Console.WriteLine($"{chosen.File} installed={SpeechModels.Installed(chosen)} {new FileInfo(SpeechModels.PathOf(chosen)).Length} bytes in {clock.Elapsed.TotalSeconds:0}s, progress reached {seen:0.00}"); break;
                case "captions": Captions(dir, a[2], a.Length > 3 ? a[3] : "auto"); break;
                case "captions-ui": return UiTests.RunCaptions(dir);
                case "guide": return GuideShots.Run(dir);
                case "video": return GuideShots.RunVideo(dir);
                case "session": return UiTests.RunSession(dir);
                case "ui": return UiTests.Run(dir);
                case "app": return AppTests.Run(dir);
                case "measure": // only looks: which parts of the screen show this program
                {
                    var window = WindowList.Find(a[2], IntPtr.Zero); if (window == IntPtr.Zero) { Console.WriteLine(a[2] + " is not open"); return 2; }
                    var screen = System.Windows.Forms.Screen.FromHandle(window).Bounds; var mask = new AppMask(new AppSource(a[2], a[2], window, false), screen);
                    var watch = Stopwatch.StartNew(); AppView v = AppView.Nothing; for (int i = 0; i < 50; i++) v = mask.Measure();
                    Console.WriteLine($"{a[2]}: visible {Regions.Area(v.Visible) / (screen.Width * screen.Height) * 100:0.0}% of the screen in {v.Visible.Count} parts, window {v.Bounds}, in front {v.Foreground}, away {v.Away}, {watch.Elapsed.TotalMilliseconds / 50:0.00} ms each");
                    break;
                }
                case "windows":
                    foreach (var h in WindowList.TopToBottom())
                    {
                        if (!WindowList.OnScreen(h)) continue; var r = WindowList.Bounds(h); if (r.W * r.H < 1) continue;
                        Console.WriteLine($"{h:X} {System.IO.Path.GetFileName(WindowList.PathOf(WindowList.ProcessOf(h)))} [{WindowList.ClassOf(h)}] {r.X},{r.Y} {r.W}x{r.H} caption={WindowList.HasCaption(h)} owner={WindowList.Owner(h):X}");
                    }
                    break;
                case "recover": foreach (var e in Recovery.Pending(dir)) Console.WriteLine("recovered: " + Recovery.Recover(e)); break;
                default: Console.WriteLine("unknown"); return 2;
            }
            return 0;
        }
        catch (Exception e) { Console.WriteLine("FAILED " + e); return 1; }
    }

    /// <summary>Known colours in known corners, a flash and a beep once per second.</summary>
    static void Encode(string dir)
    {
        using var gpu = Gpu.Default(); Console.WriteLine("GPU " + gpu.AdapterName);
        foreach (var (name, codec, hw) in new[] { ("h264-gpu", VideoCodec.H264, true), ("hevc-gpu", VideoCodec.Hevc, true), ("h264-cpu", VideoCodec.H264, false) })
        {
            const int w = 1080, h = 1920, fps = 30, seconds = 4; string temp = Path.Combine(dir, name + ".recording.mp4"), final = Path.Combine(dir, name + ".mp4"); File.Delete(final);
            var watch = Stopwatch.StartNew();
            using (var writer = VideoFileWriter.Create(gpu, temp, w, h, fps, codec, VideoFileWriter.Bitrate(w, h, fps, codec, 1), true, true, 2, hw))
            using (var pool = new TexturePool(gpu, w, h))
            {
                var d = gpu.D2D; var samples = new float[1600 * 2]; int starved = 0;
                for (int i = 0; i < fps * seconds; i++)
                {
                    TexturePool.Frame? f; while ((f = pool.Rent()) == null) { starved++; Thread.Sleep(1); }
                    using (gpu.Lock())
                    {
                        d.Target = f.Target; d.BeginDraw(); d.Clear(new Vortice.Mathematics.Color4(.5f, .5f, .5f, 1));
                        void Box(float x, float y, float bw, float bh, float r, float g, float b) { using var br = d.CreateSolidColorBrush(new Vortice.Mathematics.Color4(r, g, b, 1)); d.FillRectangle(new Vortice.RawRectF(x, y, x + bw, y + bh), br); }
                        Box(0, 0, 300, 300, 1, 0, 0); Box(w - 300, 0, 300, 300, 0, 1, 0); Box(0, h - 300, 300, 300, 0, 0, 1); Box(w - 300, h - 300, 300, 300, 1, 1, 1);
                        if (i % fps == 0) Box(340, 760, 400, 400, 1, 1, 1);
                        d.EndDraw(); d.Target = null;
                    }
                    writer.WriteVideo(f.Texture, i / (double)fps); f.Return();
                    for (int k = 0; k < 1600; k++) samples[2 * k] = samples[2 * k + 1] = i % fps == 0 ? (float)(.5 * Math.Sin(2 * Math.PI * 1000 * k / 48000)) : 0;
                    writer.WriteAudio(samples, i * 1600L);
                }
                writer.Finish(); Console.WriteLine($"{name}: {writer.Description} {fps * seconds / watch.Elapsed.TotalSeconds:0} fps, starved {starved}");
            }
            double len = VideoFileWriter.Remux(temp, final); Console.WriteLine($"  remuxed {len:0.000}s");
        }
    }

    // Windows-only synthetic fine-line fixture (3.2.0, extended 3.4.0 with HEVC 4:4:4)
    // test but with our lean Peak-VBR numbers). Identical raster sequence for
    // Smaller/Balanced/Best: still, then dense 1px line work moving under a
    // fixed 13px text header. Verifies codec, dimensions, approximate fps and
    // duration, and prints sizes so quality tiers can be compared. NOT run on
    // Linux; run on Windows: EngineTests quality <empty folder>
    static void Quality(string dir)
    {
        using var gpu = Gpu.Default();
        var cases = new[] { ("smaller", 0, true, 1920, 1080, 30, VideoCodec.H264), ("balanced", 1, true, 1920, 1080, 30, VideoCodec.H264),
            ("best", 2, true, 1920, 1080, 30, VideoCodec.H264), ("cpu-portrait", 1, false, 1080, 1920, 30, VideoCodec.H264),
            ("fps24", 1, true, 1280, 720, 24, VideoCodec.H264), ("fps60", 1, true, 1280, 720, 60, VideoCodec.H264),
            ("hevc444", 1, true, 864, 1080, 30, VideoCodec.Hevc444) };
        foreach (var (name, preset, hw, w, h, fps, codec) in cases)
        {
            string temp = Path.Combine(dir, $"fixture-{name}.recording.mp4"), final = Path.Combine(dir, $"fixture-{name}.mp4");
            if (File.Exists(temp) || File.Exists(final)) throw new IOException("Use an empty test folder to avoid overwriting existing clips.");
            int mean = VideoFileWriter.Bitrate(w, h, fps, codec, preset);
            using (var writer = VideoFileWriter.Create(gpu, temp, w, h, fps, codec,
                mean, true, true, VideoFormats.KeyframeSeconds(preset), hw, preset))
            using (var pool = new TexturePool(gpu, w, h))
            using (var white = gpu.D2D.CreateSolidColorBrush(new Vortice.Mathematics.Color4(1, 1, 1, 1)))
            using (var cyan = gpu.D2D.CreateSolidColorBrush(new Vortice.Mathematics.Color4(.1f, .8f, .9f, 1)))
            using (var red = gpu.D2D.CreateSolidColorBrush(new Vortice.Mathematics.Color4(.96f, .22f, .2f, 1)))
            using (var font = gpu.DWrite.CreateTextFormat("Consolas", Vortice.DirectWrite.FontWeight.Regular,
                Vortice.DirectWrite.FontStyle.Normal, 13))
            {
                int frames = fps * 6, audioFrames = 48_000 / fps;
                var samples = new float[2 * audioFrames];
                for (int i = 0; i < frames; i++)
                {
                    TexturePool.Frame? frame; int waited = 0;
                    while ((frame = pool.Rent()) == null)
                    {
                        if (++waited > 5_000) throw new TimeoutException("Encoder never released a frame");
                        Thread.Sleep(1);
                    }
                    using (gpu.Lock())
                    {
                        var d = gpu.D2D; d.Target = frame.Target; d.BeginDraw();
                        d.Clear(new Vortice.Mathematics.Color4(.10f, .10f, .13f, 1));
                        d.DrawText("LINE | STA 12+340.00 | OFFSET -1.250 m | ELEV 48.036 m", font,
                            new Vortice.RawRectF(20, 14, w - 20, 70), white);
                        int dx = Math.Max(0, i - 3 * fps) * 3;
                        for (int j = 0; j < 90; j++)
                        {
                            int x = 14 + (j * 29 + dx) % (w - 46), y = 82 + (j * 37) % (h - 120);
                            d.FillRectangle(new Vortice.RawRectF(x, y, x + 1, Math.Min(h - 17, y + 128)), j % 3 == 0 ? cyan : white);
                            d.FillRectangle(new Vortice.RawRectF(x, y, Math.Min(w - 17, x + 180), y + 1), j % 3 == 0 ? red : white);
                        }
                        d.EndDraw(); d.Target = null;
                    }
                    writer.WriteVideo(frame.Texture, i / (double)fps); frame.Return();
                    for (int k = 0; k < audioFrames; k++)
                        samples[2 * k] = samples[2 * k + 1] = (float)(.08 * Math.Sin(2 * Math.PI * 440 * (i * audioFrames + k) / 48_000));
                    writer.WriteAudio(samples, (long)i * audioFrames);
                }
                writer.Finish(); Console.WriteLine($"{name}: {writer.Description}");
            }
            double duration = VideoFileWriter.Remux(temp, final);
            var (size, rate) = MediaFile.VideoInfo(final);
            bool sizeOk = size == new Size(w, h) || (codec == VideoCodec.Hevc444 && size.Width == w && Math.Abs(size.Height - h) <= 16);
            if (!sizeOk || Math.Abs(rate - fps) > 0.3 || Math.Abs(duration - 6) > 0.15 || !VideoFileWriter.HasVideoSample(final))
                throw new InvalidDataException($"{name}: unexpected size {size}, fps {rate}, duration {duration:0.000}, or missing video sample.");
            using (var reader = Vortice.MediaFoundation.MediaFactory.MFCreateSourceReaderFromURL(final, null))
            using (var video = reader.GetNativeMediaType(Vortice.MediaFoundation.SourceReaderIndex.FirstVideoStream, 0))
            using (var audio = reader.GetNativeMediaType(Vortice.MediaFoundation.SourceReaderIndex.FirstAudioStream, 0))
            {
                var expectedSub = codec == VideoCodec.H264 ? Vortice.MediaFoundation.VideoFormatGuids.H264 : Vortice.MediaFoundation.VideoFormatGuids.Hevc;
                var actualSub = video.GetGUID(Vortice.MediaFoundation.MediaTypeAttributeKeys.Subtype);
                if ((codec == VideoCodec.Hevc444 ? (actualSub != Vortice.MediaFoundation.VideoFormatGuids.Hevc && actualSub != Vortice.MediaFoundation.VideoFormatGuids.H264) : actualSub != expectedSub) ||
                    audio.GetGUID(Vortice.MediaFoundation.MediaTypeAttributeKeys.Subtype) != Vortice.MediaFoundation.AudioFormatGuids.Aac)
                    throw new InvalidDataException("Unexpected encoded stream format.");
            }
            if (codec == VideoCodec.Hevc444)
            {
                using var vr = new VideoReader(gpu, final);
                if (vr.Size.Width != w || Math.Abs(vr.Size.Height - h) > 16 || !vr.SeekTo(1.0))
                    throw new InvalidDataException($"hevc444 VideoReader decode failed: size={vr.Size}");
            }
            File.Delete(temp);
            long bytes = new FileInfo(final).Length;
            Console.WriteLine($"PASS {name}: {size.Width}x{size.Height} {rate:0.##} fps, {duration:0.000}s, {bytes} bytes " +
                $"({bytes * 10.0 / 1e6:0.0} MB/min actual; requested Mean {mean / 1e6:0.00} / Peak {VideoFormats.EncoderMaxBitrate(mean) / 1e6:0.00} Mbit/s)");
        }
    }

    static void Hooks()
    {
        static string Moves() { var r = new List<string>(); for (int i = 0; i < 6; i++) { var s = Stopwatch.StartNew(); mouse_event(1, i % 2 == 0 ? 1 : -1, 0, 0, IntPtr.Zero); r.Add(s.Elapsed.TotalMilliseconds.ToString("0.0")); Thread.Sleep(5); } return string.Join(" ", r); }
        var clock = new RecordingClock(); clock.Start();
        Console.WriteLine("mouse latency without hooks ms: " + Moves());
        using (new InputHooks(clock, true)) Console.WriteLine("mouse latency with hooks ms:    " + Moves());
        void Expect(string? got, string? want) => Console.WriteLine((got == want ? "PASS " : "FAIL ") + (want ?? "(hidden)") + " got " + (got ?? "(hidden)"));
        Expect(InputHooks.LabelFor('Z', true, false, false, false, false), "Ctrl + Z"); Expect(InputHooks.LabelFor('A', false, false, false, false, false), null);
        Expect(InputHooks.LabelFor('A', false, false, true, false, false), null); Expect(InputHooks.LabelFor(0x20, false, false, false, false, false), null);
        Expect(InputHooks.LabelFor(0x08, false, false, false, false, false), null); Expect(InputHooks.LabelFor(0x0D, false, false, false, false, false), "Enter");
        Expect(InputHooks.LabelFor('E', true, true, false, false, true), null); Expect(InputHooks.LabelFor(0x74, false, false, true, false, false), "Shift + F5"); Expect(InputHooks.LabelFor('S', true, false, true, false, false), "Ctrl + Shift + S");
    }

    static void Devices(string dir)
    {
        foreach (var m in AudioDevice.Microphones()) Console.WriteLine("mic: " + m.Name);
        foreach (var c in CameraDevice.All()) Console.WriteLine("camera: " + c.Name);
        // Counts samples only; nothing heard by the microphone is kept.
        var clock = new RecordingClock(); clock.Start(); var watch = Stopwatch.StartNew();
        using (var mic = new AudioInput(false, null, clock)) { Thread.Sleep(2000); Console.WriteLine($"mic samples in 2 s: {mic.Received} corrections {mic.Timeline.Corrections} problem {mic.Problem}"); }
        using (var sys = new AudioInput(true, null, clock)) { Thread.Sleep(1000); watch.Restart(); }
        Latency(); Console.WriteLine($"system input closed in {watch.ElapsedMilliseconds} ms");
        foreach (var (n, c) in new[] { ("arrow", System.Windows.Forms.Cursors.Arrow), ("ibeam", System.Windows.Forms.Cursors.IBeam), ("hand", System.Windows.Forms.Cursors.Hand), ("cross", System.Windows.Forms.Cursors.Cross) })
            if (CursorApi.Render(c.Handle) is { } r) { r.Image.Save(Path.Combine(dir, "cursor-" + n + ".png")); Console.WriteLine($"cursor {n} {r.Image.Width}x{r.Image.Height} hot {r.HotX},{r.HotY}"); }
    }

    /// <summary>
    /// A synthetic 12 s project whose picture encodes its own time (a moving bar) and whose voice has a click
    /// at every second, so framing, cuts, captions and sync of the exported file can be measured exactly.
    /// </summary>
    static void Edit(string dir)
    {
        string folder = Path.Combine(dir, "synthetic.followproj"); if (Directory.Exists(folder)) Directory.Delete(folder, true); Directory.CreateDirectory(folder);
        const int w = 1920, h = 1080, fps = 30, seconds = 12; using (var gpu = Gpu.Default())
        {
            void Make(string file, int vw, int vh, Action<Vortice.Direct2D1.ID2D1DeviceContext, double> draw)
            {
                string temp = file + ".tmp.mp4"; using (var writer = VideoFileWriter.Create(gpu, temp, vw, vh, fps, VideoCodec.H264, 12_000_000, false, true, 1)) using (var pool = new TexturePool(gpu, vw, vh))
                    for (int i = 0; i < fps * seconds; i++)
                    {
                        TexturePool.Frame? f; while ((f = pool.Rent()) == null) Thread.Sleep(1);
                        using (gpu.Lock()) { gpu.D2D.Target = f.Target; gpu.D2D.BeginDraw(); draw(gpu.D2D, i / (double)fps); gpu.D2D.EndDraw(); gpu.D2D.Target = null; }
                        writer.WriteVideo(f.Texture, i / (double)fps); f.Return();
                    }
                VideoFileWriter.Remux(temp, file); File.Delete(temp);
            }
            void Fill(Vortice.Direct2D1.ID2D1DeviceContext d, float x, float y, float bw, float bh, float r, float g, float b) { using var br = d.CreateSolidColorBrush(new Vortice.Mathematics.Color4(r, g, b, 1)); d.FillRectangle(new Vortice.RawRectF(x, y, x + bw, y + bh), br); }
            Make(Path.Combine(folder, "screen.mp4"), w, h, (d, t) =>
            {
                d.Clear(new Vortice.Mathematics.Color4(.92f, .94f, .97f, 1));
                for (int gx = 0; gx < w; gx += 120) for (int gy = 0; gy < h; gy += 120) if ((gx / 120 + gy / 120) % 2 == 0) Fill(d, gx, gy, 120, 120, gx / (float)w, .55f, gy / (float)h);
                if (t % 1 < .0999) Fill(d, 0, 0, w, h, 1, 0, 1); // flash each second
            });
            Make(Path.Combine(folder, "webcam.mp4"), 640, 480, (d, t) => { d.Clear(new Vortice.Mathematics.Color4(.1f, .35f, .3f, 1)); Fill(d, 0, 0, 320, 480, .95f, .75f, .2f); });
        }
        using (var wav = new WavWriter(Path.Combine(folder, "microphone.wav"), 48000, 1))
        {
            var f = new float[48000 * seconds]; var rnd = new Random(5);
            for (int i = 0; i < f.Length; i++) { double t = i / 48000.0; bool talk = t is < 3 or > 5 and < 9 or > 10; f[i] = (float)((rnd.NextDouble() - .5) * .002 + (talk ? .06 * Math.Sin(2 * Math.PI * 180 * t) : 0) + (t % 1 < .1 ? .2 * Math.Sin(2 * Math.PI * 1000 * t) : 0)); }
            wav.Write(f);
        }
        var p = new RecordingProject { Folder = folder, Name = "synthetic", Width = w, Height = h, Duration = seconds, MicFile = "microphone.wav", WebcamFile = "webcam.mp4", Complete = true };
        var lib = new CursorLibrary(null, folder); lib.IdOf(System.Windows.Forms.Cursors.Arrow.Handle); p.CursorShapes = lib.Shapes;
        for (int i = 0; i <= 120 * seconds; i++) { double t = i / 120.0; p.Events.Cursor.Add(new(t, t < 5 ? 400 : t < 6 ? (float)(400 + 1100 * (t - 5)) : 1500, 540, 0)); }
        p.Events.Clicks.Add(new(6.6, 1500, 540, false)); p.Events.Keys.Add(new(6.6, "Ctrl + Shift + S"));
        p.Edit.Segments = [new(0, 3), new(5, 12)]; p.Edit.Zooms = AutoZoom.FromClicks(p.Events.Clicks, seconds, 1.8); p.Edit.Keys = true; p.Edit.Halo = true;
        p.Edit.Captions = [new() { Start = 5.5, End = 8, Text = "أهلاً بيكم في الشرح الجديد" }]; p.SaveEvents(); p.Save();
        var q = RecordingProject.Load(folder);
        foreach (var (name, ratio, side, f, codec) in new[] { ("reels", new AspectRatio(9, 16), 1080, 30, VideoCodec.H264), ("youtube", new AspectRatio(16, 9), 1080, 60, VideoCodec.Hevc) })
        {
            var watch = Stopwatch.StartNew(); Exporter.Run(q, q.Edit, new ExportOptions(Path.Combine(dir, $"export-{name}.mp4"), ratio, side, f, codec, 1), null, default);
            Console.WriteLine($"{name}: 10 s video exported in {watch.Elapsed.TotalSeconds:0.0} s");
        }
        // Seeking must land on exactly the requested picture.
        using var g2 = Gpu.Default(); using var reader = new VideoReader(g2, Path.Combine(folder, "screen.mp4")); var r2 = new Random(2); double worst = 0; var sw = Stopwatch.StartNew();
        for (int i = 0; i < 60; i++) { double t = r2.NextDouble() * 11.9; reader.SeekTo(t); if (Math.Abs(Math.Floor(t * fps + 0.015) / fps - reader.Time) > .002) Console.WriteLine($"  wanted {t:0.000} got {reader.Time:0.000}"); worst = Math.Max(worst, Math.Abs(Math.Floor(t * fps + 0.015) / fps - reader.Time)); }
        Console.WriteLine($"{(worst < .002 ? "PASS" : "FAIL")} random seeks: worst error {worst * 1000:0.0} ms, {sw.ElapsedMilliseconds / 60.0:0} ms each");
        var imported = Exporter.Import(Path.Combine(dir, "export-reels.mp4"), dir); Console.WriteLine($"imported {imported.Width}x{imported.Height} {imported.Duration:0.00}s mic={imported.MicFile} aspect {imported.Edit.Aspect}");
        Exporter.Run(imported, imported.Edit, new ExportOptions(Path.Combine(dir, "export-reimport.mp4"), new(9, 16), 720, 30, VideoCodec.H264, 1), null, default);
    }

    /// <summary>Recognize speech in a project with an installed model file.</summary>
    static void Captions(string source, string model, string language = "auto")
    {
        var p = source.EndsWith(".mp4") ? Exporter.Import(source, Path.GetDirectoryName(source)!) : RecordingProject.Load(source); var clock = System.Diagnostics.Stopwatch.StartNew(); double seen = 0;
        p.Edit.Captions.Clear(); p.Edit.Captions.AddRange(Transcriber.Run(p, model, language, 28, new Progress<double>(v => seen = v), default).GetAwaiter().GetResult());
        Console.WriteLine($"{p.Duration:0.0} s of sound, {p.Edit.Captions.Count} captions in {clock.Elapsed.TotalSeconds:0.0} s, progress {seen:0.00}");
        foreach (var c in p.Edit.Captions) Console.WriteLine($"{c.Start:0.00} - {c.End:0.00}  {c.Text}");
        p.Save(); p.Edit.CaptionStyle.Visible = true; Exporter.Run(p, p.Edit, new ExportOptions(Path.ChangeExtension(source.TrimEnd('/', '\\'), null) + "-captioned.mp4", new(9, 16), 1080, 30, VideoCodec.H264, 1), null, default);
    }

    /// <summary>Pure sound path: when does a tone given to Windows at time T appear on the recording timeline?</summary>
    static void Latency()
    {
        var clock = new RecordingClock(); clock.Start(); using var sys = new AudioInput(true, null, clock); using var mic = new AudioInput(false, null, clock); var beeper = new Beeper();
        using var output = new NAudio.Wave.WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 20); output.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(beeper)); output.Play(); Thread.Sleep(2500);
        double on = clock.Seconds; beeper.On = true; Thread.Sleep(100);
        double playedAt = clock.Seconds - (output.GetPosition() / (double)output.OutputWaveFormat.AverageBytesPerSecond * 48000 - beeper.FirstTone) / 48000; Thread.Sleep(200); beeper.On = false; Thread.Sleep(600);
        Console.Write($"tone requested at {on:0.000}; Windows says played +{(playedAt - on) * 1000:0} ms");
        foreach (var (name, input) in new[] { ("loopback", sys), ("microphone in the room", mic) })
        {
            int c = input.Channels; var all = new float[(int)(clock.Seconds * 48000) * c]; input.Timeline.Read(all);
            double Power(int at) { double re = 0, im = 0; for (int i = 0; i < 480; i++) { double v = all[(at + i) * c], w = 2 * Math.PI * 1000 * i / 48000; re += v * Math.Cos(w); im += v * Math.Sin(w); } return Math.Sqrt(re * re + im * im) / 240; }
            int s0 = (int)(on * 48000); double noise = 0, peak = 0; for (int k = 1; k < 30; k++) noise = Math.Max(noise, Power(s0 - k * 480)); for (int k = 0; k < 40; k++) peak = Math.Max(peak, Power(s0 + k * 480));
            Console.Write($"\n   {name}: " + string.Join(" ", Enumerable.Range(0, 40).Select(k => $"{Power(s0 + k * 480) * 10000:0}")) + "\n   ");
            int hit = -1; for (int k = 0; k < 19200; k += 48) if (Power(s0 + k) > Math.Max(peak * .5, noise * 2)) { hit = k + 240; break; }
            Console.Write($"; {name} {(hit < 0 ? "not heard" : $"+{hit / 48} ms")} (tone {peak:0.00000}, noise {noise:0.00000})");
        }
        Console.WriteLine();
    }

    /// <summary>Short recording of the desktop with a small window that flashes while a quiet tone plays, to measure sync.</summary>
    static void Record(string dir, RecordMode mode, int fps, double seconds, int quality, bool nodxgi, bool software, bool pause, bool all, bool cam = false)
    {
        string target = Path.Combine(dir, $"live-{mode}-{fps}-{quality}{(nodxgi ? "-gdi" : "")}{(software ? "-sw" : "")}" + (mode == RecordMode.Project ? RecordingProject.Extension : ".mp4"));
        if (File.Exists(target)) File.Delete(target); if (Directory.Exists(target)) Directory.Delete(target, true);
        var aspect = new AspectRatio(9, 16); var (w, h) = VideoFormats.OutputSize(aspect, quality);
        using var rec = new Recorder(new RecorderOptions
        {
            Mode = mode, Target = target, Monitor = Monitor, Aspect = aspect, Output = new Size(w, h), Fps = fps, UseMicrophone = false, UseSystem = true, SystemVolume = 1,
            Ripple = true, Halo = all, Keys = all, CursorScale = 1.5, AllowDuplication = !nodxgi, AllowHardwareEncoder = !software, UseWebcam = cam
        });
        var watch = Stopwatch.StartNew(); rec.Prepare(); Console.WriteLine($"prepared in {watch.ElapsedMilliseconds} ms");
        using var stop = new CancellationTokenSource(); var process = Process.GetCurrentProcess(); var cpu0 = process.TotalProcessorTime;
        RecordingResult? result = null; Exception? error = null;
        var runner = new Thread(() => { try { result = rec.Run(stop.Token); } catch (Exception e) { error = e; } }); runner.Start(); watch.Restart();
        using var flash = new FlashWindow(); flash.Show();
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            flash.Tick(); System.Windows.Forms.Application.DoEvents(); Thread.Sleep(1);
            if (pause && !rec.Paused && watch.Elapsed.TotalSeconds is > 2 and < 3) rec.Paused = true;
            if (pause && rec.Paused && watch.Elapsed.TotalSeconds > 3.5) { rec.Paused = false; pause = false; }
        }
        process.Refresh(); double cpu = (process.TotalProcessorTime - cpu0).TotalSeconds / watch.Elapsed.TotalSeconds * 100;
        flash.Close(); stop.Cancel(); watch.Restart(); bool done = runner.Join(40000);
        Console.WriteLine($"saved in {watch.ElapsedMilliseconds} ms, finished={done}, cpu {cpu:0}% of one core, memory {process.PrivateMemorySize64 / 1048576} MB");
        Console.WriteLine(error?.ToString() ?? $"{result!.Path} {result.Duration:0.00}s frames {result.Frames} dropped {result.Dropped} {result.Details} warning={result.Warning}");
    }

    sealed class FlashWindow : System.Windows.Forms.Form, IDisposable
    {
        private readonly NAudio.Wave.WasapiOut output = new(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 20); private readonly Beeper beeper = new(); private readonly Stopwatch w = Stopwatch.StartNew(); private bool on;
        public FlashWindow() { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None; TopMost = true; ShowInTaskbar = false; StartPosition = System.Windows.Forms.FormStartPosition.Manual; var p = System.Windows.Forms.Cursor.Position; Bounds = new Rectangle(Math.Clamp(p.X - 60, 0, Monitor.Width - 120), Math.Clamp(p.Y + 60, 0, Monitor.Height - 160), 120, 120); BackColor = Color.Black; output.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(beeper)); output.Play(); }
        protected override bool ShowWithoutActivation => true;
        public void Tick() { bool want = w.Elapsed.TotalSeconds % 1 < .15 && w.Elapsed.TotalSeconds > .8; if (want == on) return; on = want; if (on) beeper.Asked = Stopwatch.GetTimestamp(); beeper.On = on; BackColor = on ? Color.Magenta : Color.Black; Refresh(); }
        protected override void Dispose(bool d) { if (d) output.Dispose(); base.Dispose(d); }
    }
    sealed class Beeper : NAudio.Wave.ISampleProvider
    {
        public volatile bool On; public long Asked; private double phase; private long made; public long FirstTone = -1; public NAudio.Wave.WaveFormat WaveFormat { get; } = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public int Read(float[] b, int o, int n) { if (On && Asked != 0) { Console.Write($"[tone handed to Windows {Stopwatch.GetElapsedTime(Asked).TotalMilliseconds:0} ms after flash, buffer {n / 96} ms] "); Asked = 0; } if (On && FirstTone < 0) FirstTone = made; made += n / 2; for (int i = 0; i < n; i += 2) { phase += 2 * Math.PI * 1000 / 48000; b[o + i] = b[o + i + 1] = On ? (float)(.02 * Math.Sin(phase)) : 0; } return n; }
    }
}
