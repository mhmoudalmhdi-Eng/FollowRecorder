using System.IO.Compression;
using System.Text;

namespace FollowRecorder;

/// <summary>Append-only log. Never throws: logging must not be able to break a recording.</summary>
static class AppLog
{
    private static readonly object Gate = new();
    public static string Folder { get; } = Environment.GetEnvironmentVariable("FOLLOWRECORDER_HOME") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FollowRecorder");
    public static string LogPath => Path.Combine(Folder, "logs", "followrecorder.log");
    public static bool Echo { get; set; }

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 2_000_000) File.Move(LogPath, LogPath + ".old", true);
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
                if (Echo) Console.WriteLine("  log: " + message);
            }
        }
        catch { }
    }

    /// <summary>Log and basic system facts. No recordings, no settings.</summary>
    public static void CreateProblemReport(string zipPath)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var file in new[] { LogPath, LogPath + ".old" })
            if (File.Exists(file)) zip.CreateEntryFromFile(file, Path.GetFileName(file));
        var info = new StringBuilder()
            .AppendLine($"Follow Recorder {App.Version}").AppendLine($"Windows {Environment.OSVersion.Version}")
            .AppendLine($"Processors {Environment.ProcessorCount}").AppendLine($".NET {Environment.Version}");
        foreach (var s in System.Windows.Forms.Screen.AllScreens) info.AppendLine($"Display {s.Bounds} primary={s.Primary}");
        using var writer = new StreamWriter(zip.CreateEntry("system-info.txt").Open());
        writer.Write(info);
    }
}
