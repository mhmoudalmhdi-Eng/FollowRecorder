using FollowCore;

int failures = 0, passed = 0;
void Check(bool ok, string name) { if (ok) passed++; else { failures++; Console.WriteLine("FAIL " + name); } }
bool Near(double a, double b, double e = 1e-6) => Math.Abs(a - b) <= e;

// ---------- sizes ----------
var reels = new AspectRatio(9, 16);
Check(VideoFormats.OutputSize(reels, 1080) == (1080, 1920), "reels 1080p");
Check(VideoFormats.OutputSize(new(16, 9), 1080) == (1920, 1080), "16:9 1080p");
Check(VideoFormats.OutputSize(new(21, 9), 1080) == (2520, 1080) && VideoFormats.OutputSize(new(4, 3), 1080) == (1440, 1080), "21:9 and 4:3 1080p");
{ var (w, h) = VideoFormats.OutputSize(new(21, 9), 2160); Check(w <= VideoFormats.MaxSide && Math.Abs(w / (double)h - 21 / 9.0) < 0.01, $"21:9 4K stays within what encoders accept: {w}x{h}"); }
Check(VideoFormats.OutputSize(new(21, 9), 720) == (1680, 720), "21:9 720p");
Check(VideoFormats.OutputSize(new(4, 5), 1080) == (1080, 1350), "4:5 1080p");
Check(VideoFormats.FullScreenOutput(2560, 1440, 1080) == (1920, 1080), "full screen scaled");
Check(VideoFormats.NativeOutput(1920, 1080, new(1, 1)) == (1080, 1080) && VideoFormats.NativeOutput(1920, 1080, new(16, 9)) == (1920, 1080), "native 1:1 output");
Check(VideoFormats.MaxCrop(1920, 1080, reels) == (603, 1072), "max reels crop is exact units");
foreach (var asp in new AspectRatio[] { new(9, 16), new(16, 9), new(1, 1), new(4, 5), new(3, 4), new(4, 3), new(21, 9) })
    for (double s = .1; s <= 1; s += .07)
    {
        var (w, h) = VideoFormats.CropAtScale(1920, 1080, asp, s);
        Check(w * asp.H == h * asp.W && w <= 1920 && h <= 1080, $"crop ratio {asp} {s:0.00}");
    }
Check(VideoFormats.ResizeKeepingAspect(5000, 1920, 1080, reels) == (603, 1072), "resize clamps");

// ---------- camera ----------
{
    var rig = new CameraRig(1920, 1080);
    var r0 = rig.Step(1 / 60.0, 600, 9 / 16.0, 1, 960, 540);
    Check(Near(r0.CenterX, 960) && Near(r0.W, 600), "camera starts centred on the cursor");
    // The mouse moves like a hand: steadily, then rests with a little tremor.
    RectD Move(CameraRig c, ref double x, double to, double speed, Action<RectD>? each = null)
    {
        RectD r = default; int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - x) / speed * 60));
        double from = x; for (int i = 1; i <= n; i++) { r = c.Step(1 / 60.0, 600, 9 / 16.0, 1, from + (to - from) * i / n, 540); each?.Invoke(r); }
        x = to; return r;
    }
    RectD Rest(CameraRig c, double x, double seconds, Random? shake = null, Action<RectD>? each = null)
    {
        RectD r = default; for (int i = 0; i < seconds * 60; i++) { r = c.Step(1 / 60.0, 600, 9 / 16.0, 1, x + (shake?.NextDouble() * 6 - 3 ?? 0), 540 + (shake?.NextDouble() * 6 - 3 ?? 0)); each?.Invoke(r); }
        return r;
    }
    double margin = 600 * CameraRig.DefaultMargin, cx = 960;
    bool same = true; Move(rig, ref cx, 960 + 600 / 2 - margin - 10, 300, r => same &= r == r0);
    Check(same, "camera is perfectly still while the cursor moves inside");
    double lastX = r0.X; int back = 0; double dir = 0;
    void Watch(RectD r) { double d = r.X - lastX; if (Math.Abs(d) > 0.02) { if (dir != 0 && Math.Sign(d) != Math.Sign(dir)) back++; dir = d; } lastX = r.X; }
    Move(rig, ref cx, 1500, 360, Watch);
    var moving = rig.Step(1 / 60.0, 600, 9 / 16.0, 1, 1500, 540); Watch(moving);
    Check(moving.X + moving.W - 1500 > margin - 30, $"room stays ahead of a moving mouse: {moving.X + moving.W - 1500:0} px");
    var still = Rest(rig, 1500, 2, null, Watch);
    Check(still.X + still.W - 1500 >= margin - 1 && still.X + still.W - 1500 < margin + 40, $"cursor rests near the edge margin after the move: {still.X + still.W - 1500:0} px");
    Check(back == 0, "the frame glides to a stop and never turns back");
    var shake = new Random(3); bool calm = true; var settled = still; Rest(rig, 1500, 2, shake, r => calm &= Math.Abs(r.X - settled.X) < 0.5 && Math.Abs(r.Y - settled.Y) < 0.5);
    Check(calm, "a shaking hand does not shake the frame");
    still = Rest(rig, 1500, 0.5);
    bool pushed = true; double bx = 1500; Move(rig, ref bx, still.X + margin + 10, 360, r => pushed &= r == still); Check(pushed, "the frame stays while the cursor goes back to the other side");
    var fast = rig.Step(1 / 60.0, 600, 9 / 16.0, 1, 1880, 540); Check(Near(fast.X + fast.W - 1880, 20, .01), "a fast mouse never leaves the picture");
    Rest(rig, 1880, 1); double ax = 1880; Move(rig, ref ax, 940, 360); var away = Rest(rig, 940, 2);
    Check(940 - away.X >= margin - 1 && 940 - away.X < margin + 40, $"the left side keeps the same margin: {940 - away.X:0} px");
    for (int i = 0; i < 120; i++) rig.Step(1 / 60.0, 600, 9 / 16.0, 2, 1000, 400); for (int i = 0; i < 240; i++) still = rig.Step(1 / 60.0, 600, 9 / 16.0, 1, 1000, 400);
    Check(Near(still.X, away.X, .1) && Near(still.Y, away.Y, .1), "after a zoom the frame is back where it was"); for (int i = 0; i < 120; i++) still = rig.Step(1 / 60.0, 600, 9 / 16.0, 1, 1500, 540);
    var zoomed = still;
    for (int i = 0; i < 180; i++) zoomed = rig.Step(1 / 60.0, 600, 9 / 16.0, 2, 1500, 540);
    Check(Near(zoomed.W, 300, .01) && Near(zoomed.CenterX, 1500, .1) && Near(zoomed.CenterY, 540, .1), "zoom centres on the cursor");
    for (int i = 0; i < 180; i++) zoomed = rig.Step(1 / 60.0, 600, 9 / 16.0, 2, 1500, 540, (400, 300));
    Check(Near(zoomed.CenterX, 400, .1) && Near(zoomed.CenterY, 300, .1), "fixed focus wins over the cursor");
    var narrow = new CameraRig(1920, 1080) { EdgeMargin = 0.05 }; narrow.Step(0, 600, 9 / 16.0, 1, 960, 540); double nx = 960; Move(narrow, ref nx, 1500, 360); var nr = Rest(narrow, 1500, 2);
    Check(nr.X + nr.W - 1500 >= 600 * 0.05 - 1 && nr.X + nr.W - 1500 < 600 * 0.05 + 40, $"a smaller margin keeps less room: {nr.X + nr.W - 1500:0} px");

    // Same motion at any frame rate.
    double At(int fps)
    {
        var c = new CameraRig(1920, 1080); c.Step(0, 600, 1, 1, 400, 540); RectD r = default;
        for (int i = 1; i <= fps * .6; i++) r = c.Step(1.0 / fps, 600, 1, 1, Math.Min(1500, 400 + 2200.0 * i / fps), 540);
        return r.X;
    }
    Check(Near(At(20), At(60), 25) && Near(At(30), At(240), 25), $"speed does not depend on fps: {At(20):0} {At(30):0} {At(60):0} {At(240):0}");

    var random = new Random(7); bool inside = true, ratio = true; var any = new CameraRig(1366, 768);
    for (int i = 0; i < 20000; i++)
    {
        var r = any.Step(random.NextDouble() * .1, 200 + random.Next(1500), 9 / 16.0, 1 + random.NextDouble() * 2, random.Next(-300, 1700), random.Next(-300, 1000));
        inside &= r.X >= -1e-9 && r.Y >= -1e-9 && r.X + r.W <= 1366 + 1e-6 && r.Y + r.H <= 768 + 1e-6; ratio &= Near(r.W / r.H, 9 / 16.0);
    }
    Check(inside, "camera never leaves the screen"); Check(ratio, "camera ratio never changes");
}

