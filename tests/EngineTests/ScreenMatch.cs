using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FollowCore;
using FollowRecorder.Engine;

namespace EngineTests;

/// <summary>
/// How close a finished MP4 is to the screen that was recorded: decodes it, shows it at the screen's own size
/// (2x videos are averaged down, as a player does) and compares it with the picture before encoding.
/// </summary>
static class ScreenMatch
{
    /// <summary>screenmatch &lt;project&gt; &lt;folder&gt; &lt;start s&gt; &lt;length s&gt; [existing.mp4]: the project is only read.</summary>
    public static int Run(string project, string dir, double start, double length, string? existing, bool hardware = true, bool whole = false)
    {
        Directory.CreateDirectory(dir);
        var p = RecordingProject.Load(project); var edit = p.Edit.Clone();
        if (whole) { (p.Edit.AspectW, p.Edit.AspectH) = (edit.AspectW, edit.AspectH) = (p.Width, p.Height); p.Edit.Zooms = []; edit.Zooms = []; }
        var aspect = edit.Aspect;
        if (existing != null) Compare(p, edit, existing, dir, "before", start, length, 0);
        edit.Segments = [new Segment(start, start + length)];
        string path = Path.Combine(dir, "after.mp4"); File.Delete(path);
        var watch = Stopwatch.StartNew();
        Exporter.Run(p, edit, new ExportOptions(path, aspect, 0, 60, VideoCodec.H264, 2), null, default, hardware);
        Console.WriteLine($"export {watch.Elapsed.TotalSeconds:0.0} s for {length:0} s of video, {new FileInfo(path).Length * 8 / length / 1e6:0.0} Mbit/s");
        return Compare(p, p.Edit, path, dir, "after", start, length, start) >= 38 ? 0 : 1;
    }

    private static double Compare(RecordingProject p, EditState edit, string mp4, string dir, string name, double start, double length, double offset)
    {
        using var gpu = Gpu.Default(); using var video = new VideoReader(gpu, mp4);
        var (nw, nh) = VideoFormats.NativeOutput(p.Width, p.Height, edit.Aspect); int k = Math.Max(1, video.Size.Width / nw);
        using var renderer = new ProjectRenderer(gpu, p, edit, (nw, nh)); using var pool = new TexturePool(gpu, nw * k, nh * k);
        double all = 0, colour = 0, worst = 99; int n = 0;
        for (double t = start + 0.5; t < start + length - 0.2; t += length / 12)
        {
            double at = Math.Round((t - offset) * 60) / 60;
            var f = pool.Rent()!;
            renderer.Draw(f.Target, new Size(nw * k, nh * k), at + offset + 0.0002);
            var want = Down(Read(gpu, f.Texture, nw * k, nh * k), nw, nh, k); f.Return();
            video.SeekTo(at + 0.001);
            var got = Down(Read(gpu, video.Bitmap, nw * k, nh * k), nw, nh, k);
            double e = 0, ce = 0; long c = 0;
            for (int i = 0; i < want.Length; i += 4)
            {
                double d = 0; for (int j = 0; j < 3; j++) { double x = want[i + j] - got[i + j]; d += x * x; }
                e += d;
                int hi = Math.Max(want[i], Math.Max(want[i + 1], want[i + 2])), lo = Math.Min(want[i], Math.Min(want[i + 1], want[i + 2]));
                if (hi - lo > 90) { ce += d; c++; } // strongly coloured pixels: thin lines, icons, ClearType edges
            }
            double psnr = 10 * Math.Log10(255 * 255 / Math.Max(1e-6, e / (want.Length / 4 * 3))), cp = 10 * Math.Log10(255 * 255 / Math.Max(1e-6, ce / Math.Max(1, c * 3)));
            Console.WriteLine($"  {t:0.0} s: {psnr:0.0} dB, coloured {cp:0.0} dB, frame {renderer.CropAt(at + offset + 0.0002)}"); all += psnr; colour += cp; worst = Math.Min(worst, psnr); n++;
            Save(want, nw, nh, Path.Combine(dir, $"{name}-{t:0}-screen.png")); Save(got, nw, nh, Path.Combine(dir, $"{name}-{t:0}-video.png"));
        }
        Console.WriteLine($"{name}: {video.Size.Width}x{video.Size.Height}, picture {all / n:0.0} dB (worst {worst:0.0}), coloured pixels {colour / n:0.0} dB, {n} frames");
        return all / n;
    }

    private static byte[] Down(byte[] px, int w, int h, int k)
    {
        if (k == 1) return px;
        var o = new byte[w * h * 4];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) for (int c = 0; c < 4; c++)
        {
            int s = 0; for (int b = 0; b < k; b++) for (int a = 0; a < k; a++) s += px[((y * k + b) * w * k + x * k + a) * 4 + c];
            o[(y * w + x) * 4 + c] = (byte)((s + k * k / 2) / (k * k));
        }
        return o;
    }

    private static byte[] Read(Gpu gpu, Vortice.Direct2D1.ID2D1Bitmap1 bitmap, int w, int h)
    {
        using var surface = bitmap.Surface; using var t = surface.QueryInterface<Vortice.Direct3D11.ID3D11Texture2D>(); return Read(gpu, t, w, h);
    }

    private static byte[] Read(Gpu gpu, Vortice.Direct3D11.ID3D11Texture2D t, int w, int h)
    {
        using var s = gpu.CreateTexture(w, h, Vortice.Direct3D11.BindFlags.None, Vortice.Direct3D11.ResourceUsage.Staging, Vortice.Direct3D11.CpuAccessFlags.Read, t.Description.Format);
        var px = new byte[w * h * 4];
        using (gpu.Lock())
        {
            gpu.Context.CopyResource(s, t); var m = gpu.Context.Map(s, 0, Vortice.Direct3D11.MapMode.Read);
            for (int y = 0; y < h; y++) Marshal.Copy(m.DataPointer + y * (int)m.RowPitch, px, y * w * 4, w * 4);
            gpu.Context.Unmap(s, 0);
        }
        return px;
    }

    private static void Save(byte[] px, int w, int h, string path)
    {
        using var b = new Bitmap(w, h, PixelFormat.Format32bppRgb); var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(px, 0, d.Scan0, px.Length); b.UnlockBits(d); b.Save(path, ImageFormat.Png);
    }
}
