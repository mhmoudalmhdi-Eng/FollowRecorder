namespace FollowCore;

/// <summary>
/// Lines captured audio up with the recording clock.
///
/// Devices deliver audio in bursts, may deliver nothing at all (system audio
/// while nothing plays) and run on their own clock. Every block is therefore
/// placed by its arrival time: small jitter is ignored, silence is left where
/// nothing arrived, and drift is corrected. Blocks can only arrive late, never
/// early, so the earliest arrivals show the true position and the track is
/// quietly moved there with a short cross-fade. Sound can never slide away from
/// the picture no matter how busy the machine is. Positions are absolute
/// sample frames since the start of the recording. Thread-safe.
/// </summary>
public sealed class TimelineBuffer
{
    private readonly float[] ring;
    private readonly int channels, capacity, tolerance, window;
    private readonly object gate = new();
    private long writePos, readPos, earliest = long.MaxValue, sinceCheck;

    public TimelineBuffer(int rate, int channels, double seconds = 8, double toleranceSeconds = 0.06)
    {
        this.channels = channels;
        capacity = (int)(rate * seconds); window = rate;
        tolerance = (int)(rate * toleranceSeconds);
        ring = new float[capacity * channels];
    }

    public int Corrections { get; private set; }

    /// <param name="endPosition">Recording time, in sample frames, at which this block finished arriving.</param>
    public void Write(ReadOnlySpan<float> samples, long endPosition)
    {
        int count = samples.Length / channels;
        if (count == 0) return;
        lock (gate)
        {
            long expected = endPosition - count;
            if (writePos < readPos) writePos = readPos;
            if (expected - writePos > tolerance) { writePos = expected; Corrections++; earliest = long.MaxValue; sinceCheck = 0; } // gap: stays silent
            else
            {
                earliest = Math.Min(earliest, expected - writePos); sinceCheck += count;
                long late = -earliest;
                if (late > tolerance || (sinceCheck >= window && late > window / 100))
                {
                    int skip = (int)Math.Min(Math.Max(0, count - 1), late), fade = Math.Min(Math.Min(skip, count - skip), window / 200);
                    var rest = samples[(skip * channels)..].ToArray();
                    for (int i = 0; i < fade; i++)
                        for (int c = 0; c < channels; c++)
                        {
                            float k = (i + 1f) / (fade + 1);
                            rest[i * channels + c] = samples[i * channels + c] * (1 - k) + rest[i * channels + c] * k;
                        }
                    samples = rest; count -= skip; Corrections++; earliest = long.MaxValue; sinceCheck = 0;
                }
                else if (sinceCheck >= window) { earliest = long.MaxValue; sinceCheck = 0; }
            }
            if (writePos < 0) { int skip = (int)Math.Min(count, -writePos); samples = samples[(skip * channels)..]; count -= skip; writePos += skip; }
            if (count > capacity) { int skip = count - capacity; samples = samples[(skip * channels)..]; count = capacity; writePos += skip; }
            for (int i = 0; i < count; i++)
            {
                int at = (int)((writePos + i) % capacity) * channels;
                for (int c = 0; c < channels; c++) ring[at + c] = samples[i * channels + c];
            }
            writePos += count;
        }
    }

    /// <summary>Read the next frames in order; anything that never arrived is silence.</summary>
    public void Read(Span<float> output)
    {
        int count = output.Length / channels;
        lock (gate)
        {
            for (int i = 0; i < count; i++, readPos++)
            {
                int at = (int)(readPos % capacity) * channels;
                bool valid = readPos < writePos && readPos >= writePos - capacity;
                for (int c = 0; c < channels; c++)
                {
                    output[i * channels + c] = valid ? ring[at + c] : 0;
                    if (valid) ring[at + c] = 0; // consumed cells become silence for the next lap
                }
            }
        }
    }
}

public enum VoicePreset { Off, Clean, PodcastWarm, CrispTutorial }

/// <summary>Gentle voice clean-up: rumble filter, optional studio EQ preset, plus a smooth gate that lowers room noise between sentences.</summary>
public sealed class VoiceCleaner(int rate)
{
    private readonly Biquad highPass = Biquad.HighPass(rate, 80);
    private readonly Biquad lowWarmth = Biquad.Peaking(rate, 180, 0.9, 3.0);
    private readonly Biquad highPresence = Biquad.Peaking(rate, 3800, 1.0, 2.8);
    private readonly Biquad crispAir = Biquad.Peaking(rate, 4800, 0.9, 4.0);
    private readonly double attack = 1 - Math.Exp(-1 / (rate * 0.004)), release = 1 - Math.Exp(-1 / (rate * 0.18));
    private readonly double envelopeRelease = 1 - Math.Exp(-1 / (rate * 0.05));
    private double envelope, gain = 1;
    public double ThresholdDb { get; set; } = -42;
    public double FloorDb { get; set; } = -22;
    public VoicePreset Preset { get; set; } = VoicePreset.Clean;