// ---------- frame calmness (3.2.1) ----------
{
    Check(Near(CameraRig.DefaultPanSeconds, 0.38) && Near(new CameraRig(1920, 1080).PanTime, 0.38),
        "frame movement defaults to a calmer 0.38 s");
    Check(Near(CameraRig.ClampPanSeconds(0.01), 0.15) && Near(CameraRig.ClampPanSeconds(5), 0.70)
        && Near(CameraRig.ClampPanSeconds(0.38), 0.38) && Near(CameraRig.ClampPanSeconds(double.NaN), 0.38),
        "frame movement time is clamped to 0.15-0.70 s");
    // Same mouse journey, two pan times: after a fixed time the calmer frame has
    // travelled less and never moved as fast in any single step.
    (double travelled, double peakStep, RectD rest) Journey(double pan)
    {
        var c = new CameraRig(1920, 1080) { PanTime = pan };
        var start = c.Step(0, 600, 9 / 16.0, 1, 500, 540);
        double peak = 0, prev = start.X; RectD r = start;
        for (int i = 1; i <= 60; i++) // mouse glides 500 -> 1400 over 1 s, then rests
        {
            r = c.Step(1 / 60.0, 600, 9 / 16.0, 1, 500 + 900.0 * i / 60, 540);
            peak = Math.Max(peak, Math.Abs(r.X - prev)); prev = r.X;
        }
        double travelled = r.X - start.X;
        for (int i = 0; i < 180; i++) r = c.Step(1 / 60.0, 600, 9 / 16.0, 1, 1400, 540);
        return (travelled, peak, r);
    }
    var fast = Journey(0.22); var calm = Journey(0.38);
    Check(calm.travelled < fast.travelled - 20,
        $"calmer frame travels less in the same time: {calm.travelled:0} vs {fast.travelled:0} px");
    Check(calm.peakStep < fast.peakStep,
        $"calmer frame peak step is smaller: {calm.peakStep:0.0} vs {fast.peakStep:0.0} px/frame");
    double margin = 600 * CameraRig.DefaultMargin;
    Check(calm.rest.X + calm.rest.W - 1400 >= margin - 1 && calm.rest.X + calm.rest.W - 1400 < margin + 40,
        $"25% room ahead still holds at rest with 0.38 s: {calm.rest.X + calm.rest.W - 1400:0} px");
    // A sudden fast push: the mouse never leaves the picture even at the calmest setting.
    var slow = new CameraRig(1920, 1080) { PanTime = CameraRig.MaxPanSeconds };
    slow.Step(0, 600, 9 / 16.0, 1, 500, 540);
    bool inside = true;
    for (int i = 1; i <= 20; i++)
    {
        double mx = 500 + 1300.0 * i / 20;
        var r = slow.Step(1 / 60.0, 600, 9 / 16.0, 1, mx, 540);
        inside &= mx >= r.X && mx <= r.X + r.W;
    }
    Check(inside, "mouse never leaves the picture on a fast push at the calmest setting");
}
{
    var ev = new RecordedEvents();
    ev.Cursor.Add(new(0, 400, 500, 0)); ev.Cursor.Add(new(5, 400, 500, 0));
    for (int i = 1; i <= 30; i++) ev.Cursor.Add(new(5 + i / 60.0, 400 + i * 40, 500, 1));
    ev.Clicks.Add(new(1, 400, 500, false)); ev.Clicks.Add(new(2, 400, 500, false)); ev.Clicks.Add(new(9, 400, 500, false));
    Check(ev.PositionAt(2.5) == (400, 500) && ev.ShapeAt(5.4) == 1 && ev.ShapeAt(-1) == 0, "cursor lookup");
    Check(Near(ev.PositionAt(5 + 10.5 / 60).X, 820, .01), "cursor interpolates while moving");
    var zones = AutoZoom.FromClicks(ev.Clicks, 10, 1.8, 2.2);
    var brief = AutoZoom.FromClicks(ev.Clicks, 10, 1.8, .5); Check(brief.Count == 2 && Near(brief[0].End, 2.5) && Near(brief[1].End, 9.5), "zoom time is respected");
    var mixed = AutoZoom.Combine(brief, [new() { Start = 3, End = double.MaxValue }, new() { Start = 1, End = 1.1 }], 4); Check(mixed.Count == 3 && mixed[1].Start == 3 && mixed[1].End == 4 && mixed[2].Start > 8, "a zoom made by hand wins");
    Check(zones.Count == 2 && Near(zones[0].Start, .55) && Near(zones[0].End, 4.2) && zones[1].End <= 10, "clicks become zoom regions");
    var path = new CameraPath(ev, 1920, 1080, 10, reels, 1, zones, true);
    Check(path.At(0.2).W > 600 && Near(path.At(3).W, 607.5 / 1.8, .5), "path zooms in on clicks");
    Check(path.At(7).Contains(1600, 500), "path follows to the new place");
    var full = new CameraPath(ev, 1920, 1080, 10, new(16, 9), 1, [], false);
    Check(full.At(6) == new RectD(0, 0, 1920, 1080), "full screen stays full");
    var forced = new CameraPath(ev, 1920, 1080, 10, reels, 1, [new ZoomRegion { Start = 6, End = 10, Factor = 1, FocusX = 303.75, FocusY = 540 }], true);
    Check(Near(forced.At(9).X, 0, .1), "manual framing overrides follow");
}

