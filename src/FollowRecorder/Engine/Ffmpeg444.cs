using System.Diagnostics;
using System.Text;
using Vortice.Direct3D11;

namespace FollowRecorder.Engine;

/// <summary>
/// Full-color 4:4:4 HEVC video writer powered by FFmpeg (when installed on the machine).
/// Standard 4:2:0 MP4 cuts chroma resolution to a quarter, softening thin colored lines
/// and small UI text on dark or high-contrast backgrounds. 4:4:4 preserves every pixel's
/// exact color channel 1:1 while remaining natively decodable in Windows Media Foundation
/// via HEVC NVENC / QSV or libx265.
/// </summary>
static class Ffmpeg444
{
    private static readonly object Gate = new();
    private static bool exeSearched;
    private static string? exePath;
    private static readonly Dictionary<bool, (string Encoder, string DisplayName)?> ProbeCache = [];

    public static bool Available => FindExe() != null;

    public static string? FindExe()
    {
        lock (Gate)
        {
            if (exeSearched) return exePath;
            exeSearched = true;
            exePath = LocateExe();
            if (exePath != null) AppLog.Write("FFmpeg found: " + exePath);
            return exePath;
        }
    }

    private static string? LocateExe()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(beside)) return beside;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var fixedPaths = new[]
        {
            Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "ffmpeg.exe"),
            Path.Combine(programFiles, "ffmpeg", "bin", "ffmpeg.exe"),
            @"C:\ffmpeg\bin\ffmpeg.exe",
            Path.Combine(userProfile, "scoop", "shims", "ffmpeg.exe"),
            @"C:\ProgramData\chocolatey\bin\ffmpeg.exe"
        };
        foreach (var p in fixedPaths)
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;

        string wingetPkgs = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(wingetPkgs))
        {
            foreach (var pattern in new[] { "Gyan.FFmpeg*", "BtbN.FFmpeg*" })
            {
                try
                {
                    foreach (var pkg in Directory.GetDirectories(wingetPkgs, pattern))
                    {
                        var found = Directory.GetFiles(pkg, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
                        if (found != null) return found;
                    }
                }
                catch { }
            }
        }
        return null;
    }

    public static (string Encoder, string DisplayName)? ChooseEncoder(bool allowHardware)
    {
        lock (Gate)
        {
            if (ProbeCache.TryGetValue(allowHardware, out var cached)) return cached;
            string? exe = FindExe();
            if (exe == null) return ProbeCache[allowHardware] = null;
            var candidates = allowHardware
                ? new[] { ("hevc_nvenc", "HEVC 4:4:4 (NVIDIA NVENC)"), ("hevc_qsv", "HEVC 4:4:4 (Intel QSV)"), ("libx265", "HEVC 4:4:4 (CPU x265)") }
                : new[] { ("libx265", "HEVC 4:4:4 (CPU x265)") };
            foreach (var (enc, label) in candidates)
            {
                if (Probe(exe, enc))
                {
                    AppLog.Write($"4:4:4 encoder selected (allowHardware={allowHardware}): {label}");
                    return ProbeCache[allowHardware] = (enc, label);
                }
            }
            AppLog.Write($"No usable HEVC 4:4:4 encoder found (allowHardware={allowHardware}).");
            return ProbeCache[allowHardware] = null;
        }
    }

    public static string? ActiveEncoderName(bool allowHardware) => ChooseEncoder(allowHardware)?.DisplayName;

    private static bool Probe(string exe, string encoder)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                Arguments = $"-y -hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:d=0.04:r=25 -frames:v 1 -pix_fmt yuv444p -c:v {encoder} -f null -"
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            if (!p.WaitForExit(4000)) { try { p.Kill(true); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Write the BT.709 limited-range colour description into an HEVC stream in place, without re-encoding
    /// (FFmpeg hevc_metadata). Does nothing when FFmpeg is missing; the file is left as it was on any problem.
    /// </summary>
    public static bool TryTagHevc709(string path)
    {
        string? exe = FindExe();
        if (exe == null || !File.Exists(path)) return false;
        string temp = path + ".tag.mp4";
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                Arguments = $"-y -hide_banner -loglevel error -i \"{path}\" -map 0 -c copy -bsf:v hevc_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=0 \"{temp}\""
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            string err = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(300_000) || p.ExitCode != 0 || !File.Exists(temp) || !VideoFileWriter.HasVideoSample(temp))
            {
                AppLog.Write($"HEVC colour description not added ({p.ExitCode}): {err}");
                try { File.Delete(temp); } catch { }
                return false;
            }
            File.Move(temp, path, true);
            AppLog.Write("HEVC colour description (BT.709) written into the stream.");
            return true;
        }
        catch (Exception e) { AppLog.Write("HEVC colour description: " + e.Message); try { File.Delete(temp); } catch { } return false; }
    }

    public static bool TryRemux(string source, string target, out double duration)
    {
        duration = 0;
        string? exe = FindExe();
        if (exe == null) return false;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                Arguments = $"-y -hide_banner -loglevel error -i \"{source}\" -c copy -movflags +faststart \"{target}\""
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            string err = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(120_000) || p.ExitCode != 0)
            {
                AppLog.Write($"FFmpeg remux failed ({p?.ExitCode}): {err}");
                try { File.Delete(target); } catch { }
                return false;
            }
            if (!File.Exists(target) || !VideoFileWriter.HasVideoSample(target))
            {
                AppLog.Write("FFmpeg remux produced no playable video samples.");
                try { File.Delete(target); } catch { }
                return false;
            }
            try { duration = MediaFile.Duration(target); } catch { duration = 0; }
            return true;
        }
        catch (Exception e)
        {
            AppLog.Write("FFmpeg remux error: " + e.Message);
            try { File.Delete(target); } catch { }
            return false;
        }
    }
}

