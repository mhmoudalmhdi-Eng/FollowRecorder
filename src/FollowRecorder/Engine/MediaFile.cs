using System.Drawing;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace FollowRecorder.Engine;

/// <summary>Decodes a video on the graphics card, frame by frame or at any time position.</summary>
sealed class VideoReader : IFrameSource
{
    private readonly Gpu gpu; private readonly IMFSourceReader reader; private ID3D11Texture2D picture;
    /// <summary>Top-left of the real picture inside the decoded surface (4.0: decoders pad HEVC to 1088 rows).</summary>
    private readonly int apertureX, apertureY;
    private IMFSample? next; private double nextTime = -1; private bool ended;
    public Size Size { get; }
    public ID2D1Bitmap1 Bitmap { get; private set; }
    /// <summary>Time stamp of the picture currently in <see cref="Bitmap"/>.</summary>
    public double Time { get; private set; } = -1;

    public VideoReader(Gpu gpu, string path)
    {
        this.gpu = gpu; MediaPlatform.Start();
        using var a = MediaFactory.MFCreateAttributes(4);
        a.Set(SourceReaderAttributeKeys.D3DManager, gpu.Manager);
        a.Set(SourceReaderAttributeKeys.EnableAdvancedVideoProcessing, 1u);
        a.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        reader = MediaFactory.MFCreateSourceReaderFromURL(path, a);
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
        using (var type = MediaFactory.MFCreateMediaType())
        {
            type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            type.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Argb32); // same layout as our textures
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }
        using (var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
        {
            MediaFactory.MFGetAttributeSize(current, MediaTypeAttributeKeys.FrameSize, out uint w, out uint h).CheckError();
            Size = new Size((int)w, (int)h);
            // 4.0 fix: the decoded surface may be larger than the picture (1920x1088 for 1080p HEVC 4:4:4).
            // Using the whole surface stretched 8 padding rows into every frame (measured: 12 dB PSNR).
            if (Aperture(current) is { } ap && ap.W > 0 && ap.H > 0 && ap.X + ap.W <= w && ap.Y + ap.H <= h)
            { (apertureX, apertureY) = (ap.X, ap.Y); Size = new Size(ap.W, ap.H); }
        }
        picture = gpu.CreateTexture(Size.Width, Size.Height); Bitmap = gpu.Wrap(picture, false);
    }

    /// <summary>MF_MT_MINIMUM_DISPLAY_APERTURE (else the geometric aperture) as whole pixels.</summary>
    private static (int X, int Y, int W, int H)? Aperture(IMFMediaType type)
    {
        foreach (var key in new[] { MediaTypeAttributeKeys.MinimumDisplayAperture, MediaTypeAttributeKeys.GeometricAperture })
            try
            {
                var b = type.GetBlob(key);
                if (b is not { Length: >= 16 }) continue;
                return (BitConverter.ToInt16(b, 2), BitConverter.ToInt16(b, 6), BitConverter.ToInt32(b, 8), BitConverter.ToInt32(b, 12));
            }
            catch (SharpGen.Runtime.SharpGenException) { }
        return null;
    }

    private bool Fetch()
    {
        if (next != null) return true;
        while (!ended)
        {
            var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
            if (flags.HasFlag(SourceReaderFlag.EndOfStream) || flags.HasFlag(SourceReaderFlag.Error)) ended = true;
            if (sample != null) { next = sample; nextTime = time / 1e7; return true; }
        }
        return false;
    }

    private void Show()
    {
        using var buffer = next!.GetBufferByIndex(0);
        using var dxgi = buffer.QueryInterfaceOrNull<IMFDXGIBuffer>();
        if (dxgi != null)
        {
            using var texture = new ID3D11Texture2D(dxgi.GetResource(typeof(ID3D11Texture2D).GUID));
            var format = texture.Description.Format;
            if (format != picture.Description.Format)
            {
                // Direct3D silently ignores a copy between different layouts (black picture), so follow the decoder.
                if (format is not (Vortice.DXGI.Format.B8G8R8X8_UNorm or Vortice.DXGI.Format.B8G8R8A8_UNorm)) throw new NotSupportedException($"Decoder picture format {format}");
                Bitmap.Dispose(); picture.Dispose(); picture = gpu.CreateTexture(Size.Width, Size.Height, format: format); Bitmap = gpu.Wrap(picture, false);
            }
            using (gpu.Lock())
                gpu.Context.CopySubresourceRegion(picture, 0, 0, 0, 0, texture, dxgi.SubresourceIndex, new Vortice.Mathematics.Box(apertureX, apertureY, 0, apertureX + Size.Width, apertureY + Size.Height, 1));
        }
        else
        {
            var pixels = new byte[Size.Width * Size.Height * 4]; SamplePixels.Copy(next, Size.Width, Size.Height, pixels);
            using (gpu.Lock()) gpu.Context.UpdateSubresource(pixels, picture, 0, (uint)Size.Width * 4);
        }
        Time = nextTime; next.Dispose(); next = null;
    }

