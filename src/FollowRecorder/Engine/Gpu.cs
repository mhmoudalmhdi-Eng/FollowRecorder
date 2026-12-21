using System.Drawing;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace FollowRecorder.Engine;

/// <summary>
/// One Direct3D device shared by screen capture, drawing (Direct2D) and the
/// hardware encoder, so a frame never has to leave the graphics card.
/// </summary>
sealed class Gpu : IDisposable
{
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public ID2D1DeviceContext D2D { get; }
    public IDWriteFactory DWrite { get; }
    public IMFDXGIDeviceManager Manager { get; }
    public string AdapterName { get; }
    private readonly ID3D11Multithread threads;
    private readonly ID2D1Factory1 factory;
    private readonly ID2D1Device d2dDevice;

    private static readonly FeatureLevel[] Levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];

    private Gpu(IDXGIAdapter1? adapter)
    {
        MediaPlatform.Start();
        var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
        ID3D11Device? device; ID3D11DeviceContext? context;
        var result = D3D11.D3D11CreateDevice(adapter, adapter != null ? DriverType.Unknown : DriverType.Hardware, flags, Levels, out device, out context);
        if (result.Failure)
            result = D3D11.D3D11CreateDevice(adapter, adapter != null ? DriverType.Unknown : DriverType.Hardware, DeviceCreationFlags.BgraSupport, Levels, out device, out context);
        if (result.Failure) // no usable graphics card (remote session, VM): software renderer
            D3D11.D3D11CreateDevice((IDXGIAdapter?)null, DriverType.Warp, DeviceCreationFlags.BgraSupport, Levels, out device, out context).CheckError();
        Device = device!; Context = context!;
        threads = Context.QueryInterface<ID3D11Multithread>();
        threads.SetMultithreadProtected(true);
        using var dxgi = Device.QueryInterface<IDXGIDevice>();
        using (var used = dxgi.GetAdapter()) AdapterName = used.Description.Description.TrimEnd('\0');
        factory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.MultiThreaded);
        d2dDevice = factory.CreateDevice(dxgi);
        D2D = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        D2D.UnitMode = UnitMode.Pixels;
        DWrite = Vortice.DirectWrite.DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        Manager = MediaFactory.MFCreateDXGIDeviceManager();
        Manager.ResetDevice(Device).CheckError();
    }

    public static Gpu Default() => new(null);

    /// <summary>
    /// 4.0: the strongest graphics card (a laptop's discrete GPU rather than the integrated one), for work that
    /// does not touch the screen, such as export. Falls back to the default card.
    /// </summary>
    public static Gpu Fastest()
    {
        try
        {
            using var dxgi = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            using var six = dxgi.QueryInterfaceOrNull<IDXGIFactory6>();
            if (six != null && six.EnumAdapterByGpuPreference(0, GpuPreference.HighPerformance, out IDXGIAdapter1? adapter).Success && adapter != null)
                using (adapter)
                    if ((adapter.Description1.Flags & AdapterFlags.Software) == 0) return new Gpu(adapter);
        }
        catch (Exception e) { AppLog.Write("Fastest graphics card: " + e.Message); }
        return new Gpu(null);
    }

    /// <summary>The card that drives this monitor: the only one that may duplicate it.</summary>
    public static Gpu ForMonitor(Rectangle monitor)
    {
        using var dxgi = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; dxgi.EnumAdapters1(a, out var adapter).Success && adapter != null; a++)
            using (adapter)
                if (FindOutput(adapter, monitor) is { } output) { output.Dispose(); return new Gpu(adapter); }
        return new Gpu(null);
    }

    public static IDXGIOutput? FindOutput(IDXGIAdapter adapter, Rectangle monitor)
    {
        for (uint o = 0; adapter.EnumOutputs(o, out var output).Success && output != null; o++)
        {
            var r = output.Description.DesktopCoordinates;
            if (r.Left == monitor.X && r.Top == monitor.Y && r.Right - r.Left == monitor.Width && r.Bottom - r.Top == monitor.Height) return output;
            output.Dispose();
        }
        return null;
    }

    /// <summary>Exclusive use of the shared device context; Media Foundation honours the same lock.</summary>
    public Scope Lock() { threads.Enter(); return new Scope(threads); }
    public readonly struct Scope(ID3D11Multithread threads) : IDisposable { public void Dispose() => threads.Leave(); }

    public ID3D11Texture2D CreateTexture(int width, int height, BindFlags bind = BindFlags.RenderTarget | BindFlags.ShaderResource,
        ResourceUsage usage = ResourceUsage.Default, CpuAccessFlags cpu = CpuAccessFlags.None, Format format = Format.B8G8R8A8_UNorm) =>
        Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = format,
            SampleDescription = new SampleDescription(1, 0), Usage = usage, BindFlags = bind, CPUAccessFlags = cpu
        });

    public ID2D1Bitmap1 Wrap(ID3D11Texture2D texture, bool target)
    {
        using var surface = texture.QueryInterface<IDXGISurface>();
        return D2D.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(texture.Description.Format, target ? Vortice.DCommon.AlphaMode.Premultiplied : Vortice.DCommon.AlphaMode.Ignore),
            96, 96, target ? BitmapOptions.Target | BitmapOptions.CannotDraw : BitmapOptions.None));
    }

    public void Dispose()
    {
        Manager.Dispose(); DWrite.Dispose(); D2D.Dispose(); d2dDevice.Dispose(); factory.Dispose();
        threads.Dispose(); Context.Dispose(); Device.Dispose();
    }
}

static class MediaPlatform
{
    private static readonly object Gate = new();
    private static bool started;
    /// <summary>Media Foundation stays up for the life of the process; starting twice is harmless.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (started) return;
            var result = MediaFactory.MFStartup(false);
            if (result.Failure) throw new InvalidOperationException(Loc.T("Windows media components are missing. On Windows N editions install the \"Media Feature Pack\".", "مكونات الوسائط في ويندوز غير موجودة. في إصدارات Windows N ثبّت \"Media Feature Pack\"."));
            started = true;
        }
    }
}

/// <summary>
/// Reusable frame textures. A texture is free again only when the encoder has released every
/// reference to it, so a frame that is still being encoded can never be overwritten.
/// </summary>
sealed class TexturePool(Gpu gpu, int width, int height, int limit = 20) : IDisposable
{
    public sealed class Frame(ID3D11Texture2D texture, ID2D1Bitmap1 target)
    {
        public ID3D11Texture2D Texture { get; } = texture;
        public ID2D1Bitmap1 Target { get; } = target;
        internal uint IdleReferences; internal volatile bool Rented;
        public void Return() => Rented = false;
    }
    private readonly List<Frame> frames = [];

    private static uint References(ID3D11Texture2D t) { t.AddRef(); return t.Release(); }

    /// <summary>Null when the encoder holds everything, which means it cannot keep up.</summary>
    public Frame? Rent()
    {
        foreach (var f in frames)
            if (!f.Rented && References(f.Texture) <= f.IdleReferences) { f.Rented = true; return f; }
        if (frames.Count >= limit) return null;
        var texture = gpu.CreateTexture(width, height);
        var frame = new Frame(texture, gpu.Wrap(texture, true)) { Rented = true };
        frame.IdleReferences = References(texture);
        frames.Add(frame);
        return frame;
    }

    public void Dispose() { foreach (var f in frames) { f.Target.Dispose(); f.Texture.Dispose(); } frames.Clear(); }
}
