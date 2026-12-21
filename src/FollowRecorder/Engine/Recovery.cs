using System.Text.Json;
using FollowCore;

namespace FollowRecorder.Engine;

/// <summary>Remembers recordings in progress, so one interrupted by a crash or power cut can be completed later.</summary>
static class Recovery
{
    public sealed record Entry(string Temp, string Target, bool Project, int Pid);
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(AppLog.Folder, "active-recordings.json");

    private static List<Entry> Read()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath)) ?? [] : []; }
        catch { return []; }
    }

    private static void Change(Action<List<Entry>> edit)
    {
        lock (Gate)
            try { var all = Read(); edit(all); Directory.CreateDirectory(AppLog.Folder); File.WriteAllText(FilePath, JsonSerializer.Serialize(all)); }
            catch (Exception e) { AppLog.Write("Recovery list: " + e.Message); }
    }

    public static void Begin(string temp, string target, bool project) => Change(l => l.Add(new Entry(temp, target, project, Environment.ProcessId)));
    public static void End(string temp) => Change(l => l.RemoveAll(e => e.Temp == temp));

    /// <summary>Interrupted recordings, including unfinished ".partial.mp4" files left by versions 0.4 and 0.4.2.</summary>
    public static List<Entry> Pending(string? folder)
    {
        var found = new List<Entry>();
        foreach (var e in Read())
        {
            if (e.Pid == Environment.ProcessId || Alive(e.Pid)) continue;
            if (!File.Exists(e.Temp) || new FileInfo(e.Temp).Length == 0) End(e.Temp); else found.Add(e);
        }
        try
        {
            if (folder != null && Directory.Exists(folder))
                foreach (var f in Directory.EnumerateFiles(folder, "*.partial.mp4"))
                {
                    string name = Path.GetFileName(f); int cut = name.IndexOf(".mp4.", StringComparison.OrdinalIgnoreCase);
                    if (cut > 0 && new FileInfo(f).Length > 0 && !InUse(f)) found.Add(new Entry(f, Path.Combine(folder, name[..(cut + 4)]), false, 0));
                }
        }
        catch (Exception e) { AppLog.Write("Looking for partial files: " + e.Message); }
        return found;
    }

    private static bool Alive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.ProcessName.StartsWith("FollowRecorder", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }
    private static bool InUse(string f) { try { using var s = File.Open(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; } catch { return true; } }

    /// <summary>Complete an interrupted recording and return the finished file or project folder.</summary>
    public static string Recover(Entry e)
    {
        if (!e.Project)
        {
            string target = Recorder.FreeName(e.Target); Recorder.FinalizeFile(e.Temp, target); End(e.Temp);
            AppLog.Write("Recovered " + Path.GetFileName(target)); return target;
        }
        var project = RecordingProject.Load(e.Target);
        double seconds;
        if (ScreenMaster.IsMaster(e.Temp))
        {
            // 4.0: a master needs no repair; whatever reached the disk plays (a torn last record is skipped).
            seconds = FrameSources.Duration(e.Temp) + 1.0 / Math.Max(1, project.Fps);
            project.ScreenFile = Path.GetFileName(e.Temp);
        }
        else
        {
            string screen = Path.Combine(e.Target, "screen.mp4");
            seconds = Recorder.FinalizeFile(e.Temp, screen);
            if (seconds <= 0) seconds = MediaFile.Duration(screen);
            project.ScreenFile = "screen.mp4";
        }
        project.Duration = seconds; project.Complete = true;
        project.Edit.Segments = [new Segment(0, seconds)]; project.Save(); End(e.Temp);
        AppLog.Write("Recovered project " + project.Name); return e.Target;
    }
}