    /// <summary>Make Bitmap show the picture that is on screen at time t. Returns false when nothing changed.</summary>
    public bool SeekTo(double t)
    {
        t = Math.Max(0, t); bool changed = false;
        if (t < Time - 0.0005 || (!ended && t > Math.Max(Time, nextTime) + 1.2))
        {
            next?.Dispose(); next = null; ended = false;
            reader.SetCurrentPosition((long)(t * 1e7)); Time = -1; nextTime = -1;
            // Some files answer with the key frame after the requested moment; step back until we are before it.
            for (double back = t - 1.5; Fetch() && nextTime > t + 0.0005; back -= 3)
            {
                next!.Dispose(); next = null; ended = false; nextTime = -1; reader.SetCurrentPosition((long)(Math.Max(0, back) * 1e7));
                if (back <= 0) break;
            }
        }
        while (Fetch() && (nextTime <= t + 0.0005 || Time < 0)) { Show(); changed = true; }
        return changed;
    }

    public void Dispose() { next?.Dispose(); reader.Dispose(); Bitmap.Dispose(); picture.Dispose(); }
}

static class MediaFile
{
    private static readonly Guid DurationKey = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

    private static IMFSourceReader Open(string path)
    {
        MediaPlatform.Start();
        using var a = MediaFactory.MFCreateAttributes(1);
        return MediaFactory.MFCreateSourceReaderFromURL(path, a);
    }

    public static double Duration(string path)
    {
        using var r = Open(path);
        return Convert.ToDouble(r.GetPresentationAttribute((int)SourceReaderIndex.MediaSource, DurationKey).Value) / 1e7;
    }

    public static (Size Size, double Fps) VideoInfo(string path)
    {
        using var r = Open(path);
        using var t = r.GetNativeMediaType((int)SourceReaderIndex.FirstVideoStream, 0);
        MediaFactory.MFGetAttributeSize(t, MediaTypeAttributeKeys.FrameSize, out uint w, out uint h);
        MediaFactory.MFGetAttributeRatio(t, MediaTypeAttributeKeys.FrameRate, out uint n, out uint d);
        return (new Size((int)w, (int)h), n / (double)Math.Max(1, d));
    }

    /// <summary>Extract the sound of any video to a 48 kHz stereo WAV. False when it has no sound.</summary>
    public static unsafe bool ExtractAudio(string path, string wav, CancellationToken cancel = default)
    {
        using var r = Open(path);
        try { r.GetNativeMediaType((int)SourceReaderIndex.FirstAudioStream, 0).Dispose(); }
        catch (SharpGen.Runtime.SharpGenException) { return false; }
        r.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        r.SetStreamSelection(SourceReaderIndex.FirstAudioStream, true);
        using (var type = MediaFactory.MFCreateMediaType())
        {
            type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            type.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Float);
            type.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)AudioInput.Rate);
            type.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u);
            type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 32u);
            type.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 8u);
            type.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)AudioInput.Rate * 8);
            r.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, type);
        }
        using var writer = new WavWriter(wav, AudioInput.Rate, 2); long written = 0; var silence = new float[9600];
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            using var sample = r.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
            if (sample != null)
            {
                using var buffer = sample.ConvertToContiguousBuffer();
                buffer.Lock(out var p, out _, out int length);
                var data = new ReadOnlySpan<float>((void*)p, length / 4);
                long gap = time * AudioInput.Rate / 10_000_000 - written;
                if (gap > 480) while (gap > 0) { int n = (int)Math.Min(gap, 4800); writer.Write(silence.AsSpan(0, n * 2)); gap -= n; written += n; }
                writer.Write(data); written += data.Length / 2; buffer.Unlock();
            }
            if (flags.HasFlag(SourceReaderFlag.EndOfStream) || flags.HasFlag(SourceReaderFlag.Error)) break;
        }
        return written > 0;
    }
}