    public void Process(Span<float> mono)
    {
        if (Preset == VoicePreset.Off) return;
        double threshold = Math.Pow(10, ThresholdDb / 20), floor = Math.Pow(10, FloorDb / 20);
        for (int i = 0; i < mono.Length; i++)
        {
            double v = highPass.Process(mono[i]);
            if (Preset == VoicePreset.PodcastWarm) v = highPresence.Process(lowWarmth.Process(v));
            else if (Preset == VoicePreset.CrispTutorial) v = crispAir.Process(v);
            double level = Math.Abs(v);
            envelope = level > envelope ? level : envelope + (level - envelope) * envelopeRelease;
            double target = envelope >= threshold ? 1 : Math.Max(floor, Math.Pow(envelope / threshold, 2));
            gain += (target - gain) * (target > gain ? attack : release);
            mono[i] = (float)(v * gain);
        }
    }
}

/// <summary>Peak limiter: keeps loud moments below the ceiling without clipping.</summary>
public sealed class Limiter(int rate, double ceilingDb = -1)
{
    private readonly double ceiling = Math.Pow(10, ceilingDb / 20), release = 1 - Math.Exp(-1 / (rate * 0.12));
    private double gain = 1;

    public void Process(Span<float> stereo)
    {
        for (int i = 0; i + 1 < stereo.Length; i += 2)
        {
            double peak = Math.Max(Math.Abs(stereo[i]), Math.Abs(stereo[i + 1]));
            double target = peak * gain > ceiling ? ceiling / peak : Math.Min(1, gain + (1 - gain) * release);
            gain = peak * target > ceiling ? ceiling / peak : target;
            stereo[i] = (float)(stereo[i] * gain); stereo[i + 1] = (float)(stereo[i + 1] * gain);
        }
    }
}

/// <summary>Slow automatic level for live recording, where the whole file is not known in advance.</summary>
public sealed class AutoLevel(int rate)
{
    private double gain = 1, average;
    public void Process(Span<float> mono)
    {
        if (mono.Length == 0) return;
        double sum = 0;
        foreach (var v in mono) sum += v * v;
        double rms = Math.Sqrt(sum / mono.Length), dt = mono.Length / (double)rate;
        if (rms > 0.01) average += (rms - average) * Math.Min(1, dt / (average == 0 ? dt : 1.5)); // speech only
        double wanted = average > 0 ? Math.Clamp(0.11 / average, 0.4, 4) : 1, start = gain;
        gain += (wanted - gain) * Math.Min(1, dt / 1.0);
        for (int i = 0; i < mono.Length; i++) mono[i] = (float)(mono[i] * (start + (gain - start) * i / mono.Length));
    }
}

public sealed class Biquad(double b0, double b1, double b2, double a1, double a2)
{
    private double z1, z2;
    public double Process(double x)
    {
        double y = b0 * x + z1;
        z1 = b1 * x - a1 * y + z2; z2 = b2 * x - a2 * y;
        return y;
    }
    public static Biquad HighPass(double rate, double hz, double q = 0.7071)
    {
        double w = 2 * Math.PI * hz / rate, c = Math.Cos(w), alpha = Math.Sin(w) / (2 * q), a0 = 1 + alpha;
        return new Biquad((1 + c) / 2 / a0, -(1 + c) / a0, (1 + c) / 2 / a0, -2 * c / a0, (1 - alpha) / a0);
    }
    public static Biquad Peaking(double rate, double hz, double q, double gainDb)
    {
        double a = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * hz / rate, c = Math.Cos(w), alpha = Math.Sin(w) / (2 * q);
        double a0 = 1 + alpha / a;
        return new Biquad((1 + alpha * a) / a0, -2 * c / a0, (1 - alpha * a) / a0, -2 * c / a0, (1 - alpha / a) / a0);
    }
}

/// <summary>Integrated loudness (ITU-R BS.1770 / EBU R128) for 48 kHz stereo.</summary>
public sealed class LoudnessMeter
{
    private const int Hop = 4800; // 100 ms
    private readonly Biquad[] shelf = [Shelf(), Shelf()], rlb = [Rlb(), Rlb()];
    private readonly List<double> hops = [];
    private double sum; private int filled;

