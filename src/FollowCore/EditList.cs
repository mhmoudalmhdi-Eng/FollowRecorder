namespace FollowCore;

public readonly record struct Segment(double Start, double End, double Speed = 1.0)
{
    public double Length => End - Start;
    public double EffectiveSpeed => Speed is >= 0.25 and <= 8.0 ? Speed : 1.0;
    public double OutputLength => Length / EffectiveSpeed;
}

/// <summary>
/// Non-destructive cuts and speed ramps: an ordered list of the parts of the recording that are kept.
/// "Source" time is the original recording, "output" time is the edited video. Immutable, so undo is trivial.
///
/// Freeze regions hold one source frame still for a while. A freeze is
/// inserted in the output at the point where its source moment falls in
/// the kept segments; a moment inside a cut is inserted at the cut point.
/// Everything (Duration, ToSource, ToOutput, Pieces) accounts for the
/// inserted time, so callers that ignore freezes still stay in sync.
/// </summary>
public sealed class EditList
{
    public const double MinLength = 0.05;
    private const double Eps = 1e-9;

    public IReadOnlyList<Segment> Segments { get; }
    /// <summary>Valid freezes (clones), sorted by SourceTime.</summary>
    public IReadOnlyList<FreezeRegion> Freezes { get; }
    /// <summary>Edited length in seconds, freeze durations included.</summary>
    public double Duration { get; }

    // The output timeline cut into pieces: kept source pieces split where
    // freezes are inserted, alternating with the frozen blocks. Built once;
    // every mapping below walks this list, so they cannot disagree.
    private readonly (double OutStart, double OutDuration, double SrcStart, double Speed, bool Frozen)[] blocks;

    public EditList(IEnumerable<Segment> segments) : this(segments, null) { }

    public EditList(IEnumerable<Segment> segments, IEnumerable<FreezeRegion>? freezes)
    {
        Segments = segments.Where(s => s.Length >= MinLength)
            .OrderBy(s => s.Start)
            .Select(s => s with { Speed = s.EffectiveSpeed })
            .ToArray();
        Freezes = (freezes ?? [])
            .Where(f => f != null && double.IsFinite(f.SourceTime) && f.EffectiveDuration > 0)
            .OrderBy(f => f.SourceTime)
            .Select(f => f.Clone())
            .ToArray();
        blocks = BuildBlocks();
        Duration = blocks.Sum(b => b.OutDuration);
    }

    public static EditList Whole(double duration) => new([new Segment(0, duration)]);

    private (double, double, double, double, bool)[] BuildBlocks()
    {
        var list = new List<(double, double, double, double, bool)>();
        // Where each freeze lands in the output without freezes. This is
        // non-decreasing in SourceTime, and Freezes is sorted, so one
        // pointer walks both lists.
        double[] at = Freezes.Select(f => ToOutputWithoutFreezes(f.SourceTime)).ToArray();
        int fi = 0;
        double outAt = 0;   // output cursor, freezes included
        double baseAt = 0;  // output cursor without freezes

        void AddFreeze()
        {
            var f = Freezes[fi++];
            list.Add((outAt, f.EffectiveDuration, f.SourceTime, 0, true));
            outAt += f.EffectiveDuration;
        }
        void AddPiece(double srcStart, double srcEnd, double speed)
        {
            double len = (srcEnd - srcStart) / speed;
            if (len <= Eps) return;
            list.Add((outAt, len, srcStart, speed, false));
            outAt += len;
        }

        foreach (var s in Segments)
        {
            // Freezes at or before this segment's output start: before the
            // first segment, at a cut point, or exactly at its first frame.
            while (fi < at.Length && at[fi] <= baseAt + Eps) AddFreeze();
            double speed = s.EffectiveSpeed;
            double srcAt = s.Start;
            // Freezes strictly inside this segment split it in two.
            while (fi < at.Length && at[fi] < baseAt + s.OutputLength - Eps)
            {
                double src = s.Start + (at[fi] - baseAt) * speed;
                AddPiece(srcAt, src, speed);
                srcAt = src;
                AddFreeze();
            }
            AddPiece(srcAt, s.End, speed);
            baseAt += s.OutputLength;
        }
        while (fi < at.Length) AddFreeze(); // at/after the last kept frame
        return [.. list];
    }

    public int IndexAtSource(double t)
    {
        for (int i = 0; i < Segments.Count; i++) if (t >= Segments[i].Start && t < Segments[i].End) return i;
        return -1;
    }

    /// <summary>Source time shown at an output time. During a freeze this
    /// is the frozen moment, constantly.</summary>
    public double ToSource(double output)
    {
        foreach (var b in blocks)
        {
            if (output < b.OutDuration)
                return b.Frozen ? b.SrcStart : b.SrcStart + Math.Max(0, output) * b.Speed;
            output -= b.OutDuration;
        }
        return Segments.Count > 0 ? Segments[^1].End
             : Freezes.Count > 0 ? Freezes[^1].SourceTime : 0;
    }

