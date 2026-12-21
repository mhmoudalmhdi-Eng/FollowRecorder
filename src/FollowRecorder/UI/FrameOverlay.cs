using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FollowCore;

namespace FollowRecorder.UI;

/// <summary>
/// The on-screen rectangle that shows exactly what is being recorded. It is
/// only there during a recording, lets every click through and follows the
/// capture frame.
/// The visible border sits OUTSIDE the recorded rectangle, and the window is
/// also excluded from capture where Windows supports it, so the border never
/// appears in the video.
/// </summary>
sealed class FrameOverlay : Form
{
    private const int Border = 4;    // border thickness, drawn outside the crop

    private AspectRatio aspect = new(9, 16);
    private bool excludedFromCapture;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    public FrameOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0, 120, 215);
        DoubleBuffered = true;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW: keep out of Alt+Tab
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE: never steal focus
            cp.ExStyle |= 0x20 | 0x80000; // WS_EX_TRANSPARENT | WS_EX_LAYERED: clicks go through
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    private bool safeZones;
    /// <summary>Show where Reels, TikTok and Shorts put their own buttons and text. Only drawn when Windows hides the frame from the recording.</summary>
    public bool SafeZones { get => safeZones; set { if (safeZones == value) return; safeZones = value; if (IsHandleCreated) { UpdateRegion(); Invalidate(); } } }

    /// <summary>Part of a vertical video that apps never cover: 14% top, 35% bottom, 6% sides.</summary>
    public static RectangleF SafeArea(RectangleF v) => new(v.X + v.Width * 0.06f, v.Y + v.Height * 0.14f, v.Width * 0.88f, v.Height * 0.51f);

    private IEnumerable<Rectangle> SafeLines()
    {
        if (!safeZones || !excludedFromCapture || aspect.Value > 0.8) yield break;
        var a = Rectangle.Round(SafeArea(new RectangleF(Border, Border, Width - Border * 2, Height - Border * 2)));
        for (int x = a.Left; x < a.Right; x += 14) { int w = Math.Min(8, a.Right - x); yield return new Rectangle(x, a.Top, w, 2); yield return new Rectangle(x, a.Bottom - 2, w, 2); }
        for (int y = a.Top; y < a.Bottom; y += 14) { int h = Math.Min(8, a.Bottom - y); yield return new Rectangle(a.Left, y, 2, h); yield return new Rectangle(a.Right - 2, y, 2, h); }
    }

    public AspectRatio Aspect { set => aspect = value; }

    public void SetCropRectangle(Rectangle crop)
    {
        var bounds = Rectangle.Inflate(crop, Border, Border);
        if (Bounds == bounds) return;
        // 3.3.2: a pure move only moves the window. The hollow-out Region is relative to the window, so it stays
        // valid; rebuilding it (and repainting) on every tick caused flicker, tearing and garbage-collector load.
        bool resized = Size != bounds.Size;
        Bounds = bounds;
        if (resized) { UpdateRegion(); Invalidate(); }
    }

    /// <summary>Returns false when Windows cannot keep the frame out of the recording; it must then stay hidden.</summary>
    public bool HideFromRecording() { _ = Handle; excludedFromCapture = VerifyExcludedFromCapture(); return excludedFromCapture; }

    /// <summary>
    /// Ask Windows to exclude this window from capture, then read the setting
    /// back to prove it stuck (idea taken from the Instinct build). The border
    /// also sits outside the recorded rectangle, so this is belt and braces.
    /// </summary>
    private bool VerifyExcludedFromCapture()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return false;
        return SetWindowDisplayAffinity(Handle, 0x11) // WDA_EXCLUDEFROMCAPTURE
            && GetWindowDisplayAffinity(Handle, out uint active) && active == 0x11;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SetLayeredWindowAttributes(Handle, 0, 255, 2); } // a layered window is invisible until it has an opacity
    protected override void OnShown(EventArgs e) { base.OnShown(e); HideFromRecording(); }

    private void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = new GraphicsPath();
        path.AddRectangle(new Rectangle(0, 0, Width, Height));
        var region = new Region(path);
        // Hollow out the middle so the desktop shows through and clicks pass.
        region.Exclude(new Rectangle(Border, Border, Width - Border * 2, Height - Border * 2));
        foreach (var line in SafeLines()) region.Union(line);
        var old = Region;
        Region = region;
        old?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using var guide = new SolidBrush(Color.FromArgb(255, 200, 40)); foreach (var line in SafeLines()) g.FillRectangle(guide, line);
    }
}
