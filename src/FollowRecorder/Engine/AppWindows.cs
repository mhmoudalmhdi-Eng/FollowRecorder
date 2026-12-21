using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using FollowCore;

namespace FollowRecorder.Engine;

/// <summary>How the parts of the screen that do not belong to the chosen program look in the video.</summary>
enum HideStyle { Blur, Dim, Black }
/// <summary>What happens while the chosen program is minimized or completely covered.</summary>
enum AwayAction { Pause, Hide }

/// <summary>The program to record: all its windows, or only one window and what belongs to it.</summary>
sealed record AppSource(string Exe, string Name, IntPtr Window, bool OnlyWindow);

/// <summary>A window that can be chosen as the thing to record.</summary>
sealed record OpenWindow(IntPtr Handle, string Title, string Exe, string AppName, string? Path, bool Minimized);

/// <summary>Where the chosen program can be seen right now, in monitor pixels.</summary>
sealed record AppView(List<RectD> Visible, RectD Bounds, bool Foreground)
{
    public static readonly AppView Nothing = new([], default, false);
    /// <summary>Minimized, closed or covered by other windows.</summary>
    public bool Away => Regions.Area(Visible) < 4000;
}

/// <summary>Reads the windows on the screen from Windows itself.</summary>
static class WindowList
{
    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }

    private const int ExStyle = -20, Style = -16;
    private const long Transparent = 0x20, Layered = 0x80000, ToolWindow = 0x80, AppWindow = 0x40000, NoActivate = 0x08000000, Caption = 0xC00000;
    private static readonly int Me = Environment.ProcessId;

    /// <summary>Every window from the top of the screen down (EnumWindows keeps that order).</summary>
    public static List<IntPtr> TopToBottom()
    {
        var all = new List<IntPtr>(256); EnumWindows((h, _) => { all.Add(h); return true; }, IntPtr.Zero); return all;
    }

    public static int ProcessOf(IntPtr hwnd) { GetWindowThreadProcessId(hwnd, out uint pid); return (int)pid; }
    public static int ForegroundProcess() => ProcessOf(GetForegroundWindow());
    public static bool Minimized(IntPtr hwnd) => IsIconic(hwnd);

    private static bool Cloaked(IntPtr hwnd) => DwmGetWindowAttribute(hwnd, 14, out int cloaked, 4) == 0 && cloaked != 0;

    /// <summary>The window as it is drawn, without its invisible resize border and shadow.</summary>
    public static RectD Bounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, 9, out Rect r, Marshal.SizeOf<Rect>()) != 0 && !GetWindowRect(hwnd, out r)) return default;
        return new RectD(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>Shown, not minimized and really painted on the screen.</summary>
    public static bool OnScreen(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || Cloaked(hwnd)) return false;
        long ex = GetLong(hwnd, ExStyle).ToInt64();
        return (ex & (Transparent | Layered)) != (Transparent | Layered); // click-through overlays cover nothing
    }

    public static string Title(IntPtr hwnd)
    {
        int n = GetWindowTextLengthW(hwnd); if (n <= 0) return "";
        var b = new StringBuilder(n + 1); GetWindowTextW(hwnd, b, b.Capacity); return b.ToString();
    }

    public static string ClassOf(IntPtr hwnd) { var b = new StringBuilder(64); GetClassNameW(hwnd, b, b.Capacity); return b.ToString(); }

    /// <summary>The window that owns this one in the end (a dialog belongs to its main window).</summary>
    public static IntPtr RootOwner(IntPtr hwnd) => GetAncestor(hwnd, 3);
    public static IntPtr Owner(IntPtr hwnd) => GetWindow(hwnd, 4);
    public static bool HasCaption(IntPtr hwnd) => (GetLong(hwnd, Style).ToInt64() & Caption) == Caption;

    /// <summary>Full path of a program, also for programs started as administrator.</summary>
    public static string? PathOf(int pid)
    {
        var h = OpenProcess(0x1000, false, (uint)pid); if (h == IntPtr.Zero) return null;
        try { var b = new StringBuilder(1024); int size = b.Capacity; return QueryFullProcessImageNameW(h, 0, b, ref size) ? b.ToString(0, size) : null; }
        finally { CloseHandle(h); }
    }

    /// <summary>The name people know a program by: "Microsoft Excel", "Paint", "Notepad".</summary>
    public static string NameOf(string? path, string exe, string title = "")
    {
        try
        {
            if (path != null && FileVersionInfo.GetVersionInfo(path) is { } v && v.FileDescription?.Trim() is { Length: > 0 } d && !d.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return d;
        }
        catch { }
        // Some programs only describe themselves as "notepad.exe": their windows end with the name instead ("file.txt - Notepad").
        int dash = title.LastIndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && title[(dash + 3)..].Trim() is { Length: >= 2 and <= 30 } end && !end.Contains('[')) return end;
        return exe.Length > 0 ? char.ToUpperInvariant(exe[0]) + exe[1..] : exe;
    }

    /// <summary>Windows that the task switcher (Alt+Tab) would show, without this program's own.</summary>
    public static List<OpenWindow> Open()
    {
        var list = new List<OpenWindow>(); var names = new Dictionary<int, (string Exe, string? Path, string Name)>();
        foreach (var h in TopToBottom())
        {
            if (!IsWindowVisible(h) || Cloaked(h) || Owner(h) != IntPtr.Zero) continue;
            long ex = GetLong(h, ExStyle).ToInt64(); if ((ex & ToolWindow) != 0 && (ex & AppWindow) == 0) continue;
            if ((ex & NoActivate) != 0 && (ex & AppWindow) == 0) continue;
            string title = Title(h); if (title.Length == 0) continue;
            int pid = ProcessOf(h); if (pid == Me) continue;
            if (!names.TryGetValue(pid, out var n))
            {
                var path = PathOf(pid); var exe = path != null ? Path.GetFileNameWithoutExtension(path) : "";
                names[pid] = n = (exe, path, NameOf(path, exe, title));
            }
            if (n.Exe.Length == 0 || n.Exe.Equals("explorer", StringComparison.OrdinalIgnoreCase) && ClassOf(h) is "Progman" or "Shell_TrayWnd") continue;
            if (n.Exe.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) || Bounds(h).IsEmpty()) continue;
            list.Add(new OpenWindow(h, title, n.Exe, n.Name, n.Path, IsIconic(h)));
        }
        return list;
    }

    /// <summary>A picture of a window even when other windows cover it. Null when Windows cannot draw it.</summary>
    public static Bitmap? Picture(IntPtr hwnd)
    {
        try
        {
            if (IsIconic(hwnd)) return null;
            var r = Bounds(hwnd); if (r.W < 8 || r.H < 8 || r.W > 16000 || r.H > 16000) return null;
            GetWindowRect(hwnd, out var whole);
            var full = new Bitmap(whole.Right - whole.Left, whole.Bottom - whole.Top);
            using (var g = Graphics.FromImage(full)) { var dc = g.GetHdc(); try { if (!PrintWindow(hwnd, dc, 2)) { full.Dispose(); return null; } } finally { g.ReleaseHdc(dc); } }
            // Cut off the invisible border around the window.
            var inner = new Rectangle((int)r.X - whole.Left, (int)r.Y - whole.Top, (int)r.W, (int)r.H); inner.Intersect(new Rectangle(0, 0, full.Width, full.Height));
            if (inner.Width < 8 || inner.Height < 8 || inner.Size == full.Size) return full;
            using (full) return full.Clone(inner, full.PixelFormat);
        }
        catch (Exception e) { AppLog.Write("Window picture: " + e.Message); return null; }
    }

    /// <summary>A window of this program to record, preferring the one chosen last time.</summary>
    public static IntPtr Find(string exe, IntPtr preferred)
    {
        if (preferred != IntPtr.Zero && IsWindow(preferred) && PathOf(ProcessOf(preferred)) is { } p && Path.GetFileNameWithoutExtension(p).Equals(exe, StringComparison.OrdinalIgnoreCase)) return preferred;
        return Open().Where(w => w.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)).OrderBy(w => w.Minimized).Select(w => w.Handle).FirstOrDefault();
    }
}

