using FollowCore;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace FollowRecorder.Engine;

enum VideoCodec { H264, Hevc, Hevc444 }

/// <summary>
/// MP4 writer (H.264 / HEVC + AAC) that takes frames straight from the graphics card.
/// Uses the card's encoder when there is one and the Windows software encoder otherwise.
/// With fragmented = true the file stays readable even if the process dies half way.
/// </summary>
sealed class VideoFileWriter : IDisposable
{
    public const int AudioRate = 48000;
    private static readonly Guid RateControl = new("1c0608e9-370c-4710-8a58-cb6181c42423"), MeanBitrate = new("f7222374-2144-4815-b550-a37f8e12ee52"),
        MaxBitrate = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465"), GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1"),
        BPictures = new("8d390aac-dc5c-4200-b57f-814d04babab2"),
        // CODECAPI_AVEncCommonQualityVsSpeed (Windows SDK codecapi.h). The pre-3.2.0
        // GUID (ca37e2be...) was wrong, so QvS never reached the encoder.
        QualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f"), H264Cabac = new("ee6cad62-d305-4248-a50e-e1b255f7caf8"),
        // 4.0: CODECAPI_AVEncVideoOutputColor* (codecapi.h). The HEVC encoders wrote no colour description
        // into the stream (only the container had it), so ffmpeg-based players and uploads read the
        // colours as BT.601 (red -22, green +20). These ask the encoder to write BT.709 limited range.
        OutPrimaries = new("be95907c-9d04-4921-8985-a6d6d87d1a6c"), OutTransfer = new("4a7f884a-ea11-460d-bf57-b88bc75900de"),
        OutMatrix = new("a9b90444-af40-4310-8fbe-ed6d933f892b"), OutRange = new("972835ed-87b5-4e95-9500-c73958566e54");
    private readonly IMFSinkWriter? writer;
    private readonly Ffmpeg444Writer? ff444;
    private readonly Gpu gpu;
    private readonly ID3D11Texture2D? staging;
    private readonly int video, audio = -1, width, height, fps, meanBitrate, peakBitrate;
    private bool finished;
    // Hardware is the requested path (hardware transforms allowed), not proof
    // of which transform Media Foundation finally selected — say so plainly.
    public bool Hardware { get; private set; }
    public VideoCodec Codec { get; private set; }
    public string Description => ff444 != null
        ? ff444.Description
        : $"{(Codec == VideoCodec.Hevc ? "HEVC" : "H.264")} {(Hardware ? "(GPU allowed)" : "(CPU)")} · Mean {meanBitrate / 1e6:0.00} / Peak {peakBitrate / 1e6:0.00} Mbit/s requested";

    /// <summary>Mean bitrate from the tested FollowCore calibration.</summary>
    public static int Bitrate(int width, int height, int fps, VideoCodec codec, int quality)
        => codec == VideoCodec.Hevc444
            ? VideoFormats.EncoderBitrate444(width, height, fps, quality)
            : VideoFormats.EncoderBitrate(width, height, fps, codec == VideoCodec.Hevc, quality);

    /// <summary>Best available encoder: requested codec (FFmpeg 4:4:4 when selected), then GPU HEVC/H.264, then software H.264.</summary>
    /// <param name="archival">Near-lossless constant-quality 4:4:4; only relevant when <paramref name="codec"/> is Hevc444.</param>
    public static VideoFileWriter Create(Gpu gpu, string path, int width, int height, int fps, VideoCodec codec, int bitrate,
        bool withAudio, bool fragmented, double keyframeSeconds = 2, bool allowHardware = true, int quality = 1,
        bool realTime = true, int? maxBitrate = null, bool archival = false)
    {
        Exception? last = null;
        if (codec == VideoCodec.Hevc444)
        {
            int peak = maxBitrate ?? VideoFormats.EncoderMaxBitrate(bitrate);
            try
            {
                var ff = new Ffmpeg444Writer(gpu, path, width, height, fps, bitrate, peak, withAudio, fragmented, keyframeSeconds, allowHardware, quality, realTime, archival);
                var w = new VideoFileWriter(gpu, ff, width, height, fps, bitrate, peak);
                AppLog.Write($"Writer ready: {w.Description} {width}x{height}@{fps} qualityTier={quality} realTime={realTime} audio={withAudio} fragmented={fragmented}");
                return w;
            }
            catch (Exception e)
            {
                last = e;
                AppLog.Write($"Full Color 4:4:4 unavailable, falling back to standard encoder: {e.Message}");
                try { File.Delete(path); } catch { }
            }
        }
        // 4.0: without FFmpeg, 4:4:4 falls back to H.264, not HEVC: H.264 is written crash-safe (fragmented)
        // while recording and plays everywhere. The HEVC fallback lost the whole file on a crash.
        var fallbackChain = codec == VideoCodec.Hevc444
            ? new[] { (VideoCodec.H264, true), (VideoCodec.H264, false) }
            : new[] { (codec, true), (VideoCodec.H264, true), (VideoCodec.H264, false) }.Distinct().ToArray();
        foreach (var (c, hw) in fallbackChain)
        {
            if (hw && !allowHardware) continue;
            bool frag = fragmented && c != VideoCodec.Hevc; // Windows has no crash-safe container for HEVC
            int rate = c == codec ? bitrate
                : codec == VideoCodec.Hevc444 ? VideoFormats.EncoderBitrate(width, height, fps, hevc: false, quality)
                : (int)Math.Min(bitrate / 0.65, 50_000_000); // HEVC -> H.264 needs more bits for the same picture
            int? peakOverride = c == codec ? maxBitrate : codec == VideoCodec.Hevc444 ? null : (maxBitrate is { } mp ? (int)Math.Min(mp / 0.65, 50_000_000) : null);
            try
            {
                var w = new VideoFileWriter(gpu, path, width, height, fps, c, rate, withAudio, frag, keyframeSeconds, hw, quality, realTime, peakOverride);
                AppLog.Write($"Writer ready: {w.Description} {width}x{height}@{fps} qualityTier={quality} realTime={realTime} audio={withAudio} fragmented={frag}");
                return w;
            }
            catch (Exception e)
            {
                last = e; AppLog.Write($"Encoder {c} hardware={hw} unavailable: {e.Message}");
                try { File.Delete(path); } catch { }
            }
        }
        throw new InvalidOperationException(Loc.T(
            $"Cannot start the MP4 encoder at {width}×{height}, {fps} fps. No video was saved. Try 30 fps or a supported resolution. On Windows N, install Media Feature Pack.",
            $"تعذّر تشغيل مشفّر MP4 بدقة {width}×{height} ومعدل {fps} إطار/ث. لم يُحفظ فيديو. جرّب 30 إطارًا/ث أو دقة يدعمها جهازك. في Windows N ثبّت Media Feature Pack."), last);
    }

    private VideoFileWriter(Gpu gpu, Ffmpeg444Writer ff444, int width, int height, int fps, int bitrate, int peak)
    {
        this.gpu = gpu;
        this.ff444 = ff444;
        (this.width, this.height, this.fps) = (width, height, fps);
        meanBitrate = bitrate;
        peakBitrate = peak;
        Codec = VideoCodec.Hevc444;
        Hardware = ff444.Hardware;
    }

    /// <summary>The file a Media Foundation writer writes (null for the FFmpeg 4:4:4 writer).</summary>
    private readonly string? file;

    private VideoFileWriter(Gpu gpu, string path, int width, int height, int fps, VideoCodec codec, int bitrate,
        bool withAudio, bool fragmented, double keyframeSeconds, bool hardware, int quality, bool realTime, int? maxBitrate)
    {
        MediaPlatform.Start();
        file = path;
        this.gpu = gpu; meanBitrate = bitrate;
        peakBitrate = maxBitrate ?? VideoFormats.EncoderMaxBitrate(bitrate);
        (this.width, this.height, this.fps, Codec, Hardware) = (width, height, fps, codec, hardware);
        using var attributes = MediaFactory.MFCreateAttributes(4);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, hardware ? 1u : 0u);
        attributes.Set(TranscodeAttributeKeys.TranscodeContainertype, fragmented ? TranscodeContainerTypeGuids.Fmpeg4 : TranscodeContainerTypeGuids.Mpeg4);
        if (hardware) attributes.Set(SinkWriterAttributeKeys.D3DManager, gpu.Manager);
        writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attributes);
        try
        {
            uint? level = codec == VideoCodec.H264 && peakBitrate > 25_000_000
                ? (Math.Max(width, height) > 2048 ? 51u : 50u)
                : null;
            using (var output = VideoType(codec == VideoCodec.Hevc ? VideoFormatGuids.Hevc : VideoFormatGuids.H264))
            {
                output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
                output.Set(MediaTypeAttributeKeys.MaxKeyframeSpacing, (uint)Math.Max(1, fps * keyframeSeconds));
                output.Set(MediaTypeAttributeKeys.Mpeg2Profile, codec == VideoCodec.H264 ? 100u : 1u); // High / Main
                if (level is { } lv) output.Set(MediaTypeAttributeKeys.Mpeg2Level, lv);
                output.Set(MediaTypeAttributeKeys.VideoNominalRange, 2u); // 16-235, what every player expects
                try { video = writer.AddStream(output); }
                catch (SharpGen.Runtime.SharpGenException e) when (level != null)
                {
                    AppLog.Write($"H.264 level {level} refused; retrying without explicit level: {e.Message}");
                    output.DeleteItem(MediaTypeAttributeKeys.Mpeg2Level);
                    video = writer.AddStream(output);
                }
            }
            if (withAudio)
            {
                using var output = MediaFactory.MFCreateMediaType();
                output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
                output.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
                output.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)AudioRate);
                output.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u);
                output.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
                output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, quality >= 2 ? 20000u : 16000u); // 160 / 128 kbit/s — plenty for voice, smaller files
                audio = writer.AddStream(output);
            }
            using (var input = VideoType(VideoFormatGuids.Rgb32))
            {
                input.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(width * 4)); // top-down
                input.Set(MediaTypeAttributeKeys.VideoNominalRange, 1u);            // 0-255
                // 3.2.0: Peak-Constrained VBR is the base (RateControl=1). The old
                // Quality-VBR ignored the mean bitrate and the peak cap, so file
                // size was a hope, not a bound. Mean/Peak keep the lean 3.1.0
                // calibration; B-pictures stay (explicit PTS from one clock keeps
                // reorder in sync); QvS now uses the correct SDK GUID.
                // 3.3.0: balance QualityVsSpeed for live capture (protect FPS on
                // Intel/AMD/CPU encoders) while keeping maximum QvS for offline export.
                uint gop = (uint)Math.Max(1, fps * keyframeSeconds);
                uint qvs = realTime
                    ? quality switch { 0 => 50u, 2 => 75u, _ => 65u }
                    : quality switch { 0 => 60u, 2 => 90u, _ => 78u };
                uint peak = (uint)peakBitrate;
                // Fallback ladder: full Peak-VBR (B=2, QvS, CABAC) -> simplified
                // (B=1) -> minimal Peak-VBR (B=0) -> encoder defaults with the
                // output type's average bitrate. Each step is logged honestly.
                bool tuned = false;
                foreach (var (bPics, full, colour) in new[] { (2u, true, true), (2u, true, false), (1u, false, true), (1u, false, false), (0u, false, true), (0u, false, false) })
                {
                    using var tuning = MediaFactory.MFCreateAttributes(full ? 11u : 9u);
                    if (colour)
                    {
                        tuning.Set(OutPrimaries, 2u); // BT.709
                        tuning.Set(OutTransfer, 5u);  // BT.709
                        tuning.Set(OutMatrix, 1u);    // BT.709
                        tuning.Set(OutRange, 2u);     // 16-235
                    }
                    tuning.Set(RateControl, 1u); // PeakConstrainedVBR
                    tuning.Set(MeanBitrate, (uint)bitrate);
                    tuning.Set(MaxBitrate, peak);
                    tuning.Set(GopSize, gop);
                    tuning.Set(BPictures, bPics);
                    if (full)
                    {
                        tuning.Set(QualityVsSpeed, qvs);
                        if (codec == VideoCodec.H264) tuning.Set(H264Cabac, 1u);
                    }
                    try
                    {
                        writer.SetInputMediaType(video, input, tuning);
                        AppLog.Write($"Encoder tuning requested: Peak-VBR Mean={bitrate / 1e6:0.00} Peak={peak / 1e6:0.00} Mbit/s, B={bPics}, GOP={gop}" +
                            (full ? $", QvS={qvs} (correct GUID)" : "") + (colour ? ", BT.709 colour description" : "") + ". Encoder may clamp or ignore optional settings.");
                        tuned = true; break;
                    }
                    catch (SharpGen.Runtime.SharpGenException e)
                    {
                        AppLog.Write($"Peak-VBR tuning B={bPics}{(colour ? " with colour description" : "")} refused: {e.Message}");
                    }
                }
                if (!tuned)
                {
                    AppLog.Write("All Peak-VBR tuning refused; using encoder defaults with the output average bitrate.");
                    writer.SetInputMediaType(video, input, null);
                }
            }
            if (withAudio)
            {
                using var input = MediaFactory.MFCreateMediaType();
                input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
                input.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
                input.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)AudioRate);
                input.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u);
                input.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
                input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 4u);
                input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)AudioRate * 4);
                writer.SetInputMediaType(audio, input, null);
            }
            if (!hardware)
                staging = gpu.CreateTexture(width, height, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
            writer.BeginWriting();
        }
        catch { staging?.Dispose(); writer.Dispose(); throw; }
    }

    private IMFMediaType VideoType(Guid subtype)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        MediaFactory.MFSetAttributeSize(type, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height).CheckError();
        MediaFactory.MFSetAttributeRatio(type, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1).CheckError();
        MediaFactory.MFSetAttributeRatio(type, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1).CheckError();
        type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
        type.Set(MediaTypeAttributeKeys.VideoPrimaries, 2u);   // BT.709, so colours match on phones and the web
        type.Set(MediaTypeAttributeKeys.TransferFunction, 5u);
        type.Set(MediaTypeAttributeKeys.YuvMatrix, 1u);
        return type;
    }

    public void WriteVideo(ID3D11Texture2D texture, double seconds)
    {
        if (ff444 != null) { ff444.WriteVideo(texture, seconds); return; }
        using var buffer = staging == null
            ? MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, texture, 0, false)
            : Readback(texture);
        buffer.CurrentLength = checked(width * height * 4);
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        // Round the two frame boundaries, not each duration independently.
        sample.SampleTime = (long)Math.Round(seconds * 10_000_000);
        sample.SampleDuration = (long)Math.Round((seconds + 1.0 / fps) * 10_000_000) - sample.SampleTime;
        writer!.WriteSample(video, sample);
    }

    // The software (CPU) attempt has no DXGI manager, so GPU surfaces cannot be
    // handed to it (pre-3.2.0 bug). Copy padded Direct3D rows into a top-down
    // system-memory buffer, respecting the GPU row pitch.
    private unsafe IMFMediaBuffer Readback(ID3D11Texture2D texture)
    {
        int stride = checked(width * 4);
        var buffer = MediaFactory.MFCreateMemoryBuffer(checked(stride * height));
        try
        {
            buffer.Lock(out var pointer, out _, out _);
            try
            {
                using var scope = gpu.Lock();
                gpu.Context.CopyResource(staging!, texture);
                var map = gpu.Context.Map(staging!, 0, MapMode.Read);
                try
                {
                    for (int y = 0; y < height; y++)
                        new ReadOnlySpan<byte>((byte*)map.DataPointer + y * (nint)map.RowPitch, stride)
                            .CopyTo(new Span<byte>((byte*)pointer + y * (nint)stride, stride));
                }
                finally { gpu.Context.Unmap(staging!, 0); }
            }
            finally { buffer.Unlock(); }
            return buffer;
        }
        catch { buffer.Dispose(); throw; }
    }

    /// <param name="position">Position of the first sample frame since the start of the file.</param>
    public unsafe void WriteAudio(ReadOnlySpan<float> stereo, long position)
    {
        if (ff444 != null) { ff444.WriteAudio(stereo, position); return; }
        if (audio < 0 || stereo.Length == 0) return;
        using var buffer = MediaFactory.MFCreateMemoryBuffer(stereo.Length * 2);
        buffer.Lock(out var pointer, out _, out _);
        var pcm = new Span<short>((void*)pointer, stereo.Length);
        for (int i = 0; i < stereo.Length; i++) pcm[i] = (short)Math.Clamp(MathF.Round(stereo[i] * 32767), short.MinValue, short.MaxValue);
        buffer.Unlock();
        buffer.CurrentLength = stereo.Length * 2;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        long start = position * 10_000_000 / AudioRate;
        sample.SampleTime = start;
        sample.SampleDuration = (position + stereo.Length / 2) * 10_000_000 / AudioRate - start;
        writer!.WriteSample(audio, sample);
    }

    /// <summary>Completes the file. Throws when it could not be written, e.g. the disk is full.</summary>
    public void Finish()
    {
        if (finished) return;
        finished = true;
        if (ff444 != null) ff444.Finish();
        else
        {
            writer!.Finalize();
            // 4.0: Windows' HEVC encoders leave the colour description out of the stream (the MP4 box has it).
            // FFmpeg, when present, writes it into the stream too, losslessly.
            if (Codec == VideoCodec.Hevc && file != null) Ffmpeg444.TryTagHevc709(file);
        }
    }

    public void Dispose()
    {
        try { Finish(); } catch (Exception e) { AppLog.Write("Finalize failed: " + e.Message); }
        if (ff444 != null) ff444.Dispose();
        else try { writer!.Dispose(); } finally { staging?.Dispose(); }
    }

    // Check compressed video, not just an MP4 header or AAC samples.
    internal static bool HasVideoSample(string path)
    {
        try
        {
            using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null);
            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            for (int i = 0; i < 16; i++)
            {
                using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out _);
                if (sample != null) return true;
                if ((flags & (SourceReaderFlag.Error | SourceReaderFlag.EndOfStream)) != 0) break;
            }
        }
        catch (SharpGen.Runtime.SharpGenException e) { AppLog.Write("Could not read video sample: " + e.Message); }
        return false;
    }

    /// <summary>Copy streams into a normal MP4 without re-encoding. Also repairs interrupted recordings.</summary>
    public static double Remux(string source, string target)
    {
        try
        {
            double dur = RemuxMediaFoundation(source, target);
            if (HasVideoSample(target)) return dur;
            AppLog.Write("MF remux produced no playable video samples; trying FFmpeg remux.");
            try { File.Delete(target); } catch { }
        }
        catch (Exception e)
        {
            if (Ffmpeg444.Available)
            {
                AppLog.Write($"MF remux failed ({e.Message}); trying FFmpeg remux.");
                try { File.Delete(target); } catch { }
            }
            else throw;
        }
        if (Ffmpeg444.TryRemux(source, target, out double ffDur)) return ffDur;
        throw new InvalidDataException("Could not remux video into a playable MP4.");
    }

    private static double RemuxMediaFoundation(string source, string target)
    {
        MediaPlatform.Start();
        using var readerAttributes = MediaFactory.MFCreateAttributes(1);
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(source, readerAttributes);
        using var attributes = MediaFactory.MFCreateAttributes(2);
        attributes.Set(TranscodeAttributeKeys.TranscodeContainertype, TranscodeContainerTypeGuids.Mpeg4);
        attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
        using var sink = MediaFactory.MFCreateSinkWriterFromURL(target, null, attributes);
        var map = new Dictionary<int, int>(); var videoStreams = new HashSet<int>(); int open = 0;
        for (int i = 0; ; i++)
        {
            IMFMediaType type;
            try { type = reader.GetNativeMediaType(i, 0); } catch (SharpGen.Runtime.SharpGenException) { break; }
            using (type)
            {
                if (type.GetGUID(MediaTypeAttributeKeys.MajorType) == MediaTypeGuids.Video) videoStreams.Add(i);
                reader.SetStreamSelection(i, true);
                int s = sink.AddStream(type); sink.SetInputMediaType(s, type, null); map[i] = s; open++;
            }
        }
        if (videoStreams.Count == 0) throw new InvalidDataException("No video stream.");
        sink.BeginWriting();
        long last = 0, count = 0; bool gotVideo = false;
        while (open > 0)
        {
            IMFSample? sample;
            int stream; SourceReaderFlag flags; long time;
            try { sample = reader.ReadSample((int)SourceReaderIndex.AnyStream, SourceReaderControlFlag.None, out stream, out flags, out time); }
            catch (SharpGen.Runtime.SharpGenException) when (count > 0) { break; } // damaged tail: keep everything before it
            using (sample)
            {
                if (sample != null) { sink.WriteSample(map[stream], sample); count++; gotVideo |= videoStreams.Contains(stream); last = Math.Max(last, time + Math.Max(0, sample.SampleDuration)); }
                if (flags.HasFlag(SourceReaderFlag.EndOfStream)) open--;
                if (flags.HasFlag(SourceReaderFlag.Error)) break;
            }
        }
        if (!gotVideo) throw new InvalidDataException("No video samples.");
        sink.Finalize();
        return last / 1e7;
    }
}
