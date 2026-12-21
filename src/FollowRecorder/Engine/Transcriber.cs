using System.Net.Http;
using System.Security.Cryptography;
using FollowCore;
using Whisper.net;

namespace FollowRecorder.Engine;

sealed record SpeechModel(string File, string Name, int Megabytes);

/// <summary>
/// Whisper speech models. A model is downloaded once, only when the user presses the button, and everything
/// runs on this PC afterwards: no sound ever leaves the computer.
/// </summary>
static class SpeechModels
{
    public static string Folder => Path.Combine(AppLog.Folder, "models");
    public static IReadOnlyList<SpeechModel> All =>
    [
        new("ggml-large-v3-turbo-q5_0.bin", Loc.T("Best (547 MB)", "الأدق (547 ميجابايت)"), 547),
        new("ggml-small.bin", Loc.T("Medium (466 MB)", "متوسط (466 ميجابايت)"), 466),
        new("ggml-base.bin", Loc.T("Fastest (142 MB)", "الأسرع (142 ميجابايت)"), 142)
    ];
    public static SpeechModel Find(string file) => All.FirstOrDefault(m => m.File == file) ?? All[0];
    public static string PathOf(SpeechModel m) => Path.Combine(Folder, m.File);
    public static bool Installed(SpeechModel m) => File.Exists(PathOf(m));

    public static async Task Download(SpeechModel model, IProgress<double> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Folder); string target = PathOf(model), temp = target + ".download";
        string url = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + model.File; string? expected = null;
        // The first answer (a redirect) carries the SHA-256 of the file.
        using (var direct = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
        using (var head = await direct.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), cancel))
            if (head.Headers.TryGetValues("X-Linked-ETag", out var tags)) expected = tags.First().Trim('"');
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel); response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? model.Megabytes * 1_000_000L, done = 0;
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))!).AvailableFreeSpace < total + 200_000_000) throw new IOException(Loc.T("Not enough free space for the model.", "لا توجد مساحة كافية للنموذج."));
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[1 << 17];
            await using (var input = await response.Content.ReadAsStreamAsync(cancel))
            await using (var output = File.Create(temp))
                while (true)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel); stall.CancelAfter(TimeSpan.FromSeconds(45)); int n;
                    try { n = await input.ReadAsync(buffer, stall.Token); }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new IOException(Loc.T("The download stopped. Check the internet connection and try again.", "توقف التنزيل. تحقق من اتصال الإنترنت وحاول مرة أخرى.")); }
                    if (n == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, n), cancel); sha.AppendData(buffer, 0, n); done += n; progress.Report(done / (double)total);
                }
            string actual = Convert.ToHexStringLower(sha.GetHashAndReset());
            if (done < total || (expected is { Length: 64 } && !actual.Equals(expected, StringComparison.OrdinalIgnoreCase)))
                throw new IOException(Loc.T("The downloaded file is damaged. Please try again.", "الملف الذي نُزّل تالف. حاول مرة أخرى."));
            File.Move(temp, target, true); AppLog.Write($"Speech model {model.File} installed, {done} bytes");
        }
        finally { try { File.Delete(temp); } catch { } }
    }
}

static class Transcriber
{
    /// <summary>Recognize speech in the project's voice track. Times are positions in the recording.</summary>
    public static async Task<List<Caption>> Run(RecordingProject project, string modelPath, string language, int maxChars, IProgress<double> progress, CancellationToken cancel)
    {
        string file = project.MicFile ?? project.SystemFile ?? throw new InvalidOperationException(Loc.T("This recording has no sound.", "هذا التسجيل بلا صوت."));
        var samples = await Task.Run(() => Load16k(project.PathOf(file), cancel), cancel); var found = new List<Caption>(); var watch = System.Diagnostics.Stopwatch.StartNew();
        await Task.Run(async () =>
        {
            using var factory = WhisperFactory.FromPath(modelPath);
            await using var processor = factory.CreateBuilder().WithLanguage(language).WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 10)).WithNoContext()
                .WithProgressHandler(p => progress.Report(p / 100.0)).Build();
            await foreach (var s in processor.ProcessAsync(samples, cancel))
            {
                string text = s.Text.Trim(); double a = s.Start.TotalSeconds, b = Math.Min(s.End.TotalSeconds, project.Duration);
                // Whisper invents sentences for silence and describes noises in brackets.
                if (text.Length == 0 || b <= a || (text[0] is '[' or '(' or '*' && text[^1] is ']' or ')' or '*') || Loudness(samples, a, b) < 0.0015) continue;
                found.Add(new Caption { Start = a, End = b, Text = text });
            }
        }, cancel);
        AppLog.Write($"Captions: {found.Count} sentences from {project.Duration:0}s in {watch.Elapsed.TotalSeconds:0}s, {Path.GetFileName(modelPath)}");
        var levels = new float[samples.Length / 160]; // 10 ms each
        for (int i = 0; i < levels.Length; i++) { double sum = 0; for (int k = 0; k < 160; k++) sum += samples[i * 160 + k] * samples[i * 160 + k]; levels[i] = (float)Math.Sqrt(sum / 160); }
        return Captions.Shorten(found, maxChars, Silence.Spoken(levels, 0.01));
    }

    private static double Loudness(float[] s, double from, double to)
    {
        int a = Math.Clamp((int)(from * 16000), 0, s.Length), b = Math.Clamp((int)(to * 16000), a, s.Length); double best = 0;
        for (int i = a; i < b; i += 1600) { double sum = 0; int n = Math.Min(1600, b - i); for (int k = 0; k < n; k++) sum += s[i + k] * s[i + k]; best = Math.Max(best, Math.Sqrt(sum / n)); }
        return best;
    }

    /// <summary>48 kHz track to 16 kHz mono, low-passed first so high sounds do not fold back as noise.</summary>
    internal static float[] Load16k(string wav, CancellationToken cancel)
    {
        const int taps = 63, half = taps / 2; var filter = new double[taps]; double total = 0;
        for (int i = 0; i < taps; i++)
        {
            double x = i - half, sinc = x == 0 ? 1 : Math.Sin(2 * Math.PI * 7200 / 48000 * x) / (2 * Math.PI * 7200 / 48000 * x);
            filter[i] = sinc * (0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (taps - 1))); total += filter[i];
        }
        using var track = new WavTrack(wav); int c = track.Channels; const int block = 48000; var output = new float[track.Frames / 3]; var raw = new float[(block + taps) * c]; var mono = new float[block + taps];
        for (long at = 0; at < track.Frames; at += block)
        {
            cancel.ThrowIfCancellationRequested(); raw.AsSpan().Clear(); long first = at - half; int skip = first < 0 ? (int)-first : 0; track.Read(first + skip, raw.AsSpan(skip * c));
            for (int i = 0; i < mono.Length; i++) mono[i] = c == 1 ? raw[i] : (raw[2 * i] + raw[2 * i + 1]) / 2;
            for (int i = 0; i < block; i += 3)
            {
                long o = (at + i) / 3; if (o >= output.Length) break;
                double v = 0; for (int k = 0; k < taps; k++) v += mono[i + k] * filter[k];
                output[o] = (float)(v / total);
            }
        }
        return output;
    }
}
