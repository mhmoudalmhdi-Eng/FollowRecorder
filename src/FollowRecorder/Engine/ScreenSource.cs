using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FollowRecorder.Engine;

/// <summary>
/// The current picture of one monitor as a texture. Uses Desktop Duplication and reconnects by
/// itself after a UAC prompt, the lock screen, a resolution change or a full-screen game; while the
/// desktop is not accessible the last picture is held, so a recording never ends because of it.
/// </summary>
sealed class ScreenSource : IDisposable
{
    private readonly Gpu gpu;
    private readonly Rectangle monitor;
    private readonly bool allowDuplication;
    private readonly ID3D11Texture2D picture;
    private IDXGIOutputDuplication? duplication;
    private readonly Stopwatch sinceLost = new();
    private long nextRetry;
    private bool everDuplicated, gdi;
    private Bitmap? gdiBitmap;

    public ID2D1Bitmap1 Bitmap { get; }
    public ID3D11Texture2D Texture => picture;
    public bool HasPicture { get; private set; }
    public string Method => gdi ? "GDI" : "DXGI";
    public int Reconnects { get; private set; }

    public ScreenSource(Gpu gpu, Rectangle monitor, bool allowDuplication = true)
    {
        (this.gpu, this.monitor, this.allowDuplication) = (gpu, monitor, allowDuplication);
        picture = gpu.CreateTexture(monitor.Width, monitor.Height);
        Bitmap = gpu.Wrap(picture, false);
        gdi = !allowDuplication;
        if (allowDuplication && !Connect()) { sinceLost.Start(); }
    }

    private bool Connect()
    {
        try
        {
            using var device = gpu.Device.QueryInterface<IDXGIDevice>();
            using var adapter = device.GetAdapter();
            using var output = Gpu.FindOutput(adapter, monitor) ?? throw new InvalidOperationException("monitor is not on this adapter");
            using var output1 = output.QueryInterface<IDXGIOutput1>();
            duplication = output1.DuplicateOutput(gpu.Device);
            var mode = duplication.Description.ModeDescription;
            if (duplication.Description.Rotation is not (ModeRotation.Identity or ModeRotation.Unspecified) || mode.Width != monitor.Width || mode.Height != monitor.Height)
            {
                duplication.Dispose(); duplication = null;
                throw new NotSupportedException("rotated or resized display");
            }
            if (everDuplicated) { Reconnects++; AppLog.Write("Screen capture reconnected."); }
            else AppLog.Write($"DXGI capture on '{gpu.AdapterName}' {monitor.Width}x{monitor.Height}");
            everDuplicated = true; gdi = false; sinceLost.Reset();
            return true;
        }
        catch (Exception e)
        {
            if (!sinceLost.IsRunning) AppLog.Write("DXGI capture not available right now: " + e.Message);
            return false;
        }
    }

    /// <summary>
    /// Performance-counter time (raw QPC ticks) when the picture now in <see cref="Texture"/> was shown
    /// on the screen; 0 when unknown (GDI).
    /// </summary>
    public long LastPresentQpc { get; private set; }

    /// <summary>Fetch the newest desktop picture. Never throws for conditions that can heal.</summary>
    public void Update() => Update(0);

    /// <summary>
    /// Fetch the newest desktop picture, waiting up to <paramref name="timeoutMs"/> for the screen to change.
    /// Returns true when the picture changed (a mouse-only move is not a change: the cursor is kept apart).
    /// </summary>
    public bool Update(int timeoutMs)
    {
        if (duplication != null)
        {
            var result = duplication.AcquireNextFrame((uint)Math.Max(0, timeoutMs), out var info, out var resource);
            if (result.Code == unchecked((int)0x887A0027)) return false; // nothing changed
            if (result.Success && resource != null)
            {
                bool changed = false;
                using (resource)
                    if (info.LastPresentTime != 0 || !HasPicture)
                    {
                        using var texture = resource.QueryInterface<ID3D11Texture2D>();
                        using (gpu.Lock()) gpu.Context.CopyResource(picture, texture);
                        HasPicture = true; changed = true; LastPresentQpc = info.LastPresentTime;
                    }
                duplication.ReleaseFrame();
                return changed;
            }
            AppLog.Write($"Screen capture interrupted ({result.Code:X8}); reconnecting.");
            duplication.Dispose(); duplication = null;
            sinceLost.Restart(); nextRetry = 0;
        }
        if (allowDuplication && sinceLost.ElapsedMilliseconds >= nextRetry)
        {
            nextRetry = sinceLost.ElapsedMilliseconds + 250;
            if (Connect()) return Update(0) || true; // a new connection always brings a fresh picture
        }
        // Only fall back when duplication is really unavailable, not during a short secure-desktop switch.
        if (gdi || !HasPicture || sinceLost.ElapsedMilliseconds > 1500)
        {
            // GDI cannot tell what changed: wait like duplication would, then take a picture (the master skips identical ones).
            if (timeoutMs > 0) Thread.Sleep(Math.Min(timeoutMs, 16));
            CopyWithGdi(); LastPresentQpc = 0; return true;
        }
        if (timeoutMs > 0) Thread.Sleep(Math.Min(timeoutMs, 16));
        return false;
    }

    private void CopyWithGdi()
    {
        try
        {
            gdiBitmap ??= new Bitmap(monitor.Width, monitor.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(gdiBitmap)) g.CopyFromScreen(monitor.Location, Point.Empty, monitor.Size, CopyPixelOperation.SourceCopy);
            var data = gdiBitmap.LockBits(new Rectangle(Point.Empty, monitor.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { using (gpu.Lock()) gpu.Context.UpdateSubresource(picture, 0, null, data.Scan0, (uint)data.Stride, 0); }
            finally { gdiBitmap.UnlockBits(data); }
            if (!gdi) AppLog.Write("Using GDI capture.");
            gdi = true; HasPicture = true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException) { } // secure desktop: hold the last picture
    }

    public void Dispose() { duplication?.Dispose(); Bitmap.Dispose(); picture.Dispose(); gdiBitmap?.Dispose(); }
}
