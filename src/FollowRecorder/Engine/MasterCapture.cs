using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using FollowCore;
using Vortice.Direct3D11;

namespace FollowRecorder.Engine;

/// <summary>
/// Writes the lossless screen master from GPU textures (4.0). The capture thread only queues a GPU
/// copy into a free staging texture (microseconds); a worker thread reads it back, finds the tiles
/// that changed, compresses them and appends the record. When the worker falls behind, a frame is
/// refused instead of blocking the capture: the master has a variable frame rate anyway.
/// </summary>
sealed class MasterWriter : IDisposable
{
    private const int Slots = 3;
    private readonly Gpu gpu;
    private readonly int width, height;
    private readonly ID3D11Texture2D[] staging = new ID3D11Texture2D[Slots];
    private readonly bool[] busy = new bool[Slots];
    private readonly object gate = new();
    private readonly BlockingCollection<(int Slot, double T)> queue = new(Slots);
    /// <summary>Read-back pictures waiting for the encoder, and the empty buffers; two so reading back and encoding overlap.</summary>
    private readonly BlockingCollection<(byte[] Frame, double T)> ready = new(2);
    private readonly BlockingCollection<byte[]> empty = new(2);
    private readonly ScreenMasterFileWriter file;
    private readonly Thread reader, worker;
    private volatile Exception? failure;
    private int submitted, refused, written;
    private long encodeTicks; private bool finished;

    public string Path { get; }
    public int Submitted => Volatile.Read(ref submitted);
    /// <summary>Frames the worker could not take in time (skipped, the previous picture holds).</summary>
    public int Refused => Volatile.Read(ref refused);
    /// <summary>Records written (frames whose pixels really changed).</summary>
    public int Written => Volatile.Read(ref written);
    public long Bytes { get { try { return new FileInfo(Path).Length; } catch { return 0; } } }
    public Exception? Failure => failure;
    public string Description => $"Lossless screen master {width}x{height} (tiles, variable frame rate)";
    public double AverageEncodeMs => written == 0 ? 0 : encodeTicks * 1000.0 / Stopwatch.Frequency / written;

    public MasterWriter(Gpu gpu, string path, int width, int height)
    {
        (this.gpu, this.width, this.height, Path) = (gpu, width, height, path);
        for (int i = 0; i < 2; i++) empty.Add(new byte[checked(width * height * 4)]);
        file = new ScreenMasterFileWriter(path, width, height);
        try
        {
            for (int i = 0; i < Slots; i++)
                staging[i] = gpu.CreateTexture(width, height, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
        }
        catch { foreach (var s in staging) s?.Dispose(); file.Dispose(); throw; }
        reader = new Thread(ReadBackLoop) { IsBackground = true, Name = "FollowRecorder.MasterRead", Priority = ThreadPriority.AboveNormal };
        worker = new Thread(Work) { IsBackground = true, Name = "FollowRecorder.Master", Priority = ThreadPriority.AboveNormal };
        reader.Start(); worker.Start();
        AppLog.Write($"Writer ready: {Description} -> {System.IO.Path.GetFileName(path)}");
    }

    /// <summary>
    /// Queue the picture in <paramref name="area"/> of <paramref name="source"/> (its size must be the master's)
    /// as the frame at recording time <paramref name="seconds"/>. False when no slot is free: try again later.
    /// </summary>
    public bool Submit(ID3D11Texture2D source, Rectangle area, double seconds)
    {
        if (failure != null) throw new IOException("The screen master could not be written: " + failure.Message, failure);
        if (area.Width != width || area.Height != height) throw new ArgumentException("Area size differs from the master.", nameof(area));
        int slot = -1;
        lock (gate) for (int i = 0; i < Slots; i++) if (!busy[i]) { busy[i] = true; slot = i; break; }
        if (slot < 0) { Interlocked.Increment(ref refused); return false; }
        using (gpu.Lock())
            gpu.Context.CopySubresourceRegion(staging[slot], 0, 0, 0, 0, source, 0,
                new Vortice.Mathematics.Box(area.Left, area.Top, 0, area.Right, area.Bottom, 1));
        queue.Add((slot, seconds));
        Interlocked.Increment(ref submitted);
        return true;
    }

    /// <summary>Stage 1: GPU staging texture -> CPU buffer. Holds the staging slot until a buffer is free, so a slow encoder shows up as refused frames.</summary>
    private void ReadBackLoop()
    {
        try
        {
            foreach (var (slot, t) in queue.GetConsumingEnumerable())
            {
                byte[] frame;
                try
                {
                    frame = empty.Take();
                    if (failure == null) ReadBack(staging[slot], frame);
                }
                finally { lock (gate) busy[slot] = false; }
                ready.Add((frame, t));
            }
        }
        catch (Exception e) { failure ??= e; AppLog.Write("Screen master read-back failed: " + e); foreach (var _ in queue.GetConsumingEnumerable()) { } }
        finally { ready.CompleteAdding(); }
    }

    /// <summary>Stage 2: find the changed tiles, compress, append. Runs while stage 1 reads the next picture.</summary>
    private void Work()
    {
        long flushed = Environment.TickCount64;
        foreach (var (frame, t) in ready.GetConsumingEnumerable())
        {
            try
            {
                if (failure != null) continue; // drain so Finish completes
                long t0 = Stopwatch.GetTimestamp();
                if (file.Write(frame, t)) { Interlocked.Increment(ref written); encodeTicks += Stopwatch.GetTimestamp() - t0; }
                if (Environment.TickCount64 - flushed > 1000) { file.Flush(); flushed = Environment.TickCount64; }
            }
            catch (Exception e) { failure ??= e; AppLog.Write("Screen master failed: " + e); }
            finally { empty.Add(frame); }
        }
    }

    private unsafe void ReadBack(ID3D11Texture2D texture, byte[] frame)
    {
        int stride = width * 4;
        // Wait for the GPU copy without holding the shared context while it is still running.
        for (int tries = 0; ; tries++)
        {
            using (gpu.Lock())
            {
                MappedSubresource map;
                try { map = gpu.Context.Map(texture, 0, MapMode.Read, tries < 200 ? MapFlags.DoNotWait : MapFlags.None); }
                catch (SharpGen.Runtime.SharpGenException e) when (e.HResult == unchecked((int)0x887A000A)) { goto busyGpu; } // DXGI_ERROR_WAS_STILL_DRAWING
                try
                {
                    fixed (byte* dst = frame)
                        for (int y = 0; y < height; y++)
                            Buffer.MemoryCopy((byte*)map.DataPointer + y * (nint)map.RowPitch, dst + y * (nint)stride, stride, stride);
                }
                finally { gpu.Context.Unmap(texture, 0); }
                return;
            }
        busyGpu:
            Thread.Sleep(tries < 20 ? 0 : 1);
        }
    }

    /// <summary>Write everything queued and close the file. Throws when the master could not be written.</summary>
    public void Finish()
    {
        if (finished) return;
        finished = true;
        queue.CompleteAdding();
        if (!reader.Join(60_000) || !worker.Join(60_000)) throw new TimeoutException("The screen master writer stopped responding.");
        file.Dispose();
        AppLog.Write($"Screen master: {Written} records ({file.Keys} keys) of {Submitted} frames, {Refused} refused, {Bytes / 1e6:0.0} MB, {AverageEncodeMs:0.0} ms per record");
        if (failure != null) throw new IOException("The screen master could not be written: " + failure.Message, failure);
    }

    public void Dispose()
    {
        try { Finish(); } catch (Exception e) { AppLog.Write("Screen master finish: " + e.Message); }
        foreach (var s in staging) s?.Dispose();
        queue.Dispose(); ready.Dispose(); empty.Dispose();
    }
}

/// <summary>A picture source the renderer can seek: an MP4 (VideoReader) or a lossless screen master.</summary>
interface IFrameSource : IDisposable
{
    Size Size { get; }
    Vortice.Direct2D1.ID2D1Bitmap1 Bitmap { get; }
    double Time { get; }
    bool SeekTo(double t);
}

static class FrameSources
{
    public static IFrameSource Open(Gpu gpu, string path) =>
        ScreenMaster.IsMaster(path) ? new MasterFrameSource(gpu, path) : new VideoReader(gpu, path);

