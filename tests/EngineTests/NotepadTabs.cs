// Notepad in Windows 11 keeps its tabs for next time. The tests open their own files in it, and must not leave them behind.
using System.Diagnostics;
using System.Text;

namespace EngineTests;

static class NotepadTabs
{
    /// <summary>After Notepad has closed: forget the tabs of files inside this folder, and nothing else.</summary>
    public static void Forget(string folder)
    {
        for (int i = 0; i < 50 && Process.GetProcessesByName("Notepad").Length > 0; i++) Thread.Sleep(100);
        if (Process.GetProcessesByName("Notepad").Length > 0) { Console.WriteLine("Notepad is still open: its tabs are left as they are"); return; }
        var state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "Microsoft.WindowsNotepad_8wekyb3d8bbwe", "LocalState");
        var tabs = Path.Combine(state, "TabState"); if (!Directory.Exists(tabs)) return;
        string mine = Path.GetFullPath(folder).TrimEnd('\\');
        foreach (var file in Directory.GetFiles(tabs, "*.bin"))
        {
            var name = Path.GetFileName(file); if (name.Count(c => c == '.') != 1) continue; // the .0.bin and .1.bin files belong to a tab
            var bytes = File.ReadAllBytes(file); var text = Encoding.Unicode.GetString(bytes, 1, bytes.Length - 1) + Encoding.Unicode.GetString(bytes);
            if (!text.Contains(mine, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var part in Directory.GetFiles(tabs, Path.GetFileNameWithoutExtension(name) + "*")) File.Delete(part);
            Console.WriteLine("forgot the Notepad tab of a test file");
        }
        // With no tabs left, the remembered window holds nothing either.
        var windows = Path.Combine(state, "WindowState");
        if (Directory.GetFiles(tabs).Length == 0 && Directory.Exists(windows)) foreach (var f in Directory.GetFiles(windows)) File.Delete(f);
    }
}