/// <summary>
/// Works out, many times a second, which parts of one monitor show the chosen program.
/// The program's dialogs, menus and tooltips are part of it; any other window on top is not.
/// </summary>
sealed class AppMask(AppSource source, Rectangle monitor)
{
    private HashSet<int> pids = []; private long pidsAt; private bool known;
    private readonly RectD screen = new(0, 0, monitor.Width, monitor.Height);

    private void RefreshProcesses()
    {
        // New processes of the program (a second Excel, a helper that shows a dialog) are found every two seconds.
        if (known && Environment.TickCount64 - pidsAt < 2000) return; pidsAt = Environment.TickCount64; known = true;
        var found = new HashSet<int>();
        try { foreach (var p in Process.GetProcessesByName(source.Exe)) using (p) found.Add(p.Id); } catch { }
        if (WindowList.IsWindow(source.Window)) found.Add(WindowList.ProcessOf(source.Window));
        pids = found;
    }

    private bool Belongs(IntPtr hwnd, int pid)
    {
        if (!pids.Contains(pid)) return false;
        if (!source.OnlyWindow) return true;
        // Only one window: what it owns (dialogs), and the program's own menus and tooltips.
        return WindowList.RootOwner(hwnd) == source.Window || hwnd == source.Window || WindowList.Owner(hwnd) == IntPtr.Zero && !WindowList.HasCaption(hwnd);
    }

    public AppView Measure()
    {
        RefreshProcesses();
        var stack = new List<(RectD, bool)>(64); RectD bounds = default; double biggest = 0; int me = Environment.ProcessId;
        foreach (var h in WindowList.TopToBottom())
        {
            if (!WindowList.OnScreen(h)) continue;
            int pid = WindowList.ProcessOf(h); if (pid == me) continue; // the frame, bar and drawing never cover anything
            var r = WindowList.Bounds(h); r = Regions.Intersect(new RectD(r.X - monitor.X, r.Y - monitor.Y, r.W, r.H), screen);
            if (r.IsEmpty()) continue;
            bool mine = Belongs(h, pid); stack.Add((r, mine));
            if (mine && WindowList.HasCaption(h) && (h == source.Window || r.W * r.H > biggest)) { if (h == source.Window) biggest = double.MaxValue; else biggest = r.W * r.H; bounds = r; }
        }
        return new AppView(Regions.Visible(stack), bounds, pids.Contains(WindowList.ForegroundProcess()));
    }
}