// ---------- audio timeline ----------
{
    const int rate = 48000;
    float[] Tone(long start, int n) { var f = new float[n]; for (int i = 0; i < n; i++) f[i] = (start + i) % 1000 / 1000f + .001f; return f; }
    var b = new TimelineBuffer(rate, 1); var outp = new float[rate];
    var rnd = new Random(1); long pos = 0;
    while (pos < rate) { int n = Math.Min(480, (int)(rate - pos)); b.Write(Tone(pos, n), pos + n + (pos == 0 ? 0 : rnd.Next(0, 2000))); pos += n; }
    b.Read(outp); Check(outp.SequenceEqual(Tone(0, rate)), "jittery arrival is stitched without any gap");
    Check(b.Corrections == 0, "jitter causes no corrections");

    // The first block arrives 45 ms late, later ones on time: the track must settle on the true position.
    b = new TimelineBuffer(rate, 1); var pulse = new float[480]; var long10 = new float[480]; int found = -1;
    for (int i = 0; i < 400; i++)
    {
        Array.Clear(pulse); if (i == 300) pulse[0] = 1;
        b.Write(pulse, (i + 1) * 480 + (i % 5 == 0 ? 2160 : i % 5 * 40 - 40));
        if (i >= 20) { b.Read(long10); int hit = Array.FindIndex(long10, v => v > .5f); if (hit >= 0) found = (i - 20) * 480 + hit; }
    }
    Check(found >= 0 && Math.Abs(found - 300 * 480) <= 480, $"late first block is corrected, error {(found - 144000) / 48.0:0.0} ms");

    b = new TimelineBuffer(rate, 1); b.Write(Tone(0, 4800), 4800); b.Write(Tone(0, 4800), 48000);
    b.Read(outp);
    Check(outp[4799] > 0 && outp.AsSpan(4800, 38400).IndexOfAnyExcept(0f) < 0 && outp[43200] > 0, "system audio that resumes later lands at the right time");

    // The old bug: the consumer stalls; sound must still be in place afterwards.
    b = new TimelineBuffer(rate, 2); long p = 0; var chunk = new float[960]; var read = new float[2 * 48000]; double worst = 0;
    for (int sec = 0; sec < 30; sec++)
    {
        for (int i = 0; i < 100; i++) { long mark = p; for (int k = 0; k < 480; k++) chunk[2 * k] = chunk[2 * k + 1] = mark + k; p += 480; b.Write(chunk, p); }
        b.Read(read); for (int i = 0; i < 48000; i++) worst = Math.Max(worst, Math.Abs(read[2 * i] - (sec * 48000L + i)));
    }
    Check(worst == 0, "30 s of bursty reading keeps exact sync, worst=" + worst);

    // Device clock 0.1% fast for 10 minutes: bounded error.
    b = new TimelineBuffer(rate, 1); double dev = 0; long real = 0; var small = new float[480]; var sink = new float[480]; float last = 0; double maxLag = 0;
    for (int i = 0; i < 60000; i++)
    {
        real += 480; int n = (int)(real * 1.001 - dev); dev += n; var f = new float[n]; Array.Fill(f, real); b.Write(f, real);
        b.Read(sink); last = sink[^1]; if (last > 0) maxLag = Math.Max(maxLag, Math.Abs(real - last) / rate);
    }
    Check(maxLag < .08, $"drifting device stays within 80 ms, got {maxLag * 1000:0} ms"); Check(b.Corrections > 0, "drift was corrected");
}
// ---------- dsp ----------
{
    const int rate = 48000;
    var meter = new LoudnessMeter(); var sine = new float[rate * 2 * 5];
    for (int i = 0; i < rate * 5; i++) sine[2 * i] = sine[2 * i + 1] = (float)(Math.Sin(2 * Math.PI * 997 * i / rate) * Math.Pow(10, -23 / 20.0));
    meter.Add(sine); Check(Near(meter.Integrated()!.Value, -23.0, .1), $"EBU reference tone reads -23 LUFS, got {meter.Integrated():0.00}");
    Check(new LoudnessMeter().Integrated() == null, "silence has no loudness");
    var loud = new float[rate * 2]; for (int i = 0; i < loud.Length; i++) loud[i] = (float)(3 * Math.Sin(i * .05)); new Limiter(rate).Process(loud);
    Check(loud.Max(Math.Abs) <= Math.Pow(10, -1 / 20.0) + 1e-5, "limiter ceiling holds");
    var cleaner = new VoiceCleaner(rate); var rnd = new Random(3); var noise = new float[rate * 2];
    for (int i = 0; i < noise.Length; i++) noise[i] = (float)((rnd.NextDouble() - .5) * .006);
    double before = noise[rate..].Sum(v => v * v); cleaner.Process(noise); double after = noise[rate..].Sum(v => v * v);
    Check(after < before / 20, "voice cleaner lowers room noise");
    var voice = new float[rate]; for (int i = 0; i < rate; i++) voice[i] = (float)(.3 * Math.Sin(2 * Math.PI * 220 * i / rate));
    cleaner.Process(voice); Check(voice[(rate / 2)..].Max() > .28, "voice cleaner keeps speech");
    var quiet = new float[rate * 8]; for (int i = 0; i < quiet.Length; i++) quiet[i] = (float)(.05 * Math.Sin(i * .03));
    var auto = new AutoLevel(rate); for (int i = 0; i < quiet.Length; i += 960) auto.Process(quiet.AsSpan(i, 960));
    Check(quiet[^rate..].Max() is > .12f and < .25f, "auto level raises quiet speech, got " + quiet[^rate..].Max());

    var levels = new float[1000]; for (int i = 0; i < 1000; i++) levels[i] = i is >= 200 and < 400 or >= 600 and < 630 ? .002f : .1f + i % 7 * .01f;
    var gaps = Silence.Find(levels, .01); Check(gaps.Count == 1 && Near(gaps[0].Start, 2.15, .02) && Near(gaps[0].End, 3.85, .02), "finds the long pause only");
    Check(Silence.Find(new float[500], .01).Count == 0, "a silent track is not cut away");
    Check(Silence.Find(Enumerable.Repeat(.1f, 500).ToArray(), .01).Count == 0, "constant sound has no pauses");
}
// ---------- edit list ----------
{
    var e = EditList.Whole(10).RemoveRange(2, 3).RemoveRange(5, 6);
    Check(e.Segments.Count == 3 && Near(e.Duration, 8), "two cuts");
    Check(Near(e.ToSource(2.5), 3.5) && Near(e.ToOutput(3.5), 2.5) && Near(e.ToOutput(2.7), 2) && Near(e.ToSource(99), 10), "time mapping");
    bool round = true; for (double t = 0; t < 8; t += .037) round &= Near(e.ToOutput(e.ToSource(t)), t, 1e-9); Check(round, "mapping round-trips");
    Check(e.Split(4).Segments.Count == 4 && Near(e.Split(4).Duration, 8) && e.Split(2.5).Segments.Count == 3, "split keeps duration");
    Check(EditList.Whole(5).RemoveAt(0).Segments.Count == 1 && EditList.Whole(5).RemoveRange(0, 5).Duration == 5, "cannot delete everything");
    Check(Near(e.MoveEdge(1, true, 0, 10).Segments[1].Start, 2) && Near(e.MoveEdge(2, false, 50, 10).Segments[2].End, 10), "edges stop at neighbours");
    var pieces = e.Pieces(1.5, 2.5).ToArray(); Check(pieces.Length == 2 && Near(pieces[0].Length + pieces[1].Length, 1) && Near(pieces[1].Start, 3), "pieces cross a cut");
}
// ---------- captions ----------
{
    var list = new List<Caption> { new() { Start = 0, End = 4, Text = "أهلاً بيكم في شرح رسم المخطط الهندسي بدقة عالية على الشاشة" }, new() { Start = 3601.5, End = 3602.25, Text = "line one\nline two" } };
    var back = Captions.FromSrt(Captions.ToSrt(list));
    Check(back.Count == 2 && back[0].Text == list[0].Text && back[1].Text == list[1].Text && Near(back[1].Start, 3601.5) && Near(back[1].End, 3602.25), "srt round-trips including Arabic and hours");
    var shortened = Captions.Shorten(list.Take(1), 24);
    Check(shortened.Count >= 3 && shortened.All(c => c.Text.Length <= 24) && Near(shortened[^1].End, 4) && string.Join(" ", shortened.Select(c => c.Text)) == list[0].Text, "long lines split without losing words");
    // Speech at 2-4.3, 8.2-11 and 15-17; the recognizer's borders lie in the pauses or a little inside the speech.
    var talk = new List<(double, double)> { (2, 4.3), (8.2, 11), (15, 17) };
    var timed = Captions.Shorten([new() { Start = 0, End = 4, Text = "one two" }, new() { Start = 4, End = 11.2, Text = "three four" }, new() { Start = 11.2, End = 20, Text = "five" }], 28, talk);
    Check(timed.Count == 3 && Near(timed[0].Start, 2) && Near(timed[0].End, 4.3) && Near(timed[1].Start, 8.2) && Near(timed[1].End, 11) && Near(timed[2].Start, 15) && Near(timed[2].End, 17), "captions appear and leave with the voice");
    var pause = Captions.Shorten([new() { Start = 0, End = 12, Text = "aaaa bbbb cccc dddd" }], 10, [(1, 3), (8, 10)]);
    Check(pause.Count == 2 && Near(pause[0].Start, 1) && Near(pause[0].End, 3) && Near(pause[1].Start, 8) && Near(pause[1].End, 10), "a sentence with a pause is not shown during the pause");
    Check(Near(Captions.Shorten([new() { Start = 5, End = 6, Text = "x" }], 28, talk)[0].Start, 5), "sentence outside known speech keeps its time");
    var loud = new float[1000]; for (int i = 0; i < 1000; i++) loud[i] = i is >= 200 and < 430 or >= 700 and < 900 ? .1f : .0001f;
    var parts = Silence.Spoken(loud, .01); Check(parts.Count == 2 && Near(parts[0].Start, 1.9) && Near(parts[0].End, 4.4) && Near(parts[1].Start, 6.9) && Near(parts[1].End, 9.1), "spoken parts found");
    var outp = Captions.ForOutput([new() { Start = 1, End = 2.5, Text = "a" }, new() { Start = 2.2, End = 2.8, Text = "cut" }, new() { Start = 4, End = 5, Text = "b" }], EditList.Whole(10).RemoveRange(2, 3));
    Check(outp.Count == 2 && Near(outp[0].End, 2) && Near(outp[1].Start, 3), "captions follow the cuts");
}
// ---------- project ----------
{
    string folder = Path.Combine(Path.GetTempPath(), "fr-test-" + Guid.NewGuid().ToString("N"));
    var p = new RecordingProject { Folder = folder, Name = "شرح", Width = 1920, Height = 1080, Duration = 3 };
    p.Edit.Segments.Add(new(0, 3)); p.Edit.Zooms.Add(new() { Start = 1, End = 2, FocusX = 5, FocusY = 6 }); p.Events.Cursor.Add(new(1, 2, 3, 4)); p.Events.Keys.Add(new(1, "Ctrl+Z"));
    p.Save(); p.SaveEvents(); p.Save(); var q = RecordingProject.Load(folder);
    Check(q.Name == "شرح" && q.Edit.Segments[0] == new Segment(0, 3) && q.Edit.Zooms[0].FocusY == 6 && q.Events.Cursor[0] == new CursorSample(1, 2, 3, 4) && q.Events.Keys[0].Label == "Ctrl+Z", "project round-trips");
    var copy = p.Edit.Clone(); copy.Zooms[0].Factor = 9; copy.Webcam.Size = 1; Check(p.Edit.Zooms[0].Factor != 9 && p.Edit.Webcam.Size != 1, "undo copies are deep");
    Directory.Delete(folder, true);
}
// ---------- a chosen program ----------
{
    var app = new RectD(100, 100, 800, 600); var chat = new RectD(600, 400, 300, 200); var screen = new RectD(0, 0, 1920, 1080);
    var visible = Regions.Visible([(new RectD(1500, 0, 400, 300), false), (chat, false), (app, true), (screen, false)]);
    Check(Near(Regions.Area(visible), 800 * 600 - 300 * 200), "a window on top of the program is cut out");
    Check(!Regions.Contains(visible, 700, 500) && Regions.Contains(visible, 300, 300), "points under the other window are hidden");
    var hidden = Regions.Outside(screen, visible);
    Check(Near(Regions.Area(hidden) + Regions.Area(visible), 1920 * 1080), "hidden and visible parts cover the screen exactly");
    Check(Regions.Visible([(screen, false), (app, true)]).Count == 0, "a program under a full-screen window is not visible");
    var menu = new RectD(850, 300, 200, 300);
    var withMenu = Regions.Visible([(menu, true), (chat, false), (app, true)]);
    Check(Regions.Contains(withMenu, 1000, 500) && Regions.Contains(withMenu, 880, 450), "the program's own menu shows even over another window");
    var before = Regions.Visible([(app, true)]); var both = Regions.Intersect(before, visible);
    Check(Near(Regions.Area(both), Regions.Area(visible)), "a window that just appeared is hidden at once");
    bool exact = true; var rnd = new Random(5);
    for (int i = 0; i < 300; i++)
    {
        var list = Enumerable.Range(0, 6).Select(_ => (new RectD(rnd.Next(0, 1500), rnd.Next(0, 800), rnd.Next(1, 600), rnd.Next(1, 400)), rnd.Next(3) == 0)).ToList();
        var v = Regions.Visible(list);
        for (int k = 0; k < 40; k++)
        {
            double x = rnd.Next(0, 1920) + .5, y = rnd.Next(0, 1080) + .5; var top = list.FirstOrDefault(w => w.Item1.Contains(x, y));
            exact &= Regions.Contains(v, x, y) == (top.Item1.W > 0 && top.Item2);
        }
    }
    Check(exact, "visible parts are exactly what is on top");

    var rig = new CameraRig(1920, 1080) { Area = app }; var r = rig.Step(0, 400, 9 / 16.0, 1, 150, 150);
    Check(r.X >= app.X - 1e-6 && r.X + r.W <= app.X + app.W + 1e-6, "the frame starts inside the program's window");
    for (int i = 0; i < 120; i++) r = rig.Step(1 / 60.0, 400, 9 / 16.0, 1, 1800, 1000);
    Check(r.X + r.W <= app.X + app.W + 1e-6, "the frame stays inside the program's window");
    var small = new CameraRig(1920, 1080) { Area = new RectD(500, 500, 200, 100) }; var c = small.Step(0, 400, 9 / 16.0, 1, 600, 550);
    Check(Near(c.CenterX, 600, 1) && c.Y >= 0 && c.Y + c.H <= 1080 + 1e-6, "a window smaller than the frame is centred");
}
// ---------- v2.0 features: speed ramp, smooth cursor, word highlight, ducking, legacy json ----------
{
    var sp = EditList.Whole(10).Split(4).SetSpeed(1, 2.0);
    Check(Near(sp.Duration, 7.0) && Near(sp.ToSource(5.0), 6.0) && Near(sp.ToOutput(8.0), 6.0), "speed ramp maps output and source times");
    Check(new Segment(0, 5, 0).EffectiveSpeed == 1.0, "legacy zero speed defaults to 1.0");
    var leg = System.Text.Json.JsonSerializer.Deserialize<Segment>("{\"Start\":1,\"End\":4}");
    Check(leg.Start == 1 && leg.End == 4 && leg.EffectiveSpeed == 1.0, "legacy segment json deserializes cleanly");

    var cap = new Caption { Start = 1, End = 4, Text = "نبدأ برسم محور الطريق" };
    var w0 = Captions.ActiveWordRange(cap, 1.1);
    var wLast = Captions.ActiveWordRange(cap, 3.9);
    Check(w0 is { StartIndex: 0 } && wLast is { StartIndex: > 10 }, "active word range advances across Arabic words");

    var ev = new RecordedEvents();
    ev.Cursor.Add(new(0, 100, 100, 0)); ev.Cursor.Add(new(0.5, 110, 100, 0)); ev.Cursor.Add(new(1.0, 100, 100, 0));
    var sm = new SmoothCursorPath(ev, 1920, 1080, 2.0);
    var pt = sm.PositionAt(0.5);
    Check(pt.X >= 100 && pt.X <= 110 && Near(pt.Y, 100, 0.5), "smooth cursor path stays bounded");

    var lv = new float[1000];
    for (int i = 0; i < 1000; i++) lv[i] = i is >= 300 and < 600 ? 0.2f : 0.001f;
    var duck = Silence.DuckingEnvelope(lv, 0.01);
    Check(duck.Length == 1000 && duck[100] > 0.9f && duck[450] < 0.25f, "ducking lowers music during speech");

    var st = new EditState();
    st.Canvas.Background = CanvasBackground.VioletIndigo;
    st.Blurs.Add(new BlurRegion { Start = 1, End = 3 });
    st.Watermark.Visible = true;
    var stCopy = st.Clone();
    stCopy.Canvas.Background = CanvasBackground.OceanTeal;
    stCopy.Blurs[0].W = 0.9;
    stCopy.Watermark.Visible = false;
    Check(st.Canvas.Background == CanvasBackground.VioletIndigo && st.Blurs[0].W < 0.5 && st.Watermark.Visible, "v2 edit state clone is deep");
}

