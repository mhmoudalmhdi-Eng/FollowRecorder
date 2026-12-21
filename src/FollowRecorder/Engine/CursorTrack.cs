using System.Runtime.InteropServices;

namespace FollowRecorder.Engine;

/// <summary>
/// Samples the mouse about every 2 ms on its own thread, each sample stamped with the
/// recording clock, so a video frame can ask where the mouse was at exactly its own
/// presentation time (index / fps). The capture loop wakes up a little late and by a
/// varying amount; reading the mouse there made the cursor, and the camera that follows
/// it, move unevenly (8 ms of jitter at 180 px/s is about 1.4 px of uneven step).
/// </summary>
sealed class CursorTrack : IDisposable
{
    private const int Capacity = 2048; // ~4 s at 2 ms; frames only ever look back a few ms
    private readonly RecordingClock clock;
    private readonly double[] times = new double[Capacity], xs = new double[Capacity], ys = new double[Capacity];
    private readonly object gate = new();
    private int count; // samples written so far (ring buffer)
    private volatile bool stop;
    private readonly Thread thread;

    public CursorTrack(RecordingClock clock)
    {
        this.clock = clock;
        Add(); // there is always a first sample
        thread = new Thread(Loop) { IsBackground = true, Name = "FollowRecorder.CursorTrack", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out System.Drawing.Point lpPoint);

    private void Add()
    {
        // Use lightweight GetCursorPos instead of GetCursorInfo at 500 Hz (3.4.0).
        if (!GetCursorPos(out var p)) return;
        double t = clock.Seconds;
        lock (gate)
        {
            int i = count % Capacity;
            // A paused clock repeats the same time; keep the newest position for it.
            if (count > 0)
            {
                int last = (count - 1) % Capacity;
                if (t <= times[last]) { xs[last] = p.X; ys[last] = p.Y; return; }
            }
            times[i] = t; xs[i] = p.X; ys[i] = p.Y; count++;
        }
    }

    private void Loop()
    {
        while (!stop)
        {
            try { Add(); } catch { }
            Thread.Sleep(2);
        }
    }

    /// <summary>Mouse position in screen pixels at recording time <paramref name="t"/>, interpolated between samples.</summary>
    public (double X, double Y) At(double t)
    {
        lock (gate)
        {
            int n = Math.Min(count, Capacity);
            if (n == 0) return (0, 0);
            int newest = (count - 1) % Capacity;
            if (t >= times[newest]) return (xs[newest], ys[newest]);
            // Walk back from the newest sample to the pair around t.
            int after = newest;
            for (int k = 1; k < n; k++)
            {
                int before = ((count - 1 - k) % Capacity + Capacity) % Capacity;
                if (times[before] <= t)
                {
                    double span = times[after] - times[before];
                    double f = span <= 0 ? 1 : Math.Clamp((t - times[before]) / span, 0, 1);
                    return (xs[before] + (xs[after] - xs[before]) * f, ys[before] + (ys[after] - ys[before]) * f);
                }
                after = before;
            }
            int oldest = ((count - n) % Capacity + Capacity) % Capacity;
            return (xs[oldest], ys[oldest]);
        }
    }

    public void Dispose()
    {
        stop = true;
        if (thread.IsAlive) thread.Join(500);
    }
}
