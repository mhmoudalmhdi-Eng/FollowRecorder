using System.Diagnostics;
using FollowCore;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace FollowRecorder.Engine;

/// <summary>Recording time: runs while recording, stands still while paused.</summary>
sealed class RecordingClock
{
    private readonly Stopwatch watch = new();
    public void Start() => watch.Start();
    public void Stop() => watch.Stop();
    public bool Running => watch.IsRunning;
    public double Seconds => watch.Elapsed.TotalSeconds;
    /// <summary>Recording time of a moment given as performance counter time in 100 ns units.</summary>
    public double SecondsAt(long qpc100ns) => Seconds - (Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency) - qpc100ns) / 1e7;
}

sealed record AudioDevice(string Id, string Name)
{
    public override string ToString() => Name;
    public static List<AudioDevice> Microphones()
    {
        var list = new List<AudioDevice>();
        try
        {
            using var all = new MMDeviceEnumerator();
            foreach (var d in all.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) using (d) list.Add(new AudioDevice(d.ID, d.FriendlyName));
        }
        catch (Exception e) { AppLog.Write("Microphone list: " + e.Message); }
        return list;
    }
}

/// <summary>
/// One live audio input: the microphone or whatever the PC is playing. Windows stamps every packet
/// with the exact time it was heard, and that time (not the moment we got round to reading it)
/// decides its place on the recording timeline. If the device disappears, or the default output
/// changes because headphones were plugged in, it reconnects while the recording keeps going.
/// </summary>
sealed class AudioInput : IDisposable
{
    public const int Rate = 48000;
    private readonly bool loopback; private readonly string? deviceId; private readonly RecordingClock clock;
    private readonly Thread thread; private volatile bool closing; private readonly ManualResetEventSlim opened = new();
    private long received;
    public int Channels { get; }
    public TimelineBuffer Timeline { get; }
    public string? Problem { get; private set; }
    /// <summary>Seconds added to every time stamp, for devices whose driver reports a wrong time.</summary>
    public double Offset { get; init; }
    public long Received => Interlocked.Read(ref received);

    public AudioInput(bool loopback, string? deviceId, RecordingClock clock)
    {
        (this.loopback, this.deviceId, this.clock) = (loopback, deviceId, clock);
        Channels = loopback ? 2 : 1;
        Timeline = new TimelineBuffer(Rate, Channels);
        thread = new Thread(Loop) { IsBackground = true, Name = "FollowRecorder.Audio", Priority = ThreadPriority.AboveNormal };
        thread.SetApartmentState(ApartmentState.MTA); thread.Start();
        opened.Wait(3000); // a driver that hangs must not hang the recorder
    }

    private MMDevice Choose(MMDeviceEnumerator all)
    {
        if (!loopback && deviceId != null)
            try { var d = all.GetDevice(deviceId); if (d.State == DeviceState.Active) return d; d.Dispose(); } catch (System.Runtime.InteropServices.COMException) { }
        return all.GetDefaultAudioEndpoint(loopback ? DataFlow.Render : DataFlow.Capture, Role.Multimedia);
    }

    private void Loop()
    {
        using var all = new MMDeviceEnumerator();
        while (!closing)
        {
            try { Capture(all); }
            catch (Exception e)
            {
                if (Problem == null && !closing) AppLog.Write($"{(loopback ? "System sound" : "Microphone")} not available: {e.Message}");
                Problem = e.Message;
            }
            opened.Set();
            for (int i = 0; i < 10 && !closing; i++) Thread.Sleep(100);
        }
    }

    private unsafe void Capture(MMDeviceEnumerator all)
    {
        using var device = Choose(all); using var client = device.AudioClient;
        // Windows converts to our format, whatever the device uses.
        var format = WaveFormat.CreateIeeeFloatWaveFormat(Rate, Channels);
        var flags = (AudioClientStreamFlags)0x88000000 /* AUTOCONVERTPCM | SRC_DEFAULT_QUALITY */ | (loopback ? AudioClientStreamFlags.Loopback : AudioClientStreamFlags.None);
        client.Initialize(AudioClientShareMode.Shared, flags, 2_000_000, 0, format, Guid.Empty);
        var reader = client.AudioCaptureClient; var buffer = new float[Rate * Channels]; long check = Environment.TickCount64;
        client.Start(); Problem = null; string id = device.ID;
        AppLog.Write($"{(loopback ? "System sound" : "Microphone")}: '{device.FriendlyName}'"); opened.Set();
        try
        {
            while (!closing)
            {
                Thread.Sleep(5);
                while (reader.GetNextPacketSize() > 0)
                {
                    var data = reader.GetBuffer(out int frames, out var state, out _, out long heard);
                    int n = frames * Channels; if (buffer.Length < n) buffer = new float[n];
                    if (state.HasFlag(AudioClientBufferFlags.Silent)) buffer.AsSpan(0, n).Clear(); else new ReadOnlySpan<float>((void*)data, n).CopyTo(buffer);
                    reader.ReleaseBuffer(frames);
                    double start = state.HasFlag(AudioClientBufferFlags.TimestampError) || heard == 0 ? clock.Seconds - frames / (double)Rate : clock.SecondsAt(heard);
                    if (clock.Running) { Timeline.Write(buffer.AsSpan(0, n), (long)((start + Offset) * Rate) + frames); Interlocked.Add(ref received, frames); }
                }
                if (Environment.TickCount64 - check > 1000 && (loopback || deviceId == null))
                {
                    check = Environment.TickCount64;
                    using var now = Choose(all);
                    if (now.ID != id) { AppLog.Write("Default sound device changed."); return; }
                }
            }
        }
        finally { try { client.Stop(); } catch { } reader.Dispose(); }
    }