    /// <summary>True when the output time falls inside a freeze;
    /// sourceTime is then the held frame. Otherwise sourceTime is the
    /// source time shown there, as in <see cref="ToSource"/>.</summary>
    public bool IsFrozenAt(double output, out double sourceTime)
    {
        foreach (var b in blocks)
        {
            if (output >= b.OutStart && output < b.OutStart + b.OutDuration && b.Frozen)
            {
                sourceTime = b.SrcStart;
                return true;
            }
        }
        sourceTime = ToSource(output);
        return false;
    }

    /// <summary>Output time of a source time; a removed moment maps to the cut where it used to be.
    /// A freeze adds its duration only for source times after the frozen
    /// moment: the frozen moment itself (and anything at or before it)
    /// maps to just before the freeze, so the frame is shown, then held,
    /// then playback continues after it.</summary>
    public double ToOutput(double source)
    {
        double output = ToOutputWithoutFreezes(source);
        foreach (var f in Freezes)
            if (source > f.SourceTime + Eps) output += f.EffectiveDuration;
        return output;
    }

    private double ToOutputWithoutFreezes(double source)
    {
        double output = 0;
        foreach (var s in Segments)
        {
            if (source < s.Start) return output;
            if (source < s.End) return output + (source - s.Start) / s.EffectiveSpeed;
            output += s.OutputLength;
        }
        return output;
    }

    /// <summary>The whole output timeline in order: kept pieces (split at
    /// freeze insertion points) and frozen blocks (Speed 0, SrcStart the
    /// held source moment). OutDurations sum to Duration.</summary>
    public IEnumerable<(double OutStart, double OutDuration, double SrcStart, double Speed, bool Frozen)> Blocks() =>
        [.. blocks]; // a copy, so the list stays immutable

    public EditList Split(double t)
    {
        int i = IndexAtSource(t);
        if (i < 0 || t - Segments[i].Start < MinLength || Segments[i].End - t < MinLength) return this;
        var list = Segments.ToList(); var s = list[i];
        list[i] = new Segment(s.Start, t, s.EffectiveSpeed); list.Insert(i + 1, new Segment(t, s.End, s.EffectiveSpeed));
        return new EditList(list, Freezes);
    }

    public EditList SetSpeed(int index, double speed)
    {
        if (index < 0 || index >= Segments.Count) return this;
        var list = Segments.ToList();
        list[index] = list[index] with { Speed = Math.Clamp(speed, 0.25, 8.0) };
        return new EditList(list, Freezes);
    }

    public EditList RemoveAt(int index) =>
        index < 0 || index >= Segments.Count || Segments.Count == 1 ? this
            : new EditList(Segments.Where((_, i) => i != index), Freezes);

    public EditList RemoveRange(double from, double to)
    {
        var list = new List<Segment>();
        foreach (var s in Segments)
        {
            if (to <= s.Start || from >= s.End) { list.Add(s); continue; }
            if (from > s.Start) list.Add(new Segment(s.Start, from, s.EffectiveSpeed));
            if (to < s.End) list.Add(new Segment(to, s.End, s.EffectiveSpeed));
        }
        var result = new EditList(list, Freezes);
        return result.Segments.Count == 0 ? this : result;
    }

    /// <summary>Move one edge of a segment without crossing its neighbours.</summary>
    public EditList MoveEdge(int index, bool startEdge, double t, double total)
    {
        var list = Segments.ToList(); var s = list[index];
        double lo = index > 0 ? list[index - 1].End : 0, hi = index + 1 < list.Count ? list[index + 1].Start : total;
        list[index] = startEdge ? s with { Start = Math.Clamp(t, lo, s.End - MinLength * 2) }
                                : s with { End = Math.Clamp(t, s.Start + MinLength * 2, hi) };
        return new EditList(list, Freezes);
    }

    /// <summary>The kept source pieces between two output times, in order.
    /// Frozen time yields nothing: a range spanning a freeze returns the
    /// pieces on either side of it as separate pieces.</summary>
    public IEnumerable<Segment> Pieces(double outStart, double outEnd)
    {
        foreach (var b in blocks)
        {
            if (b.Frozen) continue;
            double a = Math.Max(outStart, b.OutStart), c = Math.Min(outEnd, b.OutStart + b.OutDuration);
            if (c > a)
                yield return new Segment(b.SrcStart + (a - b.OutStart) * b.Speed,
                                         b.SrcStart + (c - b.OutStart) * b.Speed, b.Speed);
        }
    }
}
