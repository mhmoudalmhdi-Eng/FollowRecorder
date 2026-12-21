// Fidelity probes (from the 3.5.0 review, kept for 4.0).
// fidelity <dir>   : encodes a screen-like reference through every writer path (MP4 and the lossless
//                    master), decodes with the app's own readers, and runs export round trips.
//                    Analyse the PNGs with tests/fidelity/analyze.py.
// master <dir>     : the 4.0 lossless master through the real GPU path must be bit-exact (PASS/FAIL).
// throughput <dir> : how many frames per second each writer path accepts at 1080p/1440p/2160p.
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using FollowCore;
using FollowRecorder.Engine;

namespace EngineTests;

static class Fidelity
{
    const int W = 1920, H = 1080, Fps = 30, StaticFrames = 90, MovingFrames = 90, ScrollPerFrame = 8;

    public static readonly (string Name, Color Color)[] Patches =
    [
        ("red", Color.FromArgb(255, 0, 0)), ("green", Color.FromArgb(0, 255, 0)), ("blue", Color.FromArgb(0, 0, 255)),
        ("cyan", Color.FromArgb(0, 255, 255)), ("magenta", Color.FromArgb(255, 0, 255)), ("yellow", Color.FromArgb(255, 255, 0)),
        ("white", Color.FromArgb(255, 255, 255)), ("black", Color.FromArgb(0, 0, 0)), ("gray128", Color.FromArgb(128, 128, 128)),
        ("gray32", Color.FromArgb(32, 32, 32)), ("gray224", Color.FromArgb(224, 224, 224)), ("vscode", Color.FromArgb(30, 30, 30)),
        ("win-accent", Color.FromArgb(0, 120, 215)), ("orange", Color.FromArgb(206, 145, 120)), ("skin", Color.FromArgb(224, 172, 140)),
        ("teal", Color.FromArgb(78, 201, 176)),
    ];

    /// <summary>A desktop-like picture: colour patches, ClearType text (dark and light themes), 1 px coloured lines, a ramp.</summary>
    public static Bitmap Reference()
    {
        var b = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(b);
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.None; g.PixelOffsetMode = PixelOffsetMode.Half;
        for (int i = 0; i < Patches.Length; i++)
            using (var br = new SolidBrush(Patches[i].Color)) g.FillRectangle(br, 20 + i * 116, 20, 100, 80);
        // Light theme text block (left), dark theme block (right).
        using (var dark = new SolidBrush(Color.FromArgb(30, 30, 30))) g.FillRectangle(dark, 980, 130, 920, 520);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        string[] lines =
        [
            "File  Edit  View  Insert  Format  Tools  Window  Help",
            "The quick brown fox jumps over the lazy dog 0123456789",
            "public static int EncoderBitrate(int width, int height)",
            "مرحبا بكم في شرح البرنامج — النص العربي الصغير ١٢٣٤٥",
            "STA 12+340.00 | OFFSET -1.250 m | ELEV 48.036 m | 0.5px",
        ];
        int y = 140;
        foreach (var (font, size) in new[] { ("Segoe UI", 9f), ("Segoe UI", 11f), ("Consolas", 10f), ("Tahoma", 8f) })
        {
            using var f = new Font(font, size, GraphicsUnit.Point);
            foreach (var line in lines)
            {
                g.DrawString(line, f, Brushes.Black, 20, y);
                g.DrawString(line, f, Brushes.Gainsboro, 1000, y);
                y += (int)(f.GetHeight(g) + 2);
            }
        }
        // Coloured text: syntax highlighting on dark, links/errors on light.
        using (var f = new Font("Consolas", 10f, GraphicsUnit.Point))
        {
            (string, Color)[] colored = [("keyword", Color.FromArgb(86, 156, 214)), ("string", Color.FromArgb(206, 145, 120)), ("comment", Color.FromArgb(106, 153, 85)),
                ("type", Color.FromArgb(78, 201, 176)), ("error", Color.FromArgb(244, 71, 71)), ("number", Color.FromArgb(181, 206, 168))];
            int x = 1000; foreach (var (t, c) in colored) { using var br = new SolidBrush(c); g.DrawString(t + "();", f, br, x, 600); x += 140; }
            x = 20; foreach (var (t, c) in new[] { ("hyperlink", Color.FromArgb(0, 102, 204)), ("error", Color.FromArgb(220, 0, 0)), ("warning", Color.FromArgb(200, 120, 0)), ("success", Color.FromArgb(0, 128, 0)) })
            { using var br = new SolidBrush(c); g.DrawString(t + " text", f, br, x, 600); x += 230; }
        }
        // 1 px coloured lines (CAD / diagrams / spreadsheet grid).
        for (int i = 0; i < 60; i++)
        {
            var c = (i % 3) switch { 0 => Color.Red, 1 => Color.Blue, _ => Color.FromArgb(0, 160, 0) };
            using var p = new Pen(c, 1);
            g.DrawLine(p, 20 + i * 15, 680, 20 + i * 15, 900);
            g.DrawLine(p, 20, 680 + i * 4, 920, 680 + i * 4);
        }
        // 1 px checkerboard (worst case), and a grey ramp for banding.
        for (int yy = 680; yy < 900; yy++) for (int xx = 1000; xx < 1300; xx++) b.SetPixel(xx, yy, ((xx + yy) & 1) == 0 ? Color.Black : Color.White);
        for (int yy = 680; yy < 900; yy++) for (int xx = 1350; xx < 1900; xx++) { int v = (xx - 1350) * 255 / 549; b.SetPixel(xx, yy, Color.FromArgb(v, v, v)); }
        for (int yy = 930; yy < 1060; yy++) for (int xx = 20; xx < 1900; xx++) { int v = (xx - 20) * 255 / 1879; b.SetPixel(xx, yy, Color.FromArgb(v, 255 - v, (v * 2) % 256)); }
        return b;
    }