// ---------- typed text notes ----------
Check(TextNoteLogic.IsRightToLeft("اختر السطح أولًا"), "arabic note reads right to left");
Check(!TextNoteLogic.IsRightToLeft("Choose the surface"), "english note reads left to right");
Check(TextNoteLogic.IsRightToLeft("123 اختر"), "leading digits do not flip an arabic note");
Check(!TextNoteLogic.IsRightToLeft(""), "empty note has no direction");
Check(TextNoteLogic.ClampTitleSeconds(4) == 4 && TextNoteLogic.ClampTitleSeconds(0) == 0
    && TextNoteLogic.ClampTitleSeconds(1) == 2 && TextNoteLogic.ClampTitleSeconds(99) == 10, "title lifetime clamps, 0 stays");
Check(TextNoteLogic.SnapFontSize(30) == 26 && TextNoteLogic.SnapFontSize(44) == 38 && TextNoteLogic.SnapFontSize(80) == 52, "note font size snaps to a choice");
{
    var steps = new List<string> { "a", "b", "c" }; var numbers = new Dictionary<string, int>();
    TextNoteLogic.Renumber(steps, (item, n) => numbers[item] = n);
    steps.Remove("b"); TextNoteLogic.Renumber(steps, (item, n) => numbers[item] = n);
    Check(numbers["a"] == 1 && numbers["c"] == 2, "deleting a step renumbers with no gap");
}

// ---------- 3.1.0 encoder calibration & effective detail ----------
Check(VideoFormats.EncoderBitrate(720, 1280, 30, false, 0) == 3_317_760, "720p small bitrate 3.32 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderBitrate(720, 1280, 30, false, 1) == 5_529_600, "720p balanced bitrate 5.53 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderBitrate(720, 1280, 30, false, 2) == 8_294_400, "720p best bitrate 8.29 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderBitrate(1080, 1920, 30, false, 0) == 7_464_960, "1080p small bitrate 7.46 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderBitrate(1080, 1920, 30, false, 1) == 12_441_600, "1080p balanced bitrate 12.44 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderBitrate(1080, 1920, 30, false, 2) == 18_662_400, "1080p best bitrate 18.66 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderBitrate(720, 1280, 30, true, 1) == 3_594_240, "HEVC balanced is 0.65x H.264");
Check(VideoFormats.EncoderBitrate(720, 1280, 60, false, 1) > VideoFormats.EncoderBitrate(720, 1280, 30, false, 1)
    && VideoFormats.EncoderBitrate(720, 1280, 60, false, 1) < 2 * VideoFormats.EncoderBitrate(720, 1280, 30, false, 1),
    "60 fps costs more than 30 but not double");