    public void Dispose() { closing = true; if (!thread.Join(2000)) AppLog.Write("Audio driver did not stop in time; continuing without waiting."); }
}

/// <summary>16-bit WAV that is valid on disk at any moment: the header is refreshed every second.</summary>
sealed class WavWriter : IDisposable
{
    private readonly FileStream file; private readonly int rate, channels; private long bytes, patched; private byte[] buffer = [];
    public WavWriter(string path, int rate, int channels)
    {
        (this.rate, this.channels) = (rate, channels);
        file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16); Header();
    }
    private void Header()
    {
        file.Position = 0; using var w = new BinaryWriter(file, System.Text.Encoding.ASCII, true);
        uint size = (uint)Math.Min(bytes, uint.MaxValue - 100);
        w.Write("RIFF"u8); w.Write(size + 36); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate);
        w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16); w.Write("data"u8); w.Write(size);
        w.Flush(); file.Position = 44 + bytes; patched = bytes;
    }
    public void Write(ReadOnlySpan<float> samples)
    {
        if (buffer.Length < samples.Length * 2) buffer = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        { short v = (short)Math.Clamp(MathF.Round(samples[i] * 32767), short.MinValue, short.MaxValue); buffer[2 * i] = (byte)v; buffer[2 * i + 1] = (byte)(v >> 8); }
        file.Write(buffer, 0, samples.Length * 2); bytes += samples.Length * 2;
        if (bytes - patched > rate * channels * 2) { Header(); file.Flush(); }
    }
    public void Dispose() { try { Header(); } finally { file.Dispose(); } }
}

/// <summary>Random access to a 16-bit 48 kHz WAV track.</summary>
sealed class WavTrack : IDisposable
{
    private readonly FileStream file; private readonly long start; private byte[] buffer = [];
    public int Channels { get; } public long Frames { get; } public double Seconds => Frames / (double)AudioInput.Rate;
    public WavTrack(string path)
    {
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var r = new BinaryReader(file, System.Text.Encoding.ASCII, true);
        if (file.Length < 44 || !r.ReadBytes(4).AsSpan().SequenceEqual("RIFF"u8)) throw new InvalidDataException(path);
        file.Position = 12; Channels = 1; start = 44; long size = file.Length - 44;
        while (file.Position + 8 <= file.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(r.ReadBytes(4)); uint length = r.ReadUInt32(); long at = file.Position;
            if (id == "fmt ") { r.ReadInt16(); Channels = r.ReadInt16(); if (r.ReadInt32() != AudioInput.Rate) throw new InvalidDataException("rate"); }
            if (id == "data") { start = at; size = file.Length - at; break; }   // trust the file length: the header may be old after a crash
            file.Position = at + length + (length & 1);
        }
        Frames = size / (2 * Channels);
    }
    /// <summary>Read frames at a position; outside the track is silence.</summary>
    public void Read(long position, Span<float> output)
    {
        int count = output.Length / Channels; output.Clear();
        long from = Math.Max(0, position), to = Math.Min(Frames, position + count);
        if (to <= from) return;
        int bytes = (int)(to - from) * 2 * Channels; if (buffer.Length < bytes) buffer = new byte[bytes];
        file.Position = start + from * 2 * Channels; int got = file.ReadAtLeast(buffer.AsSpan(0, bytes), bytes, false);
        int o = (int)(from - position) * Channels;
        for (int i = 0; i + 1 < got; i += 2) output[o + i / 2] = (short)(buffer[i] | buffer[i + 1] << 8) / 32768f;
    }
    public void Dispose() => file.Dispose();
}
