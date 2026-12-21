// Recording one program: other windows are hidden, and the recording waits while the program is minimized.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using FollowCore;
using FollowRecorder;
using FollowRecorder.Engine;

namespace EngineTests;

static class AppTests
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    static int failed;
    /// <summary>Above every other window without taking the keyboard: a program in the background may not take the focus.</summary>
    static void ToTop(IntPtr h) { SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x13); SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, 0x13); SetForegroundWindow(h); }
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failed++; }

    public static int Run(string dir)
    {
        var monitor = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        if (Process.GetProcessesByName("Notepad").Length > 0) { Console.WriteLine("Notepad is already open: close it first"); return 2; }
        var file = Path.Combine(dir, "Follow Recorder test.txt");
        File.WriteAllText(file, string.Join("\r\n", Enumerable.Range(1, 40).Select(i => $"Line {i}: the quick brown fox jumps over the lazy dog. 0123456789")));
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{file}\"") { UseShellExecute = true });
        OpenWindow? note = null;
        for (int i = 0; i < 50 && note == null; i++) { Thread.Sleep(200); note = WindowList.Open().FirstOrDefault(o => o.Title.Contains("Follow Recorder test")); }
        Check(note != null, "Notepad opened"); if (note == null) return 1;
        var cover = default(Process);
        try
        {
            SetWindowPos(note.Handle, IntPtr.Zero, monitor.X + 100, monitor.Y + 100, 1000, 700, 0x40); ToTop(note.Handle); Thread.Sleep(600);
            // Another program's window on top of part of Notepad.
            cover = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -WindowStyle Hidden -Command \"Add-Type -AssemblyName System.Windows.Forms; " +
                "$f = New-Object System.Windows.Forms.Form; $f.FormBorderStyle = 'None'; $f.StartPosition = 'Manual'; $f.Text = 'FR cover'; " +
                $"$f.Bounds = New-Object System.Drawing.Rectangle({monitor.X + 600},{monitor.Y + 400},420,260); $f.BackColor = [System.Drawing.Color]::Magenta; $f.TopMost = $true; $f.ShowInTaskbar = $false; " +
                "$t = New-Object System.Windows.Forms.Timer; $t.Interval = 40000; $t.Add_Tick({ $f.Close() }); $t.Start(); [void]$f.ShowDialog()\"") { UseShellExecute = false, CreateNoWindow = true })!;
            IntPtr coverWindow = IntPtr.Zero;
            for (int i = 0; i < 60 && coverWindow == IntPtr.Zero; i++) { Thread.Sleep(200); coverWindow = WindowList.TopToBottom().FirstOrDefault(h => WindowList.Title(h) == "FR cover" && WindowList.OnScreen(h)); }
            Check(coverWindow != IntPtr.Zero, "a window of another program covers part of Notepad"); if (coverWindow == IntPtr.Zero) return 1;
            var noteRect = WindowList.Bounds(note.Handle); var coverRect = WindowList.Bounds(coverWindow);
            Console.WriteLine($"Notepad {noteRect.X},{noteRect.Y} {noteRect.W}x{noteRect.H}; cover {coverRect.X},{coverRect.Y} {coverRect.W}x{coverRect.H}");

            var source = new AppSource(note.Exe, note.AppName, note.Handle, false);
            var view = new AppMask(source, monitor).Measure();
            foreach (var hw in WindowList.TopToBottom())
            {
                if (!WindowList.OnScreen(hw)) continue; var r = WindowList.Bounds(hw); if (r.W * r.H < 1) continue;
                Console.WriteLine($"  {hw:X} pid {WindowList.ProcessOf(hw)} {Path.GetFileName(WindowList.PathOf(WindowList.ProcessOf(hw)))} [{WindowList.ClassOf(hw)}] {r.X},{r.Y} {r.W}x{r.H}{(hw == note.Handle ? "  <= chosen" : "")}");
                if (hw == note.Handle) break;
            }
            Console.WriteLine("  Notepad processes: " + string.Join(",", Process.GetProcessesByName(note.Exe).Select(p => p.Id)) + " window pid " + WindowList.ProcessOf(note.Handle) + " exe " + note.Exe);
            double expected = noteRect.W * noteRect.H - Regions.Area([Regions.Intersect(noteRect, coverRect)]);
            Check(Math.Abs(Regions.Area(view.Visible) - expected) < 2, $"visible part of Notepad measured: {Regions.Area(view.Visible):0} of {expected:0} px");

            foreach (var (style, minimize, mode) in new[] { (HideStyle.Black, true, RecordMode.Video), (HideStyle.Blur, false, RecordMode.Video), (HideStyle.Dim, false, RecordMode.Project) })
            {
                string target = Path.Combine(dir, $"app-{style}" + (mode == RecordMode.Project ? RecordingProject.Extension : ".mp4")); if (Directory.Exists(target)) Directory.Delete(target, true); else File.Delete(target);
                var (w, h) = VideoFormats.FullScreenOutput(monitor.Width, monitor.Height, 1080);
                using var rec = new Recorder(new RecorderOptions
                {
                    Mode = mode, Target = target, Monitor = monitor, Aspect = new(monitor.Width, monitor.Height), Output = new Size(w, h), Follow = false, Fps = 30, UseMicrophone = false, UseSystem = false,
                    App = source, Hide = style, Away = AwayAction.Pause
                });
                rec.Prepare(); using var stop = new CancellationTokenSource(); RecordingResult? result = null; Exception? error = null;
                var runner = new Thread(() => { try { result = rec.Run(stop.Token); } catch (Exception e) { error = e; } }); runner.Start();
                var watch = Stopwatch.StartNew(); bool sawWaiting = false;
                while (watch.Elapsed.TotalSeconds < (minimize ? 7 : 3))
                {
                    Thread.Sleep(50); double t = watch.Elapsed.TotalSeconds;
                    if (minimize && t is > 3 and < 3.2 && !WindowList.Minimized(note.Handle)) ShowWindow(note.Handle, 6);
                    if (minimize && t > 4.2 && t < 5) sawWaiting |= rec.WaitingForApp;
                    if (minimize && t > 5 && WindowList.Minimized(note.Handle)) { ShowWindow(note.Handle, 9); ToTop(note.Handle); SetWindowPos(coverWindow, new IntPtr(-1), 0, 0, 0, 0, 0x13); }
                }
                stop.Cancel(); runner.Join(40000);
                Check(error == null && result != null, $"{style}: saved {error}"); if (result == null) continue;
                Console.WriteLine($"{style}: {result.Duration:0.00} s, frames {result.Frames}, dropped {result.Dropped}");
                if (minimize)
                {
                    Check(sawWaiting, "the recording waits while Notepad is minimized");
                    Check(result.Duration is > 4.2 and < 5.9, $"minimized time is left out of the video ({result.Duration:0.00} s of 7 s)");
                }
                var frame = Path.Combine(dir, $"app-{style}.png"); if (mode == RecordMode.Project) target = Directory.GetFiles(target, "*.mp4").OrderByDescending(f => new FileInfo(f).Length).First();
                Process.Start(new ProcessStartInfo("ffmpeg", $"-v error -y -ss 1.5 -i \"{target}\" -frames:v 1 \"{frame}\"") { UseShellExecute = false })!.WaitForExit();
                if (!File.Exists(frame)) { Check(false, $"{style}: a picture from 1.5 s"); continue; }
                using var picture = new Bitmap(frame); double k = picture.Width / (double)monitor.Width;
                Color At(double x, double y) => picture.GetPixel((int)(x * k), (int)(y * k));
                static bool Magenta(Color c) => c.R > 200 && c.G < 80 && c.B > 200;
                var underCover = At(coverRect.X + coverRect.W / 2 - monitor.X, coverRect.Y + coverRect.H / 2 - monitor.Y);
                Check(!Magenta(underCover), $"{style}: the other window is not in the video (centre {underCover})");
                if (style == HideStyle.Black)
                {
                    var outside = At(monitor.Width - 40, monitor.Height - 40);
                    Check(outside.R < 30 && outside.G < 30 && outside.B < 35, $"{style}: the screen outside Notepad is hidden ({outside})");
                    var cornerOfCover = At(coverRect.X + 8 - monitor.X, coverRect.Y + 8 - monitor.Y);
                    Check(cornerOfCover.R < 30 && cornerOfCover.B < 35, $"{style}: the covered part is hidden right up to its edge ({cornerOfCover})");
                }
                // Notepad's text shows: many different shades along a line across the text.
                var shades = new HashSet<int>(); double y0 = noteRect.Y + 200 - monitor.Y;
                for (int x = 0; x < 380; x += 2) { var c = At(noteRect.X + 20 + x - monitor.X, y0); shades.Add(c.R / 16 * 256 + c.G / 16 * 16 + c.B / 16); }
                for (int y = 0; y < 60; y += 3) { var c = At(noteRect.X + 120 - monitor.X, y0 + y); shades.Add(c.R / 16 * 256 + c.G / 16 * 16 + c.B / 16); }
                Check(shades.Count >= 2, $"{style}: Notepad itself is in the video ({shades.Count} shades)");
            }
        }
        finally
        {
            try { cover?.Kill(); } catch { }
            try { Process.GetProcessById(WindowList.ProcessOf(note.Handle)).CloseMainWindow(); } catch { }
            NotepadTabs.Forget(dir);
        }
        Console.WriteLine(failed == 0 ? "APP: ALL PASS" : $"APP: {failed} FAILED"); return failed;
    }
}
