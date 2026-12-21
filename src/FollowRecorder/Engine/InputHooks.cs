using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;

namespace FollowRecorder.Engine;

/// <summary>
/// Global mouse and keyboard hooks. Windows delivers low-level hook events through the message loop
/// of the thread that installed them and delays the whole system's mouse while it waits, so they get
/// a dedicated thread that does nothing else. Only shortcuts are reported, never typed text.
/// </summary>
sealed class InputHooks : IDisposable
{
    public readonly record struct Click(double T, Point Position, bool Right);
    public readonly record struct Key(double T, string Label);
    public ConcurrentQueue<Click> Clicks { get; } = new();
    public ConcurrentQueue<Key> Keys { get; } = new();

    private readonly RecordingClock clock; private readonly bool wantKeys;
    private readonly Thread thread; private uint threadId; private readonly ManualResetEventSlim ready = new();
    private HookProc? mouse, keyboard; private IntPtr mouseHook, keyboardHook;
    private static readonly uint Self = (uint)Environment.ProcessId;

    private delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg m, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Msg m, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public Point P; public uint Private; }

    public InputHooks(RecordingClock clock, bool wantKeys)
    {
        (this.clock, this.wantKeys) = (clock, wantKeys);
        thread = new Thread(Loop) { IsBackground = true, Name = "FollowRecorder.Hooks", Priority = ThreadPriority.Highest };
        thread.Start(); ready.Wait(2000);
    }

    private void Loop()
    {
        threadId = GetCurrentThreadId(); PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // creates the message queue
        mouse = OnMouse; mouseHook = SetWindowsHookEx(14, mouse, GetModuleHandle(null), 0);
        if (wantKeys) { keyboard = OnKey; keyboardHook = SetWindowsHookEx(13, keyboard, GetModuleHandle(null), 0); }
        if (mouseHook == IntPtr.Zero) AppLog.Write("Mouse hook could not be installed; click effects are off.");
        ready.Set();
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        if (mouseHook != IntPtr.Zero) UnhookWindowsHookEx(mouseHook);
        if (keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(keyboardHook);
    }

    private IntPtr OnMouse(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && (int)w is 0x0201 or 0x0204 && clock.Running)
        {
            var p = Marshal.PtrToStructure<Point>(l);
            GetWindowThreadProcessId(WindowFromPoint(p), out uint owner);
            if (owner != Self) Clicks.Enqueue(new Click(clock.Seconds, p, (int)w == 0x0204)); // our own control bar is not part of the lesson
        }
        return CallNextHookEx(mouseHook, code, w, l);
    }

    private IntPtr OnKey(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && (int)w is 0x0100 or 0x0104 && clock.Running && Label(Marshal.ReadInt32(l)) is { } label) Keys.Enqueue(new Key(clock.Seconds, label));
        return CallNextHookEx(keyboardHook, code, w, l);
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
    private static string? Label(int vk) => LabelFor(vk, Down(0x11), Down(0x12), Down(0x10), Down(0x5B) || Down(0x5C), Down(0xA5));

    /// <summary>Name of a shortcut, or null for modifiers alone and anything that could be typed text.</summary>
    internal static string? LabelFor(int vk, bool ctrl, bool alt, bool shift, bool win, bool rightAlt)
    {
        bool printable = vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A;
        string? key = vk switch
        {
            >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
            0x0D => "Enter", 0x1B => "Esc", 0x09 => "Tab", 0x2E => "Delete", 0x2D => "Insert", 0x24 => "Home", 0x23 => "End", 0x21 => "PgUp", 0x22 => "PgDn",
            0x20 => "Space", 0x08 => "Backspace", 0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓",
            0xBB => "+", 0xBD => "-", 0x6B => "+", 0x6D => "-",
            _ => printable ? ((char)vk).ToString() : null
        };
        if (key == null) return null;
        bool modified = ctrl || alt || win;
        bool typing = printable || vk is 0x20 or 0x08 or 0xBB or 0xBD or 0x6B or 0x6D or >= 0x25 and <= 0x28;
        if (typing && !modified) return null;
        if (typing && ctrl && rightAlt) return null; // AltGr is how many layouts type ordinary characters
        return string.Join(" + ", new[] { ctrl ? "Ctrl" : null, win ? "Win" : null, alt ? "Alt" : null, shift && (modified || !typing) ? "Shift" : null, key }.Where(x => x != null));
    }

    public void Dispose() { if (threadId != 0) PostThreadMessage(threadId, 0x0012, IntPtr.Zero, IntPtr.Zero); thread.Join(1000); ready.Dispose(); }
}