    /// <summary>Duration of a screen track: the last picture of a master, or the length of a video.</summary>
    public static double Duration(string path)
    {
        if (!ScreenMaster.IsMaster(path)) return MediaFile.Duration(path);
        using var r = new ScreenMasterReader(path); return r.LastFrameTime;
    }

    public static Size VideoSize(string path)
    {
        if (!ScreenMaster.IsMaster(path)) return MediaFile.VideoInfo(path).Size;
        using var r = new ScreenMasterReader(path); return new Size(r.Width, r.Height);
    }
}

/// <summary>Shows a lossless screen master on the graphics card: only the tiles that changed are uploaded.</summary>
sealed class MasterFrameSource : IFrameSource
{
    private readonly Gpu gpu;
    private readonly ScreenMasterReader reader;
    private readonly ID3D11Texture2D picture;
    public Size Size { get; }
    public Vortice.Direct2D1.ID2D1Bitmap1 Bitmap { get; }
    public double Time => reader.Time;

    public MasterFrameSource(Gpu gpu, string path)
    {
        this.gpu = gpu;
        reader = new ScreenMasterReader(path);
        if (reader.Entries.Count == 0) { reader.Dispose(); throw new InvalidDataException("The screen recording holds no picture."); }
        Size = new Size(reader.Width, reader.Height);
        picture = gpu.CreateTexture(Size.Width, Size.Height);
        Bitmap = gpu.Wrap(picture, false);
    }

    public unsafe bool SeekTo(double t)
    {
        if (!reader.SeekTo(t, out var changed)) return false;
        int stride = Size.Width * 4;
        fixed (byte* p = reader.Pixels)
            using (gpu.Lock())
            {
                if (changed == null || changed.Count * ScreenMaster.TileSize * ScreenMaster.TileSize * 4L > reader.Pixels.Length / 2)
                    gpu.Context.UpdateSubresource(picture, 0, null, (IntPtr)p, (uint)stride, 0);
                else
                    foreach (int index in changed)
                    {
                        var (x, y, w, h) = ScreenMaster.TileRect(index, Size.Width, Size.Height);
                        gpu.Context.UpdateSubresource(picture, 0, new Vortice.Mathematics.Box(x, y, 0, x + w, y + h, 1),
                            (IntPtr)(p + (long)y * stride + x * 4), (uint)stride, 0);
                    }
            }
        return true;
    }

    public void Dispose() { Bitmap.Dispose(); picture.Dispose(); reader.Dispose(); }
}
