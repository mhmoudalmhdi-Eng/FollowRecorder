using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FollowCore;
using Vortice.Direct2D1;

namespace FollowRecorder.Engine;

static class CursorApi
{
    [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public Point Position; }
    [StructLayout(LayoutKind.Sequential)] private struct IconInfo { public int IsIcon, X, Y; public IntPtr Mask, Color; }
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr cursor, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);

    /// <summary>Position in physical pixels and the handle of the visible cursor (zero when hidden).</summary>
    public static (Point Position, IntPtr Handle) Current()
    {
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (GetCursorInfo(ref info)) return (info.Position, (info.Flags & 1) != 0 ? info.Cursor : IntPtr.Zero);
        GetCursorPos(out var p); return (p, IntPtr.Zero);
    }

    /// <summary>
    /// The cursor as a bitmap with real transparency. Drawn once on black and once on white: the
    /// difference is the opacity. Inverting cursors (the text I-beam) become dark with a light edge.
    /// </summary>
    public static (Bitmap Image, int HotX, int HotY)? Render(IntPtr cursor)
    {
        if (cursor == IntPtr.Zero || !GetIconInfo(cursor, out var info)) return null;
        int w = 32, h = 32;
        try
        {
            if (info.Color != IntPtr.Zero) { using var c = Image.FromHbitmap(info.Color); w = c.Width; h = c.Height; }
            else if (info.Mask != IntPtr.Zero) { using var m = Image.FromHbitmap(info.Mask); w = m.Width; h = m.Height / 2; }
        }
        catch (ExternalException) { return null; }
        finally
        {
            if (info.Mask != IntPtr.Zero) DeleteObject(info.Mask);
            if (info.Color != IntPtr.Zero) DeleteObject(info.Color);
        }
        byte[] Draw(Color back)
        {
            using var b = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(b)) { g.Clear(back); var dc = g.GetHdc(); DrawIconEx(dc, 0, 0, cursor, w, h, 0, IntPtr.Zero, 3); g.ReleaseHdc(dc); }
            return Pixels(b);
        }
        byte[] black = Draw(Color.Black), white = Draw(Color.White), output = new byte[w * h * 4];
        var inverted = new bool[w * h]; bool any = false;
        for (int i = 0; i < w * h; i++)
        {
            int p = i * 4, diff = Math.Max(white[p] - black[p], Math.Max(white[p + 1] - black[p + 1], white[p + 2] - black[p + 2]));
            if (diff < -40) { inverted[i] = true; any = true; output[p] = output[p + 1] = output[p + 2] = 20; output[p + 3] = 255; continue; }
            int alpha = Math.Clamp(255 - diff, 0, 255);
            if (alpha < 3) continue;
            for (int c = 0; c < 3; c++) output[p + c] = (byte)Math.Min(255, black[p + c] * 255 / alpha);
            output[p + 3] = (byte)alpha;
        }
        if (any)
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int i = y * w + x; if (inverted[i] || output[i * 4 + 3] > 0) continue;
                bool edge = false;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                    if (x + dx >= 0 && x + dx < w && y + dy >= 0 && y + dy < h) edge |= inverted[(y + dy) * w + x + dx];
                if (edge) { output[i * 4] = output[i * 4 + 1] = output[i * 4 + 2] = 255; output[i * 4 + 3] = 210; }
            }
        var image = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(output, 0, data.Scan0, output.Length); image.UnlockBits(data);
        return (image, info.X, info.Y);
    }

    private static byte[] Pixels(Bitmap b)
    {
        var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, b.PixelFormat);
        var bytes = new byte[b.Width * b.Height * 4]; Marshal.Copy(data.Scan0, bytes, 0, bytes.Length); b.UnlockBits(data); return bytes;
    }
}

sealed record CursorImage(ID2D1Bitmap Bitmap, int HotX, int HotY, int Width, int Height);

/// <summary>Cursor shapes seen so far; each distinct picture is stored once.</summary>
sealed class CursorLibrary(Gpu? gpu, string? saveFolder) : IDisposable
{
    private readonly Dictionary<IntPtr, (int Id, long Checked)> handles = [];
    private readonly Dictionary<string, int> hashes = [];
    private readonly Dictionary<int, CursorImage> images = [];
    private readonly object gate = new();
    public List<CursorShapeInfo> Shapes { get; } = [];

    /// <summary>Shape id for a cursor handle, -1 when hidden.</summary>
    public int IdOf(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return -1;
        lock (gate)
        {
            // Applications reuse handle values, so look again from time to time.
            long now = Environment.TickCount64;
            if (handles.TryGetValue(handle, out var known) && now - known.Checked < 2000) return known.Id;
            int id = known.Checked == 0 ? -1 : known.Id;
            if (CursorApi.Render(handle) is { } shape)
                using (shape.Image)
                {
                    using var png = new MemoryStream(); shape.Image.Save(png, ImageFormat.Png);
                    string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png.ToArray())) + shape.HotX + "," + shape.HotY;
                    if (!hashes.TryGetValue(hash, out id))
                    {
                        id = hashes.Count; hashes[hash] = id;
                        if (saveFolder != null)
                        {
                            Directory.CreateDirectory(Path.Combine(saveFolder, "cursors"));
                            string file = $"cursors/{id}.png"; File.WriteAllBytes(Path.Combine(saveFolder, file), png.ToArray());
                            Shapes.Add(new CursorShapeInfo(id, file, shape.HotX, shape.HotY));
                        }
                        if (gpu != null) images[id] = Upload(gpu, shape.Image, shape.HotX, shape.HotY);
                    }
                }
            handles[handle] = (id, now);
            return id;
        }
    }

    public CursorImage? Image(int id) { lock (gate) return images.GetValueOrDefault(id); }

    public void Load(RecordingProject project)
    {
        foreach (var s in project.CursorShapes)
            try { using var b = new Bitmap(project.PathOf(s.File)); images[s.Id] = Upload(gpu!, b, s.HotX, s.HotY); }
            catch (Exception e) { AppLog.Write($"Cursor {s.Id}: {e.Message}"); }
    }

    private static CursorImage Upload(Gpu gpu, Bitmap source, int hotX, int hotY)
    {
        using var pre = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(pre)) { g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; g.DrawImage(source, new Rectangle(0, 0, pre.Width, pre.Height)); }
        return new CursorImage(Compositor.Upload(gpu, pre), hotX, hotY, pre.Width, pre.Height);
    }

    public void Dispose() { foreach (var i in images.Values) i.Bitmap.Dispose(); images.Clear(); }
}
