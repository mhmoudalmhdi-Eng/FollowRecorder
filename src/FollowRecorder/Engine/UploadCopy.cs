using System.Drawing;
using FollowCore;

namespace FollowRecorder.Engine;

/// <summary>
/// 3.1.0 "upload copy": re-encode a finished MP4 to a platform spec
/// (H.264 High, short side at most 720 and never above the source, 30 fps,
/// Balanced bitrate, B-pictures via the writer tuning, 2 s GOP, AAC 128k)
/// so Facebook/TikTok/Shorts re-compress it as little as possible.
/// The original file is never touched; the copy is a new file.
/// </summary>
static class UploadCopy
{
    public sealed record Result(string Path, long Bytes, string Description, int Width, int Height);

    public static Result Run(string source, string target, IProgress<double>? progress, CancellationToken cancel, bool allowHardware = true, int maxShortSide = 720)
    {
        var (srcSize, _) = MediaFile.VideoInfo(source);
        double duration = MediaFile.Duration(source);
        if (duration <= 0) throw new InvalidDataException(Loc.T("This video has no duration to convert.", "لا توجد مدة لهذا الفيديو لتحويله."));
        var (w, h) = VideoFormats.PlatformOutputSize(srcSize.Width, srcSize.Height, maxShortSide);
        const int fps = 30;
        int mean = VideoFormats.PlatformBitrate(w, h, fps);
        int peak = VideoFormats.PlatformMaxBitrate(mean);
        string temp = target + ".uploading.mp4";
        string wav = target + ".uploading.wav";
        try
        {
            bool hasAudio = MediaFile.ExtractAudio(source, wav, cancel);
            using var gpu = Gpu.Default();
            using var reader = new VideoReader(gpu, source);
            using var compositor = new Compositor(gpu);
            using var pool = new TexturePool(gpu, w, h);
            using var track = hasAudio ? new WavTrack(wav) : null;
            string description;
            using (var writer = VideoFileWriter.Create(gpu, temp, w, h, fps, VideoCodec.H264,
                mean, // pinned platform spec, not the fidelity tiers
                hasAudio, fragmented: false, keyframeSeconds: 2, allowHardware: allowHardware, quality: 1,
                realTime: false, maxBitrate: peak))
            {
                description = writer.Description;
                int total = Math.Max(1, (int)Math.Ceiling(duration * fps));
                var stereo = new float[960 * 2];
                var raw = new float[960 * 2];
                long audioAt = 0;
                for (int i = 0; i < total; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    double t = i / (double)fps;
                    if (track != null)
                    {
                        long until = Math.Min((long)((t + 0.4) * VideoFileWriter.AudioRate), (long)(duration * VideoFileWriter.AudioRate));
                        while (audioAt < until)
                        {
                            int frames = (int)Math.Min(960, until - audioAt);
                            if (track.Channels == 2) track.Read(audioAt, stereo.AsSpan(0, frames * 2));
                            else
                            {
                                track.Read(audioAt, raw.AsSpan(0, frames));
                                for (int s = 0; s < frames; s++) stereo[2 * s] = stereo[2 * s + 1] = raw[s];
                            }
                            writer.WriteAudio(stereo.AsSpan(0, frames * 2), audioAt);
                            audioAt += frames;
                        }
                    }
                    reader.SeekTo(t);
                    TexturePool.Frame? frame; int waited = 0;
                    while ((frame = pool.Rent()) == null)
                    {
                        cancel.ThrowIfCancellationRequested(); Thread.Sleep(1);
                        if (++waited > 20_000) throw new TimeoutException("The encoder stopped responding.");
                    }
                    compositor.Draw(frame.Target, new Size(w, h), new Scene
                    {
                        Screen = reader.Bitmap,
                        ScreenSize = reader.Size,
                        Crop = new RectD(0, 0, reader.Size.Width, reader.Size.Height)
                    });
                    writer.WriteVideo(frame.Texture, t);
                    frame.Return();
                    if (i % 10 == 0) progress?.Report(i / (double)total);
                }
                writer.Finish();
            }
            // Normal MP4 container (faststart-style remux), original untouched.
            VideoFileWriter.Remux(temp, target);
            if (!VideoFileWriter.HasVideoSample(target)) throw new InvalidDataException(Loc.T("The upload copy has no video stream; the original is untouched.", "نسخة الرفع بلا مسار فيديو؛ الملف الأصلي لم يُمس."));
            progress?.Report(1);
            long bytes = new FileInfo(target).Length;
            AppLog.Write($"Upload copy '{Path.GetFileName(target)}' {w}x{h}@30 {description} {bytes / 1e6:0.0} MB from '{Path.GetFileName(source)}'");
            return new Result(target, bytes, description, w, h);
        }
        finally
        {
            try { File.Delete(temp); } catch { }
            try { File.Delete(wav); } catch { }
        }
    }
}