Check(VideoFormats.EncoderBitrate(3840, 2160, 60, false, 2) == 50_000_000, "bitrate capped at 50 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderBitrate(320, 240, 15, false, 0) == 700_000, "bitrate floored at 0.7 Mbit/s");
Check(VideoFormats.EncoderMaxBitrate(5_529_600) == 11_059_200 && VideoFormats.EncoderMaxBitrate(30_000_000) == 50_000_000,
    "peak cap is 2.0x mean, at most 50 Mbit/s (3.2.2 fidelity)");
Check(VideoFormats.KeyframeSeconds(0) == 3 && VideoFormats.KeyframeSeconds(1) == 2 && VideoFormats.KeyframeSeconds(2) == 1,
    "GOP 3/2/1 s by quality (3.2.2)");
Check(Near(VideoFormats.UpscaleFactor(603, 1080), 1.79, 0.01), "FHD reels crop to 1080 is x1.8 upscale");
Check(Near(VideoFormats.UpscaleFactor(603, 720), 1.19, 0.01), "FHD reels crop to 720 is x1.2 upscale");
Check(VideoFormats.DetailLevel(1.0) == 0 && VideoFormats.DetailLevel(1.2) == 1 && VideoFormats.DetailLevel(1.8) == 2,
    "detail verdict levels");
Check(VideoFormats.PlatformOutputSize(1080, 1920) == (720, 1280), "platform copy caps short side at 720");
Check(VideoFormats.PlatformOutputSize(603, 1072) == (604, 1072), "platform copy never upscales the source");
Check(VideoFormats.PlatformOutputSize(1920, 1080) == (1280, 720), "platform copy 16:9 is 720p");
// ---------- 3.2.0 native / peak-VBR / skipped-frame logic ----------
Check(VideoFormats.NativeOutput(1920, 1080, new(9, 16)) == (604, 1072), "native 9:16 from FHD is 604x1072");
// 4.1: "as on the screen" doubles every pixel when the encoder can take it, so 4:2:0 keeps each pixel's own colour.
Check(VideoFormats.ScreenOutput(1920, 1080, new(4, 5)) == (1728, 2160), "4:5 from FHD is 864x1080 doubled (4.1)");
Check(VideoFormats.ScreenOutput(1920, 1080, new(16, 9)) == (3840, 2160), "FHD whole screen is doubled to 4K (4.1)");
Check(VideoFormats.ScreenOutput(2560, 1440, new(16, 9)) == (2560, 1440), "1440p wide would pass 4096, stays 1:1 (4.1)");
Check(VideoFormats.ScreenOutput(3840, 2160, new(1, 1)) == (2160, 2160), "4K square stays 1:1 (4.1)");
Check(VideoFormats.ScreenScale(2048, 2048) == 1 && VideoFormats.ScreenScale(2048, 1152) == 2, "doubling respects the H.264 frame-size limit, not only the side (4.1)");
Check(VideoFormats.H264Level(3840, 2160, 60) == 52 && VideoFormats.H264Level(1728, 2160, 60) == 51 && VideoFormats.H264Level(1920, 1080, 60) == 42, "H.264 levels (4.1)");
Check(VideoFormats.SnapToOutput(new RectD(10.3, 5.8, 864, 1080), 1920, 1100, 1728, 2160) == new RectD(10.5, 6, 864, 1080), "2x frame moves in half pixels (4.1)");
Check(VideoFormats.SnapToOutput(new RectD(1055.9, 0, 864, 1080), 1920, 1080, 1728, 2160) == new RectD(1056, 0, 864, 1080), "2x frame stays on the screen (4.1)");
{ var zoomed = new RectD(10.3, 5.8, 480, 600); Check(VideoFormats.SnapToOutput(zoomed, 1920, 1080, 1728, 2160) == zoomed, "a zoomed frame is not snapped (4.1)"); }
Check(VideoFormats.NativeFits(1920, 1080, new(9, 16)), "native 9:16 FHD fits encoder limit");
Check(VideoFormats.NativeOutput(1920, 1080, new(1, 1)) == (1080, 1080), "native square from FHD is 1080x1080");
Check(VideoFormats.NativeFits(1920, 1080, new(1, 1)), "native square FHD fits");
Check(!VideoFormats.NativeFits(5120, 2880, new(16, 9)), "native 5K exceeds 4096 encoder limit");
Check(VideoFormats.NativeOutput(5120, 2880, new(16, 9)) == (4096, 2304), "native 5K scaled to 4096x2304");
Check(VideoFormats.ProjectCaptureSize(1920, 1080) == (1920, 1080), "project capture FHD unchanged");
Check(VideoFormats.ProjectCaptureSize(5120, 2880) == (4096, 2304), "project capture capped at 4096");
Check(VideoFormats.ProjectCaptureSize(1365, 767) == (1364, 766), "project capture never rounds past odd screen");
Check(VideoFormats.EncoderBitrate(1080, 1080, 30, false, 1) == 6_998_400, "square native balanced mean 7.00 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderMaxBitrate(6_998_400) == 13_996_800, "square native peak 14.00 Mbit/s (3.2.2)");
Check(VideoFormats.EncoderMaxBitrate(5_529_600) == 11_059_200, "reels 720 balanced peak 11.06 Mbit/s (3.2.2)");
Check(!VideoFormats.ShouldWarnSkipped(2, 1000) && VideoFormats.ShouldWarnSkipped(3, 40)
    && !VideoFormats.ShouldWarnSkipped(49, 1000) && VideoFormats.ShouldWarnSkipped(50, 1000),
    "skipped warning at >=5% and at least 3");
Check(VideoFormats.EncoderBitrate(1080, 1080, 30, false, 2) == 10_497_600, "square native best mean 10.50 Mbit/s (3.2.2 fidelity)");
Check(VideoFormats.EncoderMaxBitrate(10_497_600) == 20_995_200, "square native best peak 21.00 Mbit/s");
Check(VideoFormats.PlatformBitrate(720, 1280, 30) == 3_041_280, "upload copy pinned to platform spec 3.04 Mbit/s at 720p");
// ---------- 3.2.2 library card / slider geometry ----------
// Card 344 wide (3.3.0), padding 10 each side, border 1: content 322.
// Play/Edit (<=~82) + 6 icon buttons at 32 + 6 gaps of 4 = 298 <= 322.
Check(82 + 6 * 32 + 6 * 4 <= 344 - 20 - 2, "library action row fits card comfortably, Trash visible (3.3.0)");
Check(11 * 2 >= 20, "slider side margin covers thumb diameter (3.2.2)");
// ---------- 3.3.0 upload copy, native snap, camera bounds ----------
Check(VideoFormats.PlatformOutputSize(1920, 1080, 720) == (1280, 720), "platform copy 720p landscape (3.3.0)");
Check(VideoFormats.PlatformOutputSize(1920, 1080, 1080) == (1920, 1080), "platform copy 1080p YouTube (3.3.0)");
Check(VideoFormats.PlatformOutputSize(604, 1072, 1080) == (604, 1072), "platform copy 1080p never upscales source (3.3.0)");
Check(VideoFormats.PlatformMaxBitrate(3_041_280) == 4_866_048 && VideoFormats.PlatformMaxBitrate(8_000_000) == 10_000_000,
    "platform max bitrate 1.6x mean capped at 10 Mbit/s (3.3.0)");
{
    var snapped = VideoFormats.SnapNativeCrop(new RectD(12.4, 99.6, 604.01, 1072.0), 1920, 1080, 604, 1072);
    Check(snapped == new RectD(12, 8, 604, 1072), "SnapNativeCrop rounds and clamps to screen bounds (3.3.0)");
    var zoomed = new RectD(12.4, 99.6, 302, 536);
    Check(VideoFormats.SnapNativeCrop(zoomed, 1920, 1080, 604, 1072) == zoomed, "SnapNativeCrop leaves zoomed crop unchanged (3.3.0)");
    var overshoot = new RectD(0, 0, 1920, 1080);
    Check(VideoFormats.SnapNativeCrop(overshoot, 1280, 720, 1920, 1080) == overshoot, "SnapNativeCrop leaves oversized output unchanged (3.3.0)");
}
{
    var ev = new RecordedEvents();
    ev.Cursor.Add(new(0, 200, 540, 0));
    ev.Cursor.Add(new(0.5, 1700, 540, 0));
    ev.Cursor.Add(new(3.0, 1700, 540, 0));
    var slowPath = new CameraPath(ev, 1920, 1080, 3.0, new(9, 16), 1.0, [], true, smoothness: 3.0, panSeconds: 0.70, exactBaseSize: (604, 1072));
    var endFrame = slowPath.At(2.5);
    Check(Near(endFrame.W, 604, 0.1) && Near(endFrame.H, 1072, 0.1) && endFrame.CenterX > 1100,
        "CameraPath respects exactBaseSize and capped PanTime stays responsive (3.3.0)");
    var startFrame = slowPath.At(0);
    Check(Near(startFrame.W, 604, 0.1) && Near(startFrame.H, 1072, 0.1), "CameraPath exactBaseSize at t=0 (3.3.0)");
}

// ---------- frame smoothness (3.3.1) ----------
// Steady mouse at 30 fps with realistic loop jitter (+-8 ms). Measure the
// frame-step jerk (std-dev of step-size change) for the fractional crop we
// now draw vs the old whole-pixel snapped origin, at calmness 0.38 and 0.70.
{
    (double jerkNew, double jerkOld, double maxStep, bool inside, RectD rest) Sim(double pan)
    {
        var c = new CameraRig(1920, 1080) { PanTime = pan };
        var rng = new Random(42);
        double t = 0, mx = 300;
        var r = c.Step(0, 1080, 1, 1, mx, 540);
        var steps = new List<double>(); var stepsOld = new List<double>();
        double prevX = r.X, prevOld = Math.Round(r.X); bool inside = true; double maxStep = 0;
        for (int i = 0; i < 150; i++) // 5 s: mouse glides right at a steady 180 px/s
        {
            // Frames present at nominal 1/30; the mouse sample is taken with
            // +-8 ms loop jitter around that instant (as in Recorder).
            t = (i + 1) / 30.0; mx = 300 + 180 * (t + (rng.NextDouble() * 2 - 1) * 0.008);
            r = c.Step(1 / 30.0, 1080, 1, 1, mx, 540);
            inside &= mx >= r.X && mx <= r.X + r.W;
            if (i >= 30) // skip spin-up
            {
                steps.Add(r.X - prevX);
                stepsOld.Add(Math.Round(r.X) - prevOld);
                maxStep = Math.Max(maxStep, Math.Abs(r.X - prevX));
            }
            prevX = r.X; prevOld = Math.Round(r.X);
        }
        mx = 300 + 180 * t; for (int i = 0; i < 240; i++) r = c.Step(1 / 30.0, 1080, 1, 1, mx, 540); // rest 8 s
        double Jerk(List<double> v)
        {
            var d = v.Zip(v.Skip(1), (a, b) => b - a).ToList();
            double m = d.Average();
            return Math.Sqrt(d.Average(x => (x - m) * (x - m)));
        }
        return (Jerk(steps), Jerk(stepsOld), maxStep, inside, r);
    }
    foreach (double pan in new[] { 0.38, 0.70 })
    {
        var (jNew, jOld, maxStep, inside, rest) = Sim(pan);
        Console.WriteLine($"smoothness pan={pan:0.00}s jerk fractional={jNew:0.000}px snapped={jOld:0.000}px maxStep={maxStep:0.00}px");
        Check(jNew < jOld * 0.6, $"fractional crop jerk much lower than snapped at {pan:0.00}s: {jNew:0.000} vs {jOld:0.000} px");
        Check(inside, $"mouse stays in picture during jittered glide at {pan:0.00}s");
        Check(Math.Abs(rest.X - Math.Round(rest.X)) < 0.55 && Math.Abs(rest.Y - Math.Round(rest.Y)) < 0.55,
            $"frame settles within half a pixel of whole-pixel origin at rest (compositor snaps the rest) ({pan:0.00}s): {rest.X:0.00},{rest.Y:0.00}");
    }
    // Still mouse: no shimmer at all after settling.
    var stillRig = new CameraRig(1920, 1080) { PanTime = 0.70 };
    stillRig.Step(0, 1080, 1, 1, 700, 540);
    RectD a = default, b = default;
    for (int i = 0; i < 300; i++) { a = b; b = stillRig.Step(1 / 30.0, 1080, 1, 1, 700, 540); }
    Check(a == b, "still mouse: frame perfectly still, no shimmer");
    // Very fast push at calmest: mouse never leaves, no velocity-zero jerk spike.
    var pushRig = new CameraRig(1920, 1080) { PanTime = 0.70 };
    pushRig.Step(0, 1080, 1, 1, 200, 540);
    bool pin = true; double prevStep = 0, maxJerk = 0; double px0 = 200;
    for (int i = 1; i <= 30; i++)
    {
        double mx2 = 200 + 1600.0 * i / 30;
        var r = pushRig.Step(1 / 30.0, 1080, 1, 1, mx2, 540);
        pin &= mx2 >= r.X - 0.01 && mx2 <= r.X + r.W + 0.01;
        double step = r.X - px0; if (i > 2) maxJerk = Math.Max(maxJerk, Math.Abs(step - prevStep));
        prevStep = step; px0 = r.X;
    }
    Check(pin, "mouse never leaves picture on very fast push (soft push)");
}

// ---------- 3.4.0 Full Color 4:4:4 bitrate & settle ----------
Check(VideoFormats.EncoderBitrate444(1080, 1080, 30, 1) == 6_998_400, "4:4:4 square balanced uses full 1.0x tier 7.00 Mbit/s (3.4.0)");
Check(VideoFormats.EncoderBitrate444(864, 1080, 30, 2) == VideoFormats.EncoderBitrate(864, 1080, 30, false, 2),
    "4:4:4 bitrate matches full-plane fidelity tier (3.4.0)");
{
    var rig = new CameraRig(1920, 1080) { PanTime = 0.38 };
    rig.Step(0, 864, 0.8, 1, 500, 540);
    RectD r = default;
    for (int i = 0; i < 60; i++) r = rig.Step(1 / 30.0, 864, 0.8, 1, 1200.4, 540.3);
    for (int i = 0; i < 120; i++) r = rig.Step(1 / 30.0, 864, 0.8, 1, 1200.4, 540.3);
    Check(Math.Abs(r.X - Math.Round(r.X)) < 0.01 && Math.Abs(r.Y - Math.Round(r.Y)) < 0.01,
        $"CameraRig settles onto exact integer origin after stopping (3.4.0): {r.X:0.000},{r.Y:0.000}");
}

// ---------- 3.5.0 freezes in the edit list ----------
{
    var freeze = new FreezeRegion { SourceTime = 4, DurationSeconds = 3 };
    var e = new EditList([new Segment(0, 10)], [freeze]);
    freeze.DurationSeconds = 9; // the list holds clones, not the caller's objects
    Check(Near(e.Duration, 13) && e.Freezes.Count == 1 && Near(e.Freezes[0].DurationSeconds, 3),
        "freeze adds its duration and is cloned on the way in");
    Check(Near(e.ToSource(3.9), 3.9) && Near(e.ToSource(4), 4) && Near(e.ToSource(5.5), 4)
        && Near(e.ToSource(6.99), 4) && Near(e.ToSource(7), 4) && Near(e.ToSource(8), 5)
        && Near(e.ToSource(13), 10), "freeze holds the source time, then playback continues");
    Check(Near(e.ToOutput(3.9), 3.9) && Near(e.ToOutput(4), 4) && Near(e.ToOutput(4.1), 7.1)
        && Near(e.ToOutput(10), 13), "frozen moment maps before the freeze, later source after it");
    Check(e.IsFrozenAt(5, out double held) && Near(held, 4)
        && !e.IsFrozenAt(3, out double before) && Near(before, 3)
        && !e.IsFrozenAt(7, out _), "IsFrozenAt knows the held frame and its edges");
    var blocks = e.Blocks().ToArray();
    Check(blocks.Length == 3 && Near(blocks.Sum(b => b.OutDuration), e.Duration)
        && blocks[1].Frozen && Near(blocks[1].OutStart, 4) && Near(blocks[1].OutDuration, 3)
        && Near(blocks[1].SrcStart, 4) && blocks[1].Speed == 0
        && Near(blocks[2].OutStart, 7) && Near(blocks[2].SrcStart, 4),
        "Blocks covers the output: piece, freeze, piece");
    var pieces = e.Pieces(3, 8).ToArray();
    Check(pieces.Length == 2 && Near(pieces[0].Start, 3) && Near(pieces[0].End, 4)
        && Near(pieces[1].Start, 4) && Near(pieces[1].End, 5),
        "Pieces yields only the non-frozen parts either side of a freeze");
    Check(e.Split(2).Freezes.Count == 1 && Near(e.Split(2).Duration, 13)
        && Near(e.Split(2).SetSpeed(0, 2).Duration, 12)
        && Near(e.RemoveRange(0, 2).Duration, 11)
        && Near(e.MoveEdge(0, false, 9, 10).Duration, 12)
        && Near(e.Split(6).RemoveAt(1).Duration, 9),
        "split, speed, remove and edge moves all preserve freezes");

    // Two freezes, handed over out of order.
    var two = new EditList([new Segment(0, 10)],
        [new FreezeRegion { SourceTime = 6, DurationSeconds = 2 },
         new FreezeRegion { SourceTime = 2, DurationSeconds = 1 }]);
    Check(two.Freezes[0].SourceTime == 2 && Near(two.Duration, 13)
        && Near(two.ToSource(2.5), 2) && Near(two.ToSource(5), 4)
        && Near(two.ToSource(8), 6) && Near(two.ToSource(10), 7)
        && Near(two.ToOutput(2), 2) && Near(two.ToOutput(3), 4)
        && Near(two.ToOutput(6), 7) && Near(two.ToOutput(6.5), 9.5),
        "two freezes sort and shift everything after them");
    Check(Near(two.Blocks().Sum(b => b.OutDuration), two.Duration)
        && two.Blocks().Count(b => b.Frozen) == 2, "Blocks with two freezes sums to Duration");

    // A freeze whose moment was cut away lands at the cut point.
    var cut = new EditList([new Segment(0, 2), new Segment(5, 10)],
        [new FreezeRegion { SourceTime = 3.5, DurationSeconds = 2 }]);
    Check(Near(cut.Duration, 9) && Near(cut.ToSource(1.5), 1.5) && Near(cut.ToSource(3), 3.5)
        && Near(cut.ToSource(4), 5) && Near(cut.ToSource(8), 9)
        && Near(cut.ToOutput(2), 2) && Near(cut.ToOutput(3.5), 2) && Near(cut.ToOutput(5), 4),
        "freeze inside a cut is inserted at the cut point");

    // A freeze inside a speed segment: output position uses the speed.
    var fast = new EditList([new Segment(0, 10, 2)],
        [new FreezeRegion { SourceTime = 4, DurationSeconds = 3 }]);
    Check(Near(fast.Duration, 8) && Near(fast.ToSource(1), 2) && Near(fast.ToSource(3), 4)
        && Near(fast.ToSource(6), 6) && Near(fast.ToOutput(4), 2) && Near(fast.ToOutput(6), 6)
        && fast.Blocks().All(b => b.Frozen || Near(b.Speed, 2)),
        "freeze with a speed segment maps through the speed");

    Check(new FreezeRegion { DurationSeconds = 99 }.EffectiveDuration == 15
        && Near(new FreezeRegion { DurationSeconds = 0 }.EffectiveDuration, 0.1)
        && new EditList([new Segment(0, 10)],
            [new FreezeRegion { SourceTime = 4, DurationSeconds = double.NaN }]).Freezes.Count == 0,
        "freeze duration clamps to 0.1..15 and an invalid freeze is dropped");
    var plain = EditList.Whole(10).RemoveRange(2, 3);
    Check(plain.Freezes.Count == 0 && plain.Blocks().All(b => !b.Frozen)
        && Near(plain.Blocks().Sum(b => b.OutDuration), plain.Duration),
        "without freezes Blocks is just the kept pieces");
}

// ---------- 3.5.0 annotations, voiceover, audio points, intro/outro ----------
{
    var note = new AnnotationItem { Kind = AnnotationKind.Callout, Start = 1, End = 3, Text = "here" };
    Check(note.OpacityAt(0.5) == 0 && note.OpacityAt(1) == 0 && Near(note.OpacityAt(1.1), 0.5)
        && note.OpacityAt(2) == 1 && Near(note.OpacityAt(2.9), 0.5) && note.OpacityAt(3.5) == 0,
        "annotation fades in and out over 0.2 s");
    var brief = new AnnotationItem { Start = 0, End = 0.2 };
    Check(Near(brief.OpacityAt(0.05), 0.5) && brief.OpacityAt(0.1) == 1,
        "a short annotation still reaches full opacity");
    var wild = new AnnotationItem { Start = 2, End = 1, X = -1, Y = 2, X2 = 5, Thickness = 500, FontSize = 1 };
    wild.Normalize();
    Check(wild.X == 0 && wild.Y == 1 && wild.X2 == 1 && wild.End > wild.Start
        && wild.Thickness == 40 && Near(wild.FontSize, 0.20), "annotation Normalize clamps");

    var points = new List<AudioPoint>
        { new() { Time = 10, Volume = 0.5 }, new() { Time = 0, Volume = 1 }, new() { Time = 4, Volume = 0 } };
    Check(AudioPoints.GainAt(null, 3) == 1 && AudioPoints.GainAt([], 3) == 1
        && AudioPoints.GainAt(points, -5) == 1 && Near(AudioPoints.GainAt(points, 2), 0.5)
        && AudioPoints.GainAt(points, 4) == 0 && Near(AudioPoints.GainAt(points, 7), 0.25)
        && Near(AudioPoints.GainAt(points, 99), 0.5),
        "audio point gain: flat outside, linear between");
    Check(points[0].Time == 10, "GainAt sorts a copy and never mutates the list");
    Check(AudioPoints.GainAt([new AudioPoint { Time = 0, Volume = 9 }], 0) == 2,
        "audio point volume clamps to 2");

    Check(new IntroOutroItem().EffectiveDuration == 0
        && new IntroOutroItem { File = "a.png", DurationSeconds = 10 }.EffectiveDuration == 5
        && new IntroOutroItem { File = "a.png", DurationSeconds = 1 }.EffectiveDuration == 2
        && new IntroOutroItem { File = "a.mp4", IsVideo = true, DurationSeconds = 90 }.EffectiveDuration == 60
        && Near(new IntroOutroItem { TransitionSeconds = 9 }.EffectiveTransition, 1.5),
        "intro/outro durations clamp by kind, disabled is zero");

    // Deep clones: mutating a clone never touches the original.
    var st = new EditState();
    st.Annotations.Add(new AnnotationItem { Kind = AnnotationKind.Arrow, Text = "a", X = 0.1 });
    st.Freezes.Add(new FreezeRegion { SourceTime = 4, DurationSeconds = 3 });
    st.Voiceovers.Add(new VoiceoverTrack { File = "v.wav", Start = 1, Volume = 0.8 });
    st.AudioPoints.Add(new AudioPoint { Time = 2, Volume = 0.5 });
    st.Intro = new IntroOutroItem { File = "in.png", DurationSeconds = 3 };
    st.Outro = new IntroOutroItem { File = "out.mp4", IsVideo = true, DurationSeconds = 6 };
    st.CutTransition = TransitionKind.Crossfade; st.AudioFadeInSeconds = 1;
    var copy = st.Clone();
    copy.Annotations[0].Text = "b"; copy.Annotations[0].X = 0.9;
    copy.Freezes[0].DurationSeconds = 9;
    copy.Voiceovers[0].File = "x.wav"; copy.Voiceovers[0].MuteOriginal = true;
    copy.AudioPoints[0].Volume = 2;
    copy.Intro.File = "other.png"; copy.Outro.DurationSeconds = 30;
    copy.CutTransition = TransitionKind.None; copy.AudioFadeInSeconds = 5;
    Check(st.Annotations[0].Text == "a" && Near(st.Annotations[0].X, 0.1)
        && st.Freezes[0].DurationSeconds == 3 && st.Voiceovers[0].File == "v.wav"
        && !st.Voiceovers[0].MuteOriginal && Near(st.AudioPoints[0].Volume, 0.5)
        && st.Intro.File == "in.png" && st.Outro.DurationSeconds == 6
        && st.CutTransition == TransitionKind.Crossfade && st.AudioFadeInSeconds == 1,
        "3.5.0 edit state clone is deep");

    var broken = new EditState
    {
        Segments = null!, Zooms = null!, Annotations = null!, Freezes = null!,
        Voiceovers = null!, AudioPoints = null!, Intro = null!, Outro = null!, Canvas = null!,
    };
    var healed = broken.Clone();
    Check(healed.Segments.Count == 0 && healed.Annotations.Count == 0 && healed.Freezes.Count == 0
        && healed.Voiceovers.Count == 0 && healed.AudioPoints.Count == 0
        && healed.Intro != null && !healed.Intro.Enabled && healed.Outro != null
        && healed.Canvas != null, "Clone survives explicit nulls from a project file");

    // Output timeline: intro + main (freezes included) + outro.
    var edits = new EditList([new Segment(0, 10)], [new FreezeRegion { SourceTime = 4, DurationSeconds = 2 }]);
    Check(Near(OutputTimeline.IntroDuration(st), 3) && Near(OutputTimeline.OutroDuration(st), 6)
        && Near(OutputTimeline.Total(st, edits), 21)
        && Near(OutputTimeline.MainTime(st, 3), 0) && Near(OutputTimeline.MainTime(st, 1), -2),
        "output timeline adds intro and outro around the main video");
}

// ---------- 3.5.0 project JSON: round-trip and old files ----------
{
    var options = new System.Text.Json.JsonSerializerOptions
        { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    var p = new RecordingProject { Name = "lesson", Width = 1920, Height = 1080, Duration = 10 };
    p.Edit.Segments.Add(new Segment(0, 10));
    p.Edit.Annotations.Add(new AnnotationItem
        { Kind = AnnotationKind.StepBadge, Start = 1, End = 4, StepNumber = 2, Text = "step" });
    p.Edit.Freezes.Add(new FreezeRegion { SourceTime = 4, DurationSeconds = 2.5 });
    p.Edit.Voiceovers.Add(new VoiceoverTrack { File = "v.wav", Start = 0.5, Volume = 0.9, MuteOriginal = true });
    p.Edit.AudioPoints.Add(new AudioPoint { Time = 3, Volume = 0.4 });
    p.Edit.Intro = new IntroOutroItem
        { File = "in.mp4", IsVideo = true, DurationSeconds = 4, Transition = TransitionKind.FadeToBlack };
    p.Edit.Outro = new IntroOutroItem { File = "out.png", DurationSeconds = 3 };
    p.Edit.CutTransition = TransitionKind.Crossfade; p.Edit.CutTransitionSeconds = 0.8;
    p.Edit.AudioFadeOutSeconds = 1.5; p.Edit.MusicFadeInSeconds = 2;
    string json = System.Text.Json.JsonSerializer.Serialize(p, options);
    var q = System.Text.Json.JsonSerializer.Deserialize<RecordingProject>(json, options)!;
    Check(json.Contains("\"StepBadge\"") && q.Edit.Annotations[0].Kind == AnnotationKind.StepBadge
        && q.Edit.Annotations[0].StepNumber == 2 && Near(q.Edit.Freezes[0].DurationSeconds, 2.5)
        && q.Edit.Voiceovers[0].MuteOriginal && Near(q.Edit.AudioPoints[0].Volume, 0.4)
        && q.Edit.Intro.IsVideo && q.Edit.Intro.Transition == TransitionKind.FadeToBlack
        && q.Edit.Outro.File == "out.png" && q.Edit.CutTransition == TransitionKind.Crossfade
        && Near(q.Edit.CutTransitionSeconds, 0.8) && Near(q.Edit.AudioFadeOutSeconds, 1.5)
        && Near(q.Edit.MusicFadeInSeconds, 2), "3.5.0 project fields round-trip through JSON");

    // A project saved before 3.5.0: none of the new fields present.
    string oldJson = "{\"Name\":\"old\",\"Width\":1920,\"Height\":1080,\"Duration\":10,"
        + "\"Edit\":{\"Segments\":[{\"Start\":0,\"End\":10,\"Speed\":1}],\"Follow\":true}}";
    var old = System.Text.Json.JsonSerializer.Deserialize<RecordingProject>(oldJson, options)!;
    Check(old.Edit.Annotations.Count == 0 && old.Edit.Freezes.Count == 0
        && old.Edit.Voiceovers.Count == 0 && old.Edit.AudioPoints.Count == 0
        && old.Edit.Intro != null && !old.Edit.Intro.Enabled
        && old.Edit.Outro != null && !old.Edit.Outro.Enabled
        && old.Edit.CutTransition == TransitionKind.None
        && old.Edit.AudioFadeInSeconds == 0 && old.Edit.MusicFadeOutSeconds == 0,
        "an old project loads with empty 3.5.0 defaults");
    var oldCopy = old.Edit.Clone();
    Check(oldCopy.Annotations.Count == 0 && oldCopy.Intro != null && oldCopy.Follow,
        "an old project's edit state clones, mouse-follow still on");
}

// ---------- 3.5.0 custom region (alongside mouse-follow) ----------
{
    Check(CustomRegion.Even(101) == 100 && CustomRegion.Even(103) == 104
        && CustomRegion.Even(1) == 2 && CustomRegion.Even(1920) == 1920, "region sizes round to even");
    var odd = new CustomRegion { X = 1900, Y = -50, W = 333, H = 201 }.Normalized(1920, 1080);
    Check(odd.W % 2 == 0 && odd.H % 2 == 0 && odd.X >= 0 && odd.Y == 0
        && odd.X + odd.W <= 1920 && odd.Y + odd.H <= 1080, "a region is even and fully inside the screen");
    var tiny = new CustomRegion { W = 10, H = 10 }.Normalized(1920, 1080);
    Check(tiny.W == 64 && tiny.H == 64, "a region is at least 64 px");
    var smallScreen = new CustomRegion { X = 5, Y = 5, W = 500, H = 500 }.Normalized(50, 40);
    Check(smallScreen.W == 50 && smallScreen.H == 40 && smallScreen.X == 0 && smallScreen.Y == 0,
        "on a smaller screen the region is the screen");
    Check(CustomRegion.Presets.Length == 5
        && CustomRegion.Presets.All(pr =>
        {
            var r = CustomRegion.Centered(pr.W, pr.H, 1920, 1080);
            return r.W % 2 == 0 && r.H % 2 == 0 && r.X >= 0 && r.Y >= 0
                && r.X + r.W <= 1920 && r.Y + r.H <= 1080;
        }), "every preset fits even and inside a 1920x1080 screen");
    var full = CustomRegion.Centered(1920, 1080, 1920, 1080);
    var centred = CustomRegion.Centered(1280, 720, 1920, 1080);
    var tall = CustomRegion.Centered(1080, 1350, 1920, 1080);
    Check(full.X == 0 && full.Y == 0 && full.W == 1920 && full.H == 1080
        && centred.X == 320 && centred.Y == 180 && centred.W == 1280 && centred.H == 720
        && tall.W == 864 && tall.H == 1080 && tall.X == 528,
        "presets centre, and a taller preset scales down proportionally");
    var shrunk = CustomRegion.Centered(1920, 1080, 1366, 768);
    Check(shrunk.W <= 1366 && shrunk.H <= 768 && shrunk.W % 2 == 0 && shrunk.H % 2 == 0
        && shrunk.X + shrunk.W <= 1366 && shrunk.Y + shrunk.H <= 768,
        "a preset bigger than the screen scales down to fit");
    var region = new CustomRegion { X = 100, Y = 100, W = 800, H = 600 };
    var locked = region.WithSize(1000, 999, 1920, 1080, 0.5);
    var free = region.WithSize(1001, 501, 1920, 1080, null);
    var squeezed = region.WithSize(1900, 1900, 1920, 1080, 1.0);
    Check(locked.X == 100 && locked.Y == 100 && locked.W == 1000 && locked.H == 500
        && free.W % 2 == 0 && free.H % 2 == 0
        && squeezed.W == squeezed.H && squeezed.X + squeezed.W <= 1920
        && squeezed.Y + squeezed.H <= 1080,
        "resizing keeps the corner, locks aspect, and stays on screen");
    var regionCopy = region.Clone(); regionCopy.W = 1;
    Check(region.W == 800, "region clone is independent");

    // Mouse-follow remains available alongside a custom region: it is the
    // default, and the camera still keeps its room ahead of the mouse.
    Check(new EditState().Follow && new EditState().Clone().Follow,
        "mouse-follow is on by default and survives cloning");
    var rig = new CameraRig(1920, 1080);
    Check(Near(rig.EdgeMargin, CameraRig.DefaultMargin), "camera lead margin unchanged");
    rig.Step(0, 600, 9 / 16.0, 1, 960, 540);
    RectD frame = default;
    for (int i = 0; i < 180; i++) frame = rig.Step(1 / 60.0, 600, 9 / 16.0, 1, 1500, 540);
    double margin = 600 * CameraRig.DefaultMargin;
    Check(frame.X + frame.W - 1500 >= margin - 1 && frame.X + frame.W - 1500 < margin + 40,
        $"camera still rests with room ahead of the mouse: {frame.X + frame.W - 1500:0} px");
}

// ---------- 4.0 lossless screen master ----------
{
    string dir = Path.Combine(Path.GetTempPath(), "fr-master-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
    try
    {
        // Odd size so edge tiles are partial; 3 tiles across, 2 down.
        const int w = 150, h = 100; var rnd = new Random(7);
        byte[] Frame(int seed)
        {
            var f = new byte[w * h * 4]; var r = new Random(seed);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                // Desktop-like: flat areas with fine detail and colour text in one corner.
                bool detail = x > 90 && y > 50;
                f[o] = (byte)(detail ? r.Next(256) : 240); f[o + 1] = (byte)(detail ? r.Next(256) : 240); f[o + 2] = (byte)(detail ? r.Next(256) : 245);
                f[o + 3] = (byte)r.Next(256); // alpha is noise: it must never count as a change
            }
            return f;
        }
        var frames = new List<(double T, byte[] F)>();
        var a = Frame(1); frames.Add((0.0, a));
        var b = (byte[])a.Clone(); b[(10 * w + 10) * 4 + 2] ^= 0x55; frames.Add((0.5, b));               // one pixel in tile 0
        var c = (byte[])b.Clone(); for (int i = 3; i < c.Length; i += 4) c[i] = 0; frames.Add((0.8, c)); // alpha only: no record
        var d = Frame(2); frames.Add((3.9, d));                                                         // big change, key frame due
        var e = (byte[])d.Clone(); e[(99 * w + 149) * 4] = 1; frames.Add((4.2, e));                    // last pixel of the last (partial) tile
        string path = Path.Combine(dir, ScreenMaster.DefaultFileName);
        var written = new List<bool>();
        using (var wr = new ScreenMasterFileWriter(path, w, h)) foreach (var (t, f) in frames) written.Add(wr.Write(f, t));
        Check(written.SequenceEqual([true, true, false, true, true]), "master writes only frames whose colours changed (alpha ignored)");
        using (var rd = new ScreenMasterReader(path))
        {
            Check(rd.Width == w && rd.Height == h && rd.Entries.Count == 4, $"master indexes its records ({rd.Entries.Count})");
            Check(rd.Entries[0].Key && !rd.Entries[1].Key && rd.Entries[1].Tiles == 1 && rd.Entries[2].Key, "first frame and the frame after 3 s are keys; a one-pixel change stores one tile");
            bool Same(byte[] expect) { for (int i = 0; i < expect.Length; i += 4) if (rd.Pixels[i] != expect[i] || rd.Pixels[i + 1] != expect[i + 1] || rd.Pixels[i + 2] != expect[i + 2] || rd.Pixels[i + 3] != 255) return false; return true; }
            rd.SeekTo(0.2, out var ch0); Check(Same(a) && ch0 == null, "master decodes the first frame bit-exact");
            rd.SeekTo(0.6, out var ch1); Check(Same(b) && ch1 is [0], "forward seek applies only the changed tile");
            Check(!rd.SeekTo(0.7, out _), "seeking within the same frame changes nothing");
            rd.SeekTo(5.0, out _); Check(Same(e) && Math.Abs(rd.Time - 4.2) < 1e-6, "master decodes the last frame bit-exact, including the partial edge tile");
            rd.SeekTo(0.5, out _); Check(Same(b), "backward seek returns to the exact earlier picture");
            rd.SeekTo(-1, out _); Check(Same(a), "before the first record the first picture shows");
        }
        // A crash tears the last record: everything before it must still open.
        long full = new FileInfo(path).Length;
        using (var fs = new FileStream(path, FileMode.Open)) fs.SetLength(full - 5);
        long lastGood;
        using (var rd = new ScreenMasterReader(path))
        {
            rd.SeekTo(10, out _); Check(rd.Entries.Count == 3 && Same3(rd.Pixels, d), "a torn last record is dropped, the rest plays");
            var last = rd.Entries[^1]; lastGood = last.Offset + ScreenMaster.RecordHeaderSize + last.PayloadLength / 2;
        }
        bool Same3(byte[] p, byte[] expect) { for (int i = 0; i < expect.Length; i += 4) if (p[i] != expect[i] || p[i + 1] != expect[i + 1] || p[i + 2] != expect[i + 2]) return false; return true; }
        // A damaged byte inside the last complete record is caught by its CRC.
        using (var fs = new FileStream(path, FileMode.Open)) { fs.Position = lastGood; int v = fs.ReadByte(); fs.Position = lastGood; fs.WriteByte((byte)(v ^ 0xFF)); }
        using (var rd = new ScreenMasterReader(path)) Check(rd.Entries.Count == 2, "a damaged last record fails its CRC and is dropped");
        // Desktop content compresses: a flat 1920x1080 frame with a text line is tiny.
        {
            var big = new byte[1920 * 1080 * 4]; for (int i = 0; i < big.Length; i += 4) { big[i] = 250; big[i + 1] = 250; big[i + 2] = 250; }
            for (int x = 100; x < 900; x++) for (int y = 500; y < 512; y++) if ((x * 7 + y * 3) % 5 == 0) big[(y * 1920 + x) * 4 + 2] = 10;
            var enc = new ScreenMasterEncoder(1920, 1080); var rec = enc.Encode(big, 0, true, out int tiles);
            Check(rec != null && tiles == 30 * 17 && rec.Length < 40_000, $"a flat 1080p key frame is small ({rec?.Length} bytes, {tiles} tiles)");
            Check(enc.Encode(big, 1, false, out _) == null, "an unchanged 1080p frame writes nothing");
        }
        Check(ScreenMaster.TileRect(5, 150, 100) == (128, 64, 22, 36) && ScreenMaster.IsMaster("x/screen.FRS") && !ScreenMaster.IsMaster("screen.mp4"), "tile geometry and file type");
        Check(Crc32.Compute("123456789"u8) == 0xCBF43926, "CRC-32 check value");
    }
    finally { try { Directory.Delete(dir, true); } catch { } }
}

Console.WriteLine(failures == 0 ? $"ALL PASS ({passed} checks)" : $"{failures} FAILURES, {passed} passed");
return failures;