    /// <summary>Frame i: still for 3 s, then the picture scrolls up by 8 px per frame (240 px/s), wrapping.</summary>
    public static int Offset(int i) => Math.Max(0, i - StaticFrames) * ScrollPerFrame % H;

    static void DrawFrame(Gpu gpu, TexturePool.Frame f, Vortice.Direct2D1.ID2D1Bitmap reference, int i)
    {
        int off = Offset(i);
        using (gpu.Lock())
        {
            var d = gpu.D2D; d.Target = f.Target; d.BeginDraw(); d.Clear(new Vortice.Mathematics.Color4(0, 0, 0, 1));
            d.DrawBitmap(reference, new Vortice.RawRectF(0, -off, W, H - off), 1, Vortice.Direct2D1.InterpolationMode.NearestNeighbor, new Vortice.RawRectF(0, 0, W, H), null);
            if (off > 0) d.DrawBitmap(reference, new Vortice.RawRectF(0, H - off, W, 2 * H - off), 1, Vortice.Direct2D1.InterpolationMode.NearestNeighbor, new Vortice.RawRectF(0, 0, W, H), null);
            d.EndDraw(); d.Target = null;
        }
    }

    static Bitmap Read(Gpu gpu, Vortice.Direct3D11.ID3D11Texture2D tex, int w, int h)
    {
        using var staging = gpu.CreateTexture(w, h, Vortice.Direct3D11.BindFlags.None, Vortice.Direct3D11.ResourceUsage.Staging, Vortice.Direct3D11.CpuAccessFlags.Read);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        var bits = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        using (gpu.Lock())
        {
            gpu.Context.CopyResource(staging, tex);
            var map = gpu.Context.Map(staging, 0, Vortice.Direct3D11.MapMode.Read);
            for (int y = 0; y < h; y++)
            {
                var row = new byte[w * 4]; Marshal.Copy(map.DataPointer + y * (int)map.RowPitch, row, 0, w * 4);
                Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, w * 4);
            }
            gpu.Context.Unmap(staging, 0);
        }
        bmp.UnlockBits(bits); return bmp;
    }

    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        using var gpu = Gpu.Default(); Console.WriteLine("GPU " + gpu.AdapterName + " | FFmpeg " + (Ffmpeg444.FindExe() ?? "none"));
        using var refBmp = Reference(); refBmp.Save(Path.Combine(dir, "ref.png"), ImageFormat.Png);
        using var pre = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(pre)) g.DrawImage(refBmp, 0, 0, W, H);
        using var reference = Compositor.Upload(gpu, pre);
        // Sanity: the frame the encoder receives is exactly the reference.
        using (var pool0 = new TexturePool(gpu, W, H))
        {
            var f0 = pool0.Rent()!; DrawFrame(gpu, f0, reference, 0); using var got = Read(gpu, f0.Texture, W, H); got.Save(Path.Combine(dir, "input-frame0.png"), ImageFormat.Png); f0.Return();
            var f1 = pool0.Rent()!; DrawFrame(gpu, f1, reference, 150); using var got1 = Read(gpu, f1.Texture, W, H); got1.Save(Path.Combine(dir, "input-frame150.png"), ImageFormat.Png); f1.Return();
        }

        var cases = new (string Name, VideoCodec Codec, bool Hw, int Quality, bool RealTime, double Key, bool Archival)[]
        {
            ("project-master-h264-gpu", VideoCodec.H264, true, 2, true, 1, false),   // what Project mode records by default
            ("project-master-hevc-gpu", VideoCodec.Hevc, true, 2, true, 1, false),
            ("video-balanced-h264-gpu", VideoCodec.H264, true, 1, true, 2, false),   // Video mode default tier
            ("video-best-h264-cpu", VideoCodec.H264, false, 2, true, 1, false),
            ("video-444-balanced", VideoCodec.Hevc444, true, 1, true, 2, false),
            ("project-master-444-archival", VideoCodec.Hevc444, true, 2, true, 1, true),
        };
        foreach (var c in cases)
        {
            string temp = Path.Combine(dir, c.Name + ".recording.mp4"), final = Path.Combine(dir, c.Name + ".mp4");
            foreach (var p in new[] { temp, final }) if (File.Exists(p)) File.Delete(p);
            try
            {
                int mean = VideoFileWriter.Bitrate(W, H, Fps, c.Codec, c.Quality);
                var watch = Stopwatch.StartNew(); int starved = 0;
                using (var writer = VideoFileWriter.Create(gpu, temp, W, H, Fps, c.Codec, mean, false, true, c.Key, c.Hw, c.Quality, c.RealTime, archival: c.Archival))
                using (var pool = new TexturePool(gpu, W, H))
                {
                    for (int i = 0; i < StaticFrames + MovingFrames; i++)
                    {
                        TexturePool.Frame? f; while ((f = pool.Rent()) == null) { starved++; Thread.Sleep(1); }
                        DrawFrame(gpu, f, reference, i);
                        writer.WriteVideo(f.Texture, i / (double)Fps); f.Return();
                    }
                    writer.Finish();
                    Console.WriteLine($"ENC {c.Name}: {writer.Description} | {(StaticFrames + MovingFrames) / watch.Elapsed.TotalSeconds:0.0} fps fed, starved {starved}");
                }
                VideoFileWriter.Remux(temp, final); try { File.Delete(temp); } catch { }
                // Decode with the app's own reader, through the compositor exactly like preview/export.
                using var reader = new VideoReader(gpu, final);
                Console.WriteLine($"READ {c.Name}: VideoReader.Size={reader.Size.Width}x{reader.Size.Height}");
                using var comp = new Compositor(gpu); using var pool2 = new TexturePool(gpu, W, H);
                foreach (var frameIndex in new[] { 45, 150 })
                {
                    reader.SeekTo(frameIndex / (double)Fps + 0.001);
                    var f = pool2.Rent()!;
                    comp.Draw(f.Target, new Size(W, H), new Scene { Screen = reader.Bitmap, ScreenSize = new Size(W, H), Crop = new RectD(0, 0, W, H) });
                    using var got = Read(gpu, f.Texture, W, H); got.Save(Path.Combine(dir, $"{c.Name}.app-{frameIndex}.png"), ImageFormat.Png); f.Return();
                }
            }
            catch (Exception e) { Console.WriteLine($"FAIL {c.Name}: {e.GetType().Name}: {e.Message}"); }
        }

        // Round trip: project master -> export 16:9 1080p Best (the path every edited video takes).
        foreach (var master in new[] { "project-master-h264-gpu", "project-master-444-archival" })
        {
            try
            {
                string folder = Path.Combine(dir, master + ".followproj"); if (Directory.Exists(folder)) Directory.Delete(folder, true); Directory.CreateDirectory(folder);
                File.Copy(Path.Combine(dir, master + ".mp4"), Path.Combine(folder, "screen.mp4"));
                var p = new RecordingProject { Folder = folder, Name = master, Width = W, Height = H, Fps = Fps, Duration = 6, ScreenFile = "screen.mp4", Complete = true, SeparateCursor = false };
                p.Edit.Follow = false; (p.Edit.AspectW, p.Edit.AspectH) = (16, 9); p.Edit.Segments = [new Segment(0, 6)]; p.Edit.Ripple = false; p.Save();
                string outPath = Path.Combine(dir, master + ".export-h264-best.mp4"); if (File.Exists(outPath)) File.Delete(outPath);
                var watch = Stopwatch.StartNew();
                Exporter.Run(p, p.Edit, new ExportOptions(outPath, new AspectRatio(16, 9), 1080, Fps, VideoCodec.H264, 2), null, default);
                Console.WriteLine($"EXPORT {master}: ok in {watch.Elapsed.TotalSeconds:0.0}s");
            }
            catch (Exception e) { Console.WriteLine($"EXPORT FAIL {master}: {e.GetType().Name}: {e.Message}"); }
        }
        return 0;
    }

    /// <summary>GPU texture -> MasterWriter -> file -> MasterFrameSource -> GPU texture must give back the same pixels.</summary>
    public static int Master(string dir)
    {
        Directory.CreateDirectory(dir);
        using var gpu = Gpu.Default(); Console.WriteLine("GPU " + gpu.AdapterName);
        using var refBmp = Reference();
        using var pre = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(pre)) g.DrawImage(refBmp, 0, 0, W, H);
        using var reference = Compositor.Upload(gpu, pre);
        string path = Path.Combine(dir, "master-check" + FollowCore.ScreenMaster.Extension); if (File.Exists(path)) File.Delete(path);
        var expected = new Dictionary<int, byte[]>();
        int[] probe = [0, 45, 95, 120, 179];
        var watch = Stopwatch.StartNew(); int refused = 0;
        using (var pool = new TexturePool(gpu, W, H))
        using (var master = new MasterWriter(gpu, path, W, H))
        {
            for (int i = 0; i < StaticFrames + MovingFrames; i++)
            {
                var f = pool.Rent()!; DrawFrame(gpu, f, reference, i);
                if (probe.Contains(i)) using (var b = Read(gpu, f.Texture, W, H)) expected[i] = Pixels(b);
                while (!master.Submit(f.Texture, new Rectangle(0, 0, W, H), i / (double)Fps)) { refused++; Thread.Sleep(1); }
                f.Return();
            }
            master.Finish();
            Console.WriteLine($"master: {master.Written} records of {master.Submitted} frames, {master.Bytes / 1e6:0.00} MB, {master.AverageEncodeMs:0.0} ms per record, " +
                $"{(StaticFrames + MovingFrames) / watch.Elapsed.TotalSeconds:0} fps fed, {refused} waits");
        }
        bool ok = true;
        using (var source = new MasterFrameSource(gpu, path))
        using (var comp = new Compositor(gpu))
        using (var pool = new TexturePool(gpu, W, H))
            foreach (var i in probe)
            {
                source.SeekTo(i / (double)Fps + 0.001);
                var f = pool.Rent()!;
                comp.Draw(f.Target, new Size(W, H), new Scene { Screen = source.Bitmap, ScreenSize = new Size(W, H), Crop = new RectD(0, 0, W, H) });
                using var got = Read(gpu, f.Texture, W, H); f.Return();
                var px = Pixels(got); int diff = 0;
                for (int k = 0; k < px.Length; k += 4) if (px[k] != expected[i][k] || px[k + 1] != expected[i][k + 1] || px[k + 2] != expected[i][k + 2]) diff++;
                Console.WriteLine($"{(diff == 0 ? "PASS" : "FAIL")} master frame {i}: {diff} pixels differ");
                ok &= diff == 0;
            }
        // Export round trip from a master project (native 16:9 1080p): the only loss left is the final MP4.
        string folder = Path.Combine(dir, "master-check.followproj"); if (Directory.Exists(folder)) Directory.Delete(folder, true); Directory.CreateDirectory(folder);
        File.Copy(path, Path.Combine(folder, FollowCore.ScreenMaster.DefaultFileName));
        var p = new RecordingProject { Folder = folder, Name = "master-check", Width = W, Height = H, Fps = Fps, Duration = 6, ScreenFile = FollowCore.ScreenMaster.DefaultFileName, Complete = true, SeparateCursor = false };
        p.Edit.Follow = false; (p.Edit.AspectW, p.Edit.AspectH) = (16, 9); p.Edit.Segments = [new Segment(0, 6)]; p.Edit.Ripple = false; p.Save();
        foreach (var (name, codec) in new[] { ("h264", VideoCodec.H264), ("444", VideoCodec.Hevc444) })
        {
            string outPath = Path.Combine(dir, $"master-check.export-{name}.mp4"); if (File.Exists(outPath)) File.Delete(outPath);
            try { Exporter.Run(p, p.Edit, new ExportOptions(outPath, new AspectRatio(16, 9), 0, Fps, codec, 2), null, default); Console.WriteLine($"exported {Path.GetFileName(outPath)}"); }
            catch (Exception e) { Console.WriteLine($"export {name} failed: {e.Message}"); ok = false; }
        }
        Console.WriteLine(ok ? "MASTER PASS" : "MASTER FAIL");
        return ok ? 0 : 1;
    }

    static byte[] Pixels(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var px = new byte[b.Width * b.Height * 4]; Marshal.Copy(d.Scan0, px, 0, px.Length); b.UnlockBits(d); return px;
    }

    public static int Throughput(string dir)
    {
        Directory.CreateDirectory(dir);
        using var gpu = Gpu.Default(); Console.WriteLine("GPU " + gpu.AdapterName);
        foreach (var (w, h) in new[] { (1920, 1080), (2560, 1440), (3840, 2160) })
        {
            // The master in its worst case: a full-screen picture that scrolls, so every tile changes every frame.
            string mp = Path.Combine(dir, $"tp-master-{w}x{h}{FollowCore.ScreenMaster.Extension}");
            try
            {
                using var bmp = Reference(); using var big = new Bitmap(bmp, w, h);
                using var pre = new Bitmap(w, h, PixelFormat.Format32bppPArgb); using (var g = Graphics.FromImage(pre)) g.DrawImage(big, 0, 0, w, h);
                using var picture = Compositor.Upload(gpu, pre);
                int frames = 180, refusedTotal = 0; var watch = Stopwatch.StartNew();
                using var pool = new TexturePool(gpu, w, h);
                using (var master = new MasterWriter(gpu, mp, w, h))
                {
                    for (int i = 0; i < frames; i++)
                    {
                        var f = pool.Rent()!;
                        using (gpu.Lock())
                        {
                            var d = gpu.D2D; d.Target = f.Target; d.BeginDraw(); int off = i * 8 % h;
                            d.DrawBitmap(picture, new Vortice.RawRectF(0, -off, w, h - off), 1, Vortice.Direct2D1.InterpolationMode.NearestNeighbor, null, null);
                            d.DrawBitmap(picture, new Vortice.RawRectF(0, h - off, w, 2 * h - off), 1, Vortice.Direct2D1.InterpolationMode.NearestNeighbor, null, null);
                            d.EndDraw(); d.Target = null;
                        }
                        // Real time: offer a frame every 1/60 s; a refused one is a skipped frame, like in a recording.
                        if (!master.Submit(f.Texture, new Rectangle(0, 0, w, h), i / 60.0)) refusedTotal++;
                        f.Return();
                        double due = (i + 1) / 60.0; while (watch.Elapsed.TotalSeconds < due) Thread.Sleep(1);
                    }
                    master.Finish();
                    Console.WriteLine($"TP master {w}x{h}@60 scrolling: {master.Written} of {frames} frames kept ({master.Written * 60.0 / frames:0} fps effective), " +
                        $"{master.AverageEncodeMs:0.0} ms per record, {master.Bytes / 1e6 / (frames / 60.0) * 60:0} MB per minute of full motion");
                }
            }
            catch (Exception e) { Console.WriteLine($"TP FAIL master {w}x{h}: {e.Message}"); }
            try { File.Delete(mp); } catch { }
        }
        foreach (var (w, h) in new[] { (1920, 1080), (2560, 1440), (3840, 2160) })
            foreach (var (name, codec, archival) in new[] { ("h264-gpu", VideoCodec.H264, false), ("hevc-gpu", VideoCodec.Hevc, false), ("444-archival", VideoCodec.Hevc444, true) })
            {
                string temp = Path.Combine(dir, $"tp-{name}-{w}x{h}.mp4"); if (File.Exists(temp)) File.Delete(temp);
                try
                {
                    int frames = 120, starved = 0; var watch = Stopwatch.StartNew();
                    using (var writer = VideoFileWriter.Create(gpu, temp, w, h, 60, codec, VideoFileWriter.Bitrate(w, h, 60, codec, 2), false, true, 1, true, 2, true, archival: archival))
                    using (var pool = new TexturePool(gpu, w, h))
                    {
                        for (int i = 0; i < frames; i++)
                        {
                            TexturePool.Frame? f; while ((f = pool.Rent()) == null) { starved++; Thread.Sleep(1); }
                            using (gpu.Lock())
                            {
                                var d = gpu.D2D; d.Target = f.Target; d.BeginDraw();
                                d.Clear(new Vortice.Mathematics.Color4((i % 60) / 60f, .4f, .6f, 1));
                                using var br = d.CreateSolidColorBrush(new Vortice.Mathematics.Color4(1, 1, 1, 1));
                                for (int k = 0; k < 40; k++) d.FillRectangle(new Vortice.RawRectF((k * 97 + i * 13) % w, (k * 53) % h, (k * 97 + i * 13) % w + 300, (k * 53) % h + 2), br);
                                d.EndDraw(); d.Target = null;
                            }
                            writer.WriteVideo(f.Texture, i / 60.0); f.Return();
                        }
                        double feedFps = frames / watch.Elapsed.TotalSeconds;
                        writer.Finish();
                        Console.WriteLine($"TP {name} {w}x{h}@60: {feedFps:0.0} fps accepted (incl. finish {frames / watch.Elapsed.TotalSeconds:0.0}), starved {starved} | {writer.Description}");
                    }
                }
                catch (Exception e) { Console.WriteLine($"TP FAIL {name} {w}x{h}: {e.GetType().Name}: {e.Message}"); }
                try { File.Delete(temp); } catch { }
            }
        return 0;
    }
}