    private static Biquad Shelf() => new(1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585);
    private static Biquad Rlb() => new(1, -2, 1, -1.99004745483398, 0.99007225036621);

    public void Add(ReadOnlySpan<float> stereo)
    {
        for (int i = 0; i + 1 < stereo.Length; i += 2)
        {
            for (int c = 0; c < 2; c++) { double v = rlb[c].Process(shelf[c].Process(stereo[i + c])); sum += v * v; }
            if (++filled == Hop) { hops.Add(sum / Hop); sum = 0; filled = 0; }
        }
    }

    /// <summary>LUFS, or null when the audio is effectively silent.</summary>
    public double? Integrated()
    {
        var blocks = new List<double>();
        for (int i = 0; i + 4 <= hops.Count; i++) blocks.Add((hops[i] + hops[i + 1] + hops[i + 2] + hops[i + 3]) / 4);
        static double Lufs(double p) => -0.691 + 10 * Math.Log10(Math.Max(p, 1e-12));
        blocks.RemoveAll(b => Lufs(b) < -70);
        if (blocks.Count == 0) return null;
        double gate = Lufs(blocks.Average()) - 10;
        blocks.RemoveAll(b => Lufs(b) < gate);
        return blocks.Count == 0 ? null : Lufs(blocks.Average());
    }
}

public static class Silence
{
    /// <summary>
    /// Pauses worth cutting. The threshold adapts to the recording: it sits between the room noise
    /// (10th percentile) and normal speech (90th percentile).
    /// </summary>
    /// <param name="levels">RMS level of consecutive blocks.</param>
    public static List<(double Start, double End)> Find(IReadOnlyList<float> levels, double blockSeconds,
        double minSilence = 0.7, double padding = 0.15)
    {
        var result = new List<(double, double)>();
        if (levels.Count == 0) return result;
        var sorted = levels.Order().ToArray();
        double noise = Math.Max(1e-5, sorted[(int)(sorted.Length * 0.10)]), speech = sorted[(int)(sorted.Length * 0.90)];
        if (speech < 0.003) return result;                  // nobody talks: nothing sensible to cut
        if (speech / noise < 4) return result;              // no clear difference between speech and background
        double threshold = Math.Clamp(noise * Math.Pow(speech / noise, 0.4), 0.0008, speech * 0.35);
        int start = -1;
        for (int i = 0; i <= levels.Count; i++)
        {
            bool quiet = i < levels.Count && levels[i] < threshold;
            if (quiet) { if (start < 0) start = i; continue; }
            if (start < 0) continue;
            double a = start == 0 ? 0 : start * blockSeconds + padding;
            double b = i == levels.Count ? i * blockSeconds : i * blockSeconds - padding;
            if ((i - start) * blockSeconds >= minSilence && b - a > 0.2) result.Add((a, b));
            start = -1;
        }
        return result;
    }

    /// <summary>The parts between the pauses, with 0.1 s kept on both sides.</summary>
    public static List<(double Start, double End)> Spoken(IReadOnlyList<float> levels, double blockSeconds)
    {
        var result = new List<(double, double)>(); double at = 0, end = levels.Count * blockSeconds;
        foreach (var (a, b) in Find(levels, blockSeconds, 0.4, 0.1)) { if (a > at) result.Add((at, a)); at = b; }
        if (end - at > 1e-6) result.Add((at, end));
        return result;
    }

    /// <summary>Smooth per-block gain factors (0..1) that attenuate background music whenever speech is present.</summary>
    public static float[] DuckingEnvelope(IReadOnlyList<float> speechLevels, double blockSeconds,
        double duckDb = -16, double attackSeconds = 0.15, double releaseSeconds = 0.45)
    {
        var gain = new float[speechLevels.Count];
        if (gain.Length == 0) return gain;
        var spoken = Spoken(speechLevels, blockSeconds);
        double duckGain = Math.Pow(10, duckDb / 20.0);
        double aAtk = 1 - Math.Exp(-blockSeconds / Math.Max(0.01, attackSeconds));
        double aRel = 1 - Math.Exp(-blockSeconds / Math.Max(0.01, releaseSeconds));
        double cur = 1.0; int si = 0;
        for (int i = 0; i < gain.Length; i++)
        {
            double t = (i + 0.5) * blockSeconds;
            while (si < spoken.Count && spoken[si].End < t) si++;
            bool talking = si < spoken.Count && t >= spoken[si].Start && t <= spoken[si].End;
            double target = talking ? duckGain : 1.0;
            cur += (target - cur) * (target < cur ? aAtk : aRel);
            gain[i] = (float)cur;
        }
        return gain;
    }
}
