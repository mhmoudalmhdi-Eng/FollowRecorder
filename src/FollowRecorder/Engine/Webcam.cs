using System.Runtime.InteropServices;
using Vortice.Direct2D1;
using Vortice.MediaFoundation;

namespace FollowRecorder.Engine;

sealed record CameraDevice(string Link, string Name)
{
    public override string ToString() => Name;
    public static List<CameraDevice> All()
    {
        var list = new List<CameraDevice>();
        try { foreach (var (device, link) in Enumerate()) { list.Add(new CameraDevice(link, device.GetString(CaptureDeviceAttributeKeys.FriendlyName))); device.Dispose(); } }
        catch (Exception e) { AppLog.Write("Camera list: " + e.Message); }
        return list;
    }
    internal static IEnumerable<(IMFActivate Device, string Link)> Enumerate()
    {
        MediaPlatform.Start();
        using var a = MediaFactory.MFCreateAttributes(1);
        a.Set(CaptureDeviceAttributeKeys.SourceType, CaptureDeviceAttributeKeys.SourceTypeVidcap);
        foreach (var d in MediaFactory.MFEnumDeviceSources(a).ToArray()) yield return (d, d.GetString(CaptureDeviceAttributeKeys.SourceTypeVidcapSymbolicLink));
    }
}

/// <summary>Top-down BGRA pixels copied out of a decoded Media Foundation sample.</summary>
static class SamplePixels
{
    public static unsafe void Copy(IMFSample sample, int width, int height, byte[] target)
    {
        using var buffer = sample.BufferCount == 1 ? sample.GetBufferByIndex(0) : sample.ConvertToContiguousBuffer();
        int row = width * 4;
        using var two = buffer.QueryInterfaceOrNull<IMF2DBuffer>();
        if (two != null)
        {
            two.Lock2D(out var scan0, out int pitch); // pitch is negative for bottom-up images
            try { for (int y = 0; y < height; y++) Marshal.Copy(scan0 + y * pitch, target, y * row, row); }
            finally { two.Unlock2D(); }
        }
        else
        {
            buffer.Lock(out var p, out _, out int length);
            try { for (int y = 0; y < height && (y + 1) * row <= length; y++) Marshal.Copy(p + y * row, target, y * row, row); }
            finally { buffer.Unlock(); }
        }
    }
}

/// <summary>Live camera picture. Runs on its own thread; the newest frame is always available.</summary>
sealed class Webcam : IDisposable
{
    private readonly string? link; private readonly Thread thread; private volatile bool closing;
    private readonly object gate = new(); private byte[] front = [], back = []; private long version, uploaded;
    private ID2D1Bitmap? bitmap;
    public int Width { get; private set; } public int Height { get; private set; }
    public string? Problem { get; private set; }
    public long Version => Interlocked.Read(ref version);

    public Webcam(string? link) { this.link = link; thread = new Thread(Loop) { IsBackground = true, Name = "FollowRecorder.Webcam" }; thread.Start(); }

    private void Loop()
    {
        IMFActivate? chosen = null; IMFMediaSource? source = null;
        try
        {
            var all = CameraDevice.Enumerate().ToList();
            chosen = all.FirstOrDefault(d => d.Link == link).Device ?? all.FirstOrDefault().Device ?? throw new InvalidOperationException(Loc.T("No camera was found.", "لا توجد كاميرا متصلة."));
            foreach (var d in all) if (d.Device != chosen) d.Device.Dispose();
            source = chosen.ActivateObject<IMFMediaSource>();
            using var attributes = MediaFactory.MFCreateAttributes(2);
            attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
            using var reader = MediaFactory.MFCreateSourceReaderFromMediaSource(source, attributes);
            ChooseFormat(reader);
            using (var type = MediaFactory.MFCreateMediaType())
            {
                type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video); type.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
            }
            using (var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            { MediaFactory.MFGetAttributeSize(current, MediaTypeAttributeKeys.FrameSize, out uint w, out uint h); (Width, Height) = ((int)w, (int)h); }
            front = new byte[Width * Height * 4]; back = new byte[front.Length];
            AppLog.Write($"Camera ready {Width}x{Height}");
            while (!closing)
            {
                using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out _);
                if (flags.HasFlag(SourceReaderFlag.Error) || flags.HasFlag(SourceReaderFlag.EndOfStream)) throw new IOException(Loc.T("The camera stopped during the recording; the rest was recorded without it.", "توقفت الكاميرا أثناء التسجيل، وسُجّل باقي الفيديو من دونها."));
                if (sample == null) continue;
                SamplePixels.Copy(sample, Width, Height, back);
                lock (gate) (front, back) = (back, front);
                Interlocked.Increment(ref version);
            }
        }
        catch (Exception e) { if (!closing) { Problem = e.Message; AppLog.Write("Camera: " + e.Message); } }
        finally { try { source?.Shutdown(); } catch { } source?.Dispose(); chosen?.Dispose(); }
    }

    /// <summary>Prefer 720p30: sharp enough for a corner picture and light on USB.</summary>
    private static void ChooseFormat(IMFSourceReader reader)
    {
        IMFMediaType? best = null; double score = double.MinValue;
        for (int i = 0; ; i++)
        {
            IMFMediaType type; try { type = reader.GetNativeMediaType((int)SourceReaderIndex.FirstVideoStream, i); } catch (SharpGen.Runtime.SharpGenException) { break; }
            MediaFactory.MFGetAttributeSize(type, MediaTypeAttributeKeys.FrameSize, out uint w, out uint h);
            MediaFactory.MFGetAttributeRatio(type, MediaTypeAttributeKeys.FrameRate, out uint n, out uint d);
            double s = -Math.Abs(h - 720.0) - (n / (double)Math.Max(1, d) < 24 ? 1000 : 0) - Math.Abs(n / (double)Math.Max(1, d) - 30);
            if (s > score) { best?.Dispose(); best = type; score = s; } else type.Dispose();
        }
        if (best != null) { try { reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, best); } catch (SharpGen.Runtime.SharpGenException) { } best.Dispose(); }
    }

    /// <summary>Newest picture as a bitmap, or null before the first frame. Call from the drawing thread.</summary>
    public ID2D1Bitmap? Bitmap(Gpu gpu)
    {
        long v = Version; if (v == 0) return null;
        if (v == uploaded && bitmap != null) return bitmap;
        lock (gate) bitmap = UploadBgra(gpu, bitmap, front, Width, Height);
        uploaded = v; return bitmap;
    }

    public bool CopyLatest(ref byte[] target, ref long seen)
    {
        long v = Version; if (v == 0 || v == seen) return false;
        lock (gate) { if (target.Length != front.Length) target = new byte[front.Length]; front.CopyTo(target, 0); }
        seen = v; return true;
    }

    public static unsafe ID2D1Bitmap UploadBgra(Gpu gpu, ID2D1Bitmap? existing, byte[] pixels, int width, int height)
    {
        using var scope = gpu.Lock();
        if (existing != null) { existing.CopyFromMemory(pixels, (uint)width * 4); return existing; }
        fixed (byte* p = pixels)
            return gpu.D2D.CreateBitmap(new Vortice.Mathematics.SizeI(width, height), (IntPtr)p, (uint)width * 4,
                new BitmapProperties1(new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore), 96, 96, BitmapOptions.None));
    }

    public void Dispose() { closing = true; if (!thread.Join(3000)) AppLog.Write("Camera did not stop in time."); bitmap?.Dispose(); }
}
