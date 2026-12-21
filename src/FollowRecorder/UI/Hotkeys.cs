using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace FollowRecorder.UI;

/// <summary>System-wide shortcuts. They work while any other program is in front.</summary>
sealed class Hotkeys : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    private readonly HwndSource window = new(new HwndSourceParameters("FollowRecorder.Hotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
    private readonly List<int> active = [];
    public event Action<Command>? Pressed;
    /// <summary>Shortcuts another program already owns.</summary>
    public List<Command> Refused { get; } = [];

    public Hotkeys() => window.AddHook(Hook);

    public void Register(IReadOnlyDictionary<Command, Hotkey> keys)
    {
        Clear();
        foreach (var (command, hotkey) in keys)
        {
            if (!hotkey.IsSet) continue;
            uint mods = (uint)hotkey.Modifiers | (command is Command.Bigger or Command.Smaller ? 0u : 0x4000u /* no repeat */);
            if (RegisterHotKey(window.Handle, (int)command + 1, mods, (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key))) active.Add((int)command + 1);
            else { Refused.Add(command); AppLog.Write($"Shortcut {hotkey} for {command} is used by another program."); }
        }
    }
    public void Clear() { foreach (int id in active) UnregisterHotKey(window.Handle, id); active.Clear(); Refused.Clear(); }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == 0x0312) { handled = true; Pressed?.Invoke((Command)((int)w - 1)); }
        return IntPtr.Zero;
    }
    public void Dispose() { Clear(); window.Dispose(); }
}
