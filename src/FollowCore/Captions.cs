using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FollowCore;

public sealed class Caption
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = "";
    public Caption Clone() => (Caption)MemberwiseClone();
}

public static partial class Captions
{
    public static string Stamp(double seconds, char separator = ',')
    {
        long ms = (long)Math.Round(Math.Max(0, seconds) * 1000);
        return $"{ms / 3_600_000:00}:{ms / 60_000 % 60:00}:{ms / 1000 % 60:00}{separator}{ms % 1000:000}";
    }

    public static string ToSrt(IEnumerable<Caption> captions)
    {
        var text = new StringBuilder(); int n = 1;
        foreach (var c in captions)
            text.Append(n++).Append("\r\n").Append(Stamp(c.Start)).Append(" --> ").Append(Stamp(c.End)).Append("\r\n")
                .Append(c.Text.Trim().ReplaceLineEndings("\r\n")).Append("\r\n\r\n");
        return text.ToString();
    }

    [GeneratedRegex(@"(\d+):(\d\d):(\d\d)[,.](\d{1,3})\s*-->\s*(\d+):(\d\d):(\d\d)[,.](\d{1,3})")]
    private static partial Regex TimeLine();

    public static List<Caption> FromSrt(string srt)
    {
        var result = new List<Caption>(); Caption? current = null; var body = new List<string>();
        void Close()
        {
            if (current == null) return;
            // The sequence number of the next cue may be glued to this one.
            while (body.Count > 0 && body[^1].Length == 0) body.RemoveAt(body.Count - 1);
            current.Text = string.Join("\n", body).Trim();
            if (current.Text.Length > 0 && current.End > current.Start) result.Add(current);
            body.Clear();
        }
        var lines = srt.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = TimeLine().Match(lines[i]);
            if (m.Success)
            {
                if (body.Count > 0 && int.TryParse(body[^1].Trim(), out _)) body.RemoveAt(body.Count - 1);
                Close();
                double T(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) * 3600
                    + int.Parse(m.Groups[g + 1].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(m.Groups[g + 2].Value, CultureInfo.InvariantCulture)
                    + int.Parse(m.Groups[g + 3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture) / 1000.0;
                current = new Caption { Start = T(1), End = T(5) };
            }
            else if (current != null) body.Add(lines[i].Trim());
        }
        Close();
        return result;
    }

    /// <summary>
    /// Split long recognized sentences into short on-screen captions, sharing time by text length.
    /// Speech recognition stretches sentences over the pauses around them. With <paramref name="spoken"/>,
    /// the parts where somebody talks, a caption appears with the voice and leaves with it.
    /// </summary>
    public static List<Caption> Shorten(IEnumerable<Caption> captions, int maxChars, IReadOnlyList<(double Start, double End)>? spoken = null)
    {
        var result = new List<Caption>();
        foreach (var c in captions)
        {
            var words = c.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            int total = words.Sum(w => w.Length) + words.Length - 1;
            int parts = Math.Max(1, (int)Math.Ceiling(total / (double)Math.Max(8, maxChars)));
            double goal = total / (double)parts;
            var chunks = new List<string>(); var line = new StringBuilder();
            foreach (var w in words)
            {
                bool full = line.Length > 0 && (line.Length + 1 + w.Length > maxChars || line.Length >= goal);
                if (full) { chunks.Add(line.ToString()); line.Clear(); }
                if (line.Length > 0) line.Append(' ');
                line.Append(w);
            }
            chunks.Add(line.ToString());
            var talking = Within(c, spoken); double talk = talking.Sum(p => p.End - p.Start), chars = chunks.Sum(x => x.Length), done = 0;
            foreach (var chunk in chunks)
            {
                double from = done / chars * talk; done += chunk.Length;
                result.Add(new Caption { Start = Position(talking, from, true), End = Position(talking, done / chars * talk, false), Text = chunk });
            }
        }
        // Give very short captions time to be read, as long as nothing else is said.
        if (spoken != null)
            for (int i = 0; i < result.Count; i++)
                result[i].End = Math.Max(result[i].End, Math.Min(result[i].Start + 1, i + 1 < result.Count ? result[i + 1].Start : result[i].End));
        return result;
    }

    /// <summary>The talking inside one sentence, or the whole sentence when that is unknown.</summary>
    private static List<(double Start, double End)> Within(Caption c, IReadOnlyList<(double Start, double End)>? spoken)
    {
        double a = Snap(c.Start, spoken), b = Snap(c.End, spoken); var inside = new List<(double Start, double End)>();
        foreach (var (s, e) in spoken ?? [])
            if (Math.Min(e, b) - Math.Max(s, a) > 0.05) inside.Add((Math.Max(s, a), Math.Min(e, b)));
        return inside.Count > 0 ? inside : [(c.Start, c.End)];
    }

    /// <summary>A sentence border slightly inside some talking belongs to the pause next to it.</summary>
    private static double Snap(double t, IReadOnlyList<(double Start, double End)>? spoken)
    {
        foreach (var (s, e) in spoken ?? [])
            if (t > s && t < e) { double near = t - s < e - t ? s : e; return Math.Abs(near - t) < 0.7 ? near : t; }
        return t;
    }

    /// <summary>Turn an amount of talking into a position, skipping the pauses.</summary>
    private static double Position(List<(double Start, double End)> parts, double talk, bool start)
    {
        foreach (var (s, e) in parts)
        {
            if (start ? talk < e - s - 1e-9 : talk <= e - s + 1e-9) return s + talk;
            talk -= e - s;
        }
        return parts[^1].End;
    }

    /// <summary>Captions as they appear in the edited video: shifted over cuts/freezes and an intro offset, removed parts dropped.</summary>
    public static List<Caption> ForOutput(IEnumerable<Caption> captions, EditList edits, double offset = 0)
    {
        var result = new List<Caption>();
        foreach (var c in captions.OrderBy(c => c.Start))
        {
            double a = offset + edits.ToOutput(c.Start), b = offset + edits.ToOutput(c.End);
            if (b - a > 0.08 && !string.IsNullOrWhiteSpace(c.Text)) result.Add(new Caption { Start = a, End = b, Text = c.Text });
        }
        return result;
    }

    /// <summary>Returns the character span (StartIndex, Length) of the currently spoken word within caption.Text at source time t.</summary>
    public static (int StartIndex, int Length)? ActiveWordRange(Caption caption, double time)
    {
        string text = caption.Text;
        if (string.IsNullOrWhiteSpace(text) || caption.End <= caption.Start) return null;
        var spans = new List<(int Start, int Length, double Weight)>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;
            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            int len = i - start;
            double weight = Math.Max(1.0, len) + 1.2;
            spans.Add((start, len, weight));
        }
        if (spans.Count == 0) return null;
        double progress = Math.Clamp((time - caption.Start) / (caption.End - caption.Start), 0, 0.9999);
        double total = spans.Sum(s => s.Weight), target = progress * total, acc = 0;
        foreach (var s in spans)
        {
            acc += s.Weight;
            if (acc >= target) return (s.Start, s.Length);
        }
        var last = spans[^1];
        return (last.Start, last.Length);
    }
}