sealed class Ffmpeg444Writer : IDisposable
{
    private readonly Gpu gpu;
    private readonly ID3D11Texture2D staging;
    private readonly Process proc;
    private readonly Stream stdin;
    private readonly StringBuilder stderr = new();
    private readonly object errLock = new();
    private readonly Task errDrain;
    private readonly WavWriter? wav;
    private readonly string finalPath, videoPath, audioPath;
    private readonly bool withAudio, archival;
    private readonly int width, height, fps, quality, meanBitrate, peakBitrate;
    private readonly byte[] frameBuffer, lastBuffer;
    private int nextSlot;
    private long audioSamplesWritten;
    private bool finished, disposed;

    public string EncoderLabel { get; }
    public string Description => archival
        ? $"{EncoderLabel} · Archival near-lossless 4:4:4"
        : $"{EncoderLabel} · Mean {meanBitrate / 1e6:0.00} / Peak {peakBitrate / 1e6:0.00} Mbit/s requested";
    public bool Hardware { get; }

    public Ffmpeg444Writer(Gpu gpu, string path, int width, int height, int fps, int bitrate, int peak,
        bool withAudio, bool fragmented, double keyframeSeconds, bool allowHardware, int quality, bool realTime,
        bool archival = false)
    {
        string exe = Ffmpeg444.FindExe() ?? throw new FileNotFoundException("FFmpeg executable was not found.");
        var chosen = Ffmpeg444.ChooseEncoder(allowHardware)
            ?? throw new NotSupportedException("No HEVC 4:4:4 encoder is available on this system.");

        this.gpu = gpu;
        finalPath = path;
        this.width = width;
        this.height = height;
        this.fps = fps;
        this.withAudio = withAudio;
        this.archival = archival;
        this.quality = quality;
        meanBitrate = bitrate;
        peakBitrate = peak;
        EncoderLabel = chosen.DisplayName;
        Hardware = chosen.Encoder != "libx265";

        videoPath = withAudio ? path + ".v444.mp4" : path;
        audioPath = path + ".a444.wav";
        int byteCount = checked(width * height * 4);
        frameBuffer = new byte[byteCount];
        lastBuffer = new byte[byteCount];

        int gop = Math.Max(1, (int)Math.Round(fps * keyframeSeconds));
        // Archival near-lossless: constant-quality targets far below the normal
        // tiers. The NVENC mean/peak caps are dropped there (pure CQ, -b:v 0)
        // because the calibrated caps would defeat CQ 9 on detailed screens;
        // QSV global_quality and x265 CRF carry no bitrate caps to begin with.
        string encArgs = archival
            ? chosen.Encoder switch
            {
                "hevc_nvenc" => $"-c:v hevc_nvenc -pix_fmt yuv444p -preset {(realTime ? "p4" : "p5")} -tune hq -rc vbr -cq 9 -b:v 0 -g {gop}",
                "hevc_qsv" => $"-c:v hevc_qsv -pix_fmt yuv444p -global_quality 12 -g {gop}",
                _ => $"-c:v libx265 -pix_fmt yuv444p -preset {(realTime ? "ultrafast" : "superfast")} -crf 11 -g {gop} -x265-params log-level=error"
            }
            : chosen.Encoder switch
            {
                "hevc_nvenc" => $"-c:v hevc_nvenc -pix_fmt yuv444p -preset {(realTime ? "p4" : "p5")} -tune hq -rc vbr -cq {(quality switch { 0 => 19, 2 => 12, _ => 15 })} -b:v {bitrate} -maxrate {peak} -bufsize {peak} -g {gop}",
                "hevc_qsv" => $"-c:v hevc_qsv -pix_fmt yuv444p -global_quality {(quality switch { 0 => 21, 2 => 14, _ => 17 })} -g {gop}",
                _ => $"-c:v libx265 -pix_fmt yuv444p -preset {(realTime ? "ultrafast" : "superfast")} -crf {(quality switch { 0 => 20, 2 => 13, _ => 16 })} -g {gop} -x265-params log-level=error"
            };
        string movFlags = fragmented ? "-movflags +frag_keyframe+empty_moov+default_base_moof" : "-movflags +faststart";
        string args = $"-y -hide_banner -loglevel error -f rawvideo -pix_fmt bgra -video_size {width}x{height} -framerate {fps} -i pipe:0 " +
                      "-vf \"scale=out_color_matrix=bt709:out_range=tv:flags=accurate_rnd+full_chroma_int,format=yuv444p\" " +
                      $"{encArgs} -colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv {movFlags} \"{videoPath}\"";

        staging = gpu.CreateTexture(width, height, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
        try
        {
            if (withAudio) wav = new WavWriter(audioPath, VideoFileWriter.AudioRate, 2);
            var psi = new ProcessStartInfo(exe)
            {
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true
            };
            proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FFmpeg.");
            stdin = proc.StandardInput.BaseStream;
            errDrain = Task.Run(() =>
            {
                try
                {
                    string? line;
                    while ((line = proc.StandardError.ReadLine()) != null)
                        lock (errLock) { if (stderr.Length < 4096) stderr.AppendLine(line); }
                }
                catch { }
            });
            AppLog.Write($"FFmpeg 4:4:4 started: {chosen.DisplayName} {width}x{height}@{fps} GOP={gop} realTime={realTime} frag={fragmented} audio={withAudio} archival={archival}");
        }
        catch
        {
            wav?.Dispose();
            staging.Dispose();
            try { File.Delete(videoPath); } catch { }
            try { File.Delete(audioPath); } catch { }
            throw;
        }
    }

    public unsafe void WriteVideo(ID3D11Texture2D texture, double seconds)
    {
        if (finished || disposed) return;
        int stride = checked(width * 4);
        using (gpu.Lock())
        {
            gpu.Context.CopyResource(staging, texture);
            var map = gpu.Context.Map(staging, 0, MapMode.Read);
            try
            {
                for (int y = 0; y < height; y++)
                    new ReadOnlySpan<byte>((byte*)map.DataPointer + y * (nint)map.RowPitch, stride)
                        .CopyTo(frameBuffer.AsSpan(y * stride, stride));
            }
            finally { gpu.Context.Unmap(staging, 0); }
        }

        int slot = Math.Max(nextSlot, (int)Math.Round(seconds * fps));
        if (nextSlot > 0 && slot > nextSlot)
        {
            int dup = Math.Min(slot - nextSlot, fps * 2);
            for (int i = 0; i < dup; i++) stdin.Write(lastBuffer, 0, lastBuffer.Length);
        }
        stdin.Write(frameBuffer, 0, frameBuffer.Length);
        Buffer.BlockCopy(frameBuffer, 0, lastBuffer, 0, frameBuffer.Length);
        nextSlot = slot + 1;
    }

    public void WriteAudio(ReadOnlySpan<float> stereo, long position)
    {
        if (wav == null || stereo.Length == 0 || finished || disposed) return;
        if (position > audioSamplesWritten)
        {
            long gap = Math.Min(position - audioSamplesWritten, VideoFileWriter.AudioRate * 5L);
            if (gap > 0)
            {
                var silence = new float[960 * 2];
                while (gap > 0)
                {
                    int n = (int)Math.Min(960, gap);
                    wav.Write(silence.AsSpan(0, n * 2));
                    gap -= n;
                    audioSamplesWritten += n;
                }
            }
        }
        wav.Write(stereo);
        audioSamplesWritten += stereo.Length / 2;
    }

    public void Finish()
    {
        if (finished) return;
        finished = true;
        try { stdin.Flush(); } catch { }
        try { stdin.Close(); } catch { }
        if (!proc.WaitForExit(30_000))
        {
            try { proc.Kill(true); } catch { }
            throw new TimeoutException("FFmpeg did not finish encoding in time.");
        }
        try { errDrain.Wait(2000); } catch { }
        wav?.Dispose();

        string errText; lock (errLock) errText = stderr.ToString().Trim();
        if (proc.ExitCode != 0 && nextSlot > 0)
            throw new IOException($"FFmpeg 4:4:4 encoding failed (code {proc.ExitCode}): {errText}");

        if (withAudio && File.Exists(videoPath))
        {
            if (File.Exists(audioPath) && audioSamplesWritten > 0)
            {
                string exe = Ffmpeg444.FindExe()!;
                string audioBitrate = quality >= 2 || archival ? "160k" : "128k";
                var psi = new ProcessStartInfo(exe)
                {
                    Arguments = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -i \"{audioPath}\" -c:v copy -c:a aac -b:a {audioBitrate} -shortest -movflags +faststart \"{finalPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                };
                using var mux = Process.Start(psi) ?? throw new IOException("Failed to start FFmpeg audio mux.");
                string muxErr = mux.StandardError.ReadToEnd();
                if (!mux.WaitForExit(120_000) || mux.ExitCode != 0)
                {
                    AppLog.Write($"FFmpeg audio mux failed ({mux.ExitCode}): {muxErr}");
                    throw new IOException($"Could not mux audio into 4:4:4 MP4: {muxErr}");
                }
                try { File.Delete(videoPath); } catch { }
                try { File.Delete(audioPath); } catch { }
            }
            else
            {
                File.Move(videoPath, finalPath, overwrite: true);
                try { File.Delete(audioPath); } catch { }
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { Finish(); } catch (Exception e) { AppLog.Write("FFmpeg 4:4:4 finalize failed: " + e.Message); }
        try { if (!proc.HasExited) proc.Kill(true); } catch { }
        try { proc.Dispose(); } catch { }
        try { wav?.Dispose(); } catch { }
        staging.Dispose();
    }
}
