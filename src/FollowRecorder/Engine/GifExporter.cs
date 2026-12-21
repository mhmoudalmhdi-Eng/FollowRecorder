using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FollowCore;
using Vortice.Direct3D11;

namespace FollowRecorder.Engine;

/// <summary>Exports any project segment selection as an infinitely looping animated GIF.</summary>
static class GifExporter
{
    public static void Run(RecordingProject project, EditState state, AspectRatio aspect, string targetPath, IProgress<double>? progress, CancellationToken cancel)
    {
        var edit = state.Clone();
        (edit.AspectW, edit.AspectH) = (aspect.W, aspect.H);
        var edits = new EditList(edit.Segments, edit.Freezes);
        const int fps = 12;
        var (w, h) = VideoFormats.OutputSize(aspect, 540);
        int total = Math.Max(1, Math.Min(600, (int)Math.Round(edits.Duration * fps))); // cap ~50s to keep GIF size reasonable
        double dt = edits.Duration / total;

        string temp = targetPath + ".exporting.gif";
        try
        {
            var encoder = new GifBitmapEncoder();
            var pixels = new byte[w * h * 4];

            using (var gpu = Gpu.Default())
            using (var renderer = new ProjectRenderer(gpu, project, edit))
            using (var target = gpu.CreateTexture(w, h))
            using (var wrapped = gpu.Wrap(target, true))
            using (var staging = gpu.CreateTexture(w, h, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read))
            {
                for (int i = 0; i < total; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    double mainT = i * dt;
                    double srcT = edits.ToSource(mainT + 0.0001);
                    // Freeze holds the picture; annotations/captions run in output time.
                    renderer.Draw(wrapped, new System.Drawing.Size(w, h), srcT, outputMainTime: mainT);
                    using (gpu.Lock())
                    {
                        gpu.Context.CopyResource(staging, target);
                        var map = gpu.Context.Map(staging, 0, MapMode.Read);
                        for (int y = 0; y < h; y++) Marshal.Copy(map.DataPointer + y * (int)map.RowPitch, pixels, y * w * 4, w * 4);
                        gpu.Context.Unmap(staging, 0);
                    }
                    var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
                    bmp.Freeze();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    if (i % 4 == 0) progress?.Report(i / (double)total);
                }
            }

            using var raw = new MemoryStream();
            encoder.Save(raw);
            var bytes = AddInfiniteLoopExtension(raw.ToArray());
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, targetPath, true);
            progress?.Report(1);
        }
        catch { try { File.Delete(temp); } catch { } throw; }
    }

    private static byte[] AddInfiniteLoopExtension(byte[] gif)
    {
        if (gif.Length < 14) return gif;
        // GIF89a header (6) + Logical Screen Descriptor (7) = 13 bytes. Insert optional global color table skip.
        int packed = gif[10];
        int gctSize = (packed & 0x80) != 0 ? 3 * (1 << ((packed & 0x07) + 1)) : 0;
        int insertAt = 13 + gctSize;
        if (insertAt > gif.Length) return gif;

        byte[] netscape = [0x21, 0xFF, 0x0B, (byte)'N', (byte)'E', (byte)'T', (byte)'S', (byte)'C', (byte)'A', (byte)'P', (byte)'E', (byte)'2', (byte)'.', (byte)'0', 0x03, 0x01, 0x00, 0x00, 0x00];
        var result = new byte[gif.Length + netscape.Length];
        Buffer.BlockCopy(gif, 0, result, 0, insertAt);
        Buffer.BlockCopy(netscape, 0, result, insertAt, netscape.Length);
        Buffer.BlockCopy(gif, insertAt, result, insertAt + netscape.Length, gif.Length - insertAt);
        return result;
    }
}
