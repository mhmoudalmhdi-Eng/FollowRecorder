using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace FollowRecorder.UI;

/// <summary>Semantic color palette for Follow Recorder themes.</summary>
sealed class ThemePalette
{
    public required string Name { get; init; }
    public required bool IsDark { get; init; }
    public required Color BgCanvas { get; init; }
    public required Color BgSurface { get; init; }
    public required Color BgElevated { get; init; }
    public required Color BgGlass { get; init; }
    public required Color BgInput { get; init; }
    public required Color BorderSubtle { get; init; }
    public required Color BorderHighlight { get; init; }
    public required Color TextPrimary { get; init; }
    public required Color TextSecondary { get; init; }
    public required Color TextMuted { get; init; }
    public required Color Accent { get; init; }
    public required Color AccentSecondary { get; init; }
    public required Color AccentText { get; init; }
    public required Color RecordRed { get; init; }
    public required Color Success { get; init; }
    public required Color Warning { get; init; }
    public required Color ZoomPurple { get; init; }
    public required Color CaptionTeal { get; init; }
    public required Color WaveCyan { get; init; }
    /// <summary>Darker accent for filled surfaces carrying white text (contrast >= 4.5:1).</summary>
    public required Color AccentStrong { get; init; }
    /// <summary>Darker record red for filled surfaces carrying white text (contrast >= 4.5:1).</summary>
    public required Color RecordStrong { get; init; }
    /// <summary>Light accent for icons/borders on a tinted selected background.</summary>
    public required Color AccentLight { get; init; }
    public required Color BgRail { get; init; }
    public required Color BgSegment { get; init; }
    /// <summary>The floating recording bar stays dark in both themes, like a camera HUD.</summary>
    public required Color MiniBarBg { get; init; }
    public required Color MiniBarText { get; init; }
    public required Color MiniBarMuted { get; init; }
    // 2.9 Glassy Sidebar: the sidebar and the floating bars are deep-navy
    // frosted glass in both themes (like the mini bar always was); the white
    // morphing pill carries the active page into the content area.
    public required Color GlassTop { get; init; }
    public required Color GlassMid { get; init; }
    public required Color GlassBottom { get; init; }
    public required Color GlassBorder { get; init; }
    public required Color GlassText { get; init; }
    public required Color GlassMuted { get; init; }
    public required Color GlassRow { get; init; }
    public required Color PillTop { get; init; }
    public required Color PillBottom { get; init; }
    public required Color PillText { get; init; }
    public required Color Gold { get; init; }
    public required Color GoldSoft { get; init; }
    public required Color GoldText { get; init; }

    public Brush BrushOf(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(Math.Clamp(opacity, 0, 1) * c.A), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    public Brush BgCanvasBrush => BrushOf(BgCanvas);
    public Brush BgSurfaceBrush => BrushOf(BgSurface);
    public Brush BgElevatedBrush => BrushOf(BgElevated);
    public Brush BgGlassBrush => BrushOf(BgGlass);
    public Brush BgInputBrush => BrushOf(BgInput);
    public Brush BorderSubtleBrush => BrushOf(BorderSubtle);
    public Brush BorderHighlightBrush => BrushOf(BorderHighlight);
    public Brush TextPrimaryBrush => BrushOf(TextPrimary);
    public Brush TextSecondaryBrush => BrushOf(TextSecondary);
    public Brush TextMutedBrush => BrushOf(TextMuted);
    public Brush AccentBrush => BrushOf(Accent);
    public Brush AccentSecondaryBrush => BrushOf(AccentSecondary);
    public Brush AccentTextBrush => BrushOf(AccentText);
    public Brush RecordRedBrush => BrushOf(RecordRed);
    public Brush SuccessBrush => BrushOf(Success);
    public Brush WarningBrush => BrushOf(Warning);
    public Brush ZoomPurpleBrush => BrushOf(ZoomPurple);
    public Brush CaptionTealBrush => BrushOf(CaptionTeal);
    public Brush WaveCyanBrush => BrushOf(WaveCyan);
    public Brush AccentStrongBrush => BrushOf(AccentStrong);
    public Brush RecordStrongBrush => BrushOf(RecordStrong);
    public Brush AccentLightBrush => BrushOf(AccentLight);
    public Brush BgRailBrush => BrushOf(BgRail);
    public Brush BgSegmentBrush => BrushOf(BgSegment);
    public Brush MiniBarBgBrush => BrushOf(MiniBarBg, 0.94);
    public Brush MiniBarTextBrush => BrushOf(MiniBarText);
    public Brush MiniBarMutedBrush => BrushOf(MiniBarMuted);
    public Brush GlassTextBrush => BrushOf(GlassText);
    public Brush GlassMutedBrush => BrushOf(GlassMuted);
    public Brush GlassBorderBrush => BrushOf(GlassBorder);
    public Brush GlassRowBrush => BrushOf(GlassRow);
    public Brush PillTextBrush => BrushOf(PillText);
    public Brush GoldBrush => BrushOf(Gold);
    public Brush GoldTextBrush => BrushOf(GoldText);

    private static LinearGradientBrush Gradient(Color a, Color b, Color? c = null)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1) };
        g.GradientStops.Add(new GradientStop(a, 0));
        if (c is { } mid) g.GradientStops.Add(new GradientStop(mid, 0.42));
        g.GradientStops.Add(new GradientStop(b, 1));
        g.Freeze();
        return g;
    }

    /// <summary>Frosted deep-navy glass for the sidebar and floating bars.</summary>
    public Brush GlassBrush => Gradient(GlassTop, GlassBottom, GlassMid);
    /// <summary>The white active-page pill that slides between nav rows.</summary>
    public Brush PillBrush => Gradient(PillTop, PillBottom);
    /// <summary>Gold storage-card button.</summary>
    public Brush GoldButtonBrush => Gradient(GoldSoft, Gold);
    /// <summary>Content-area backdrop the pill merges into: white in light, deep navy in dark.</summary>
    public Brush ContentBrush => IsDark
        ? Gradient(Color.FromRgb(0x11, 0x1B, 0x30), Color.FromRgb(0x07, 0x0C, 0x17))
        : Gradient(Colors.White, Color.FromRgb(0xE9, 0xEF, 0xF8));

    // ---- 3.0 Aurora Glass tokens (MiniBar / DrawBar keep GlassBrush dark in both themes) ----
    public Brush AuroraTextBrush => IsDark ? BrushOf(Color.FromRgb(0xEE, 0xF4, 0xFF)) : BrushOf(Color.FromRgb(0x0F, 0x17, 0x2A));
    public Brush AuroraMutedBrush => IsDark ? BrushOf(Color.FromRgb(0xA9, 0xBF, 0xE6)) : BrushOf(Color.FromRgb(0x47, 0x55, 0x69));
    public Brush AuroraRailBgBrush => Brushes.White;
    public Brush AuroraRailFgBrush => BrushOf(Color.FromRgb(0x0F, 0x17, 0x2A));
    public Brush AuroraRailBtnBrush => BrushOf(Color.FromRgb(0xF1, 0xF5, 0xF9));
    public Brush AuroraRailBtnHoverBrush => BrushOf(Color.FromRgb(0xE2, 0xE8, 0xF0));
    public Brush AuroraAmberBrush => BrushOf(Color.FromRgb(0xFB, 0xBF, 0x24));
    public Brush AuroraAmberTextBrush => BrushOf(Color.FromRgb(0x02, 0x06, 0x17));
    public Color AuroraSheenColor => IsDark ? Color.FromArgb(0x48, 0x93, 0xC5, 0xFD) : Color.FromArgb(0x28, 0x25, 0x63, 0xEB);

    public Brush AuroraStageBrush
    {
        get
        {
            var dg = new DrawingGroup();
            var baseGrad = IsDark
                ? Gradient(Color.FromRgb(0x0B, 0x14, 0x26), Color.FromRgb(0x05, 0x07, 0x0D), Color.FromRgb(0x07, 0x0B, 0x13))
                : Gradient(Color.FromRgb(0xEE, 0xF4, 0xFD), Color.FromRgb(0xDC, 0xE6, 0xF5), Color.FromRgb(0xE4, 0xEC, 0xF8));
            dg.Children.Add(new GeometryDrawing(baseGrad, null, new RectangleGeometry(new Rect(0, 0, 1000, 650))));

            var glow1 = new RadialGradientBrush(
                IsDark ? Color.FromArgb(0x57, 0x38, 0x72, 0xD6) : Color.FromArgb(0x73, 0x93, 0xC5, 0xFD),
                Colors.Transparent)
            { Center = new Point(0.14, 0.12), GradientOrigin = new Point(0.14, 0.12), RadiusX = 0.60, RadiusY = 0.55 };
            glow1.Freeze();
            dg.Children.Add(new GeometryDrawing(glow1, null, new RectangleGeometry(new Rect(0, 0, 1000, 650))));

            var glow2 = new RadialGradientBrush(
                IsDark ? Color.FromArgb(0x38, 0x1E, 0x40, 0x8C) : Color.FromArgb(0x59, 0xBF, 0xDB, 0xFE),
                Colors.Transparent)
            { Center = new Point(0.88, 0.84), GradientOrigin = new Point(0.88, 0.84), RadiusX = 0.45, RadiusY = 0.42 };
            glow2.Freeze();
            dg.Children.Add(new GeometryDrawing(glow2, null, new RectangleGeometry(new Rect(0, 0, 1000, 650))));

            if (IsDark)
            {
                (double X, double Y, double R, Color C)[] stars =
                [
                    (120, 117, 1.1, Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF)),
                    (340, 403, 1.0, Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF)),
                    (560, 91,  1.4, Color.FromArgb(0x66, 0x93, 0xC5, 0xFD)),
                    (780, 273, 1.0, Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF)),
                    (880, 143, 1.1, Color.FromArgb(0x61, 0xFF, 0xFF, 0xFF)),
                    (240, 546, 1.0, Color.FromArgb(0x47, 0xFF, 0xFF, 0xFF))
                ];
                foreach (var (sx, sy, sr, sc) in stars)
                    dg.Children.Add(new GeometryDrawing(BrushOf(sc), null, new EllipseGeometry(new Point(sx, sy), sr, sr)));
            }

            dg.Freeze();
            var db = new DrawingBrush(dg) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.RelativeToBoundingBox, Viewport = new Rect(0, 0, 1, 1) };
            db.Freeze();
            return db;
        }
    }

    public Brush AuroraPanelBrush => IsDark
        ? Gradient(Color.FromArgb(0xA8, 0x1C, 0x2F, 0x52), Color.FromArgb(0xCC, 0x0C, 0x14, 0x26))
        : Gradient(Color.FromArgb(0xDB, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xC8, 0xF1, 0xF6, 0xFF));

    public Brush AuroraPanelBorderBrush
    {
        get
        {
            if (!IsDark) return BrushOf(Colors.White, 0.94);
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF), 0.5));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 0x93, 0xC5, 0xFD), 1));
            g.Freeze();
            return g;
        }
    }

    public Brush AuroraPillBrush
    {
        get
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            g.GradientStops.Add(new GradientStop(IsDark ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF), 0));
            g.GradientStops.Add(new GradientStop(IsDark ? Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xA8, 0xF1, 0xF6, 0xFF), 1));
            g.Freeze();
            return g;
        }
    }

    public Brush AuroraPillBorderBrush => IsDark
        ? BrushOf(Colors.White, 0.16)
        : BrushOf(Color.FromRgb(0x0F, 0x17, 0x2A), 0.10);

    public static readonly ThemePalette Obsidian = new()
    {
        Name = "Obsidian",
        IsDark = true,
        BgCanvas = Color.FromRgb(0x0B, 0x0E, 0x14),
        BgSurface = Color.FromRgb(0x11, 0x16, 0x22),
        BgElevated = Color.FromRgb(0x16, 0x1D, 0x2C),
        BgGlass = Color.FromArgb(0xE8, 0x13, 0x19, 0x26),
        BgInput = Color.FromRgb(0x1B, 0x23, 0x35),
        BorderSubtle = Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF),
        BorderHighlight = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
        TextPrimary = Color.FromRgb(0xF1, 0xF5, 0xF9),
        TextSecondary = Color.FromRgb(0x94, 0xA3, 0xB8),
        TextMuted = Color.FromRgb(0x64, 0x74, 0x8B),
        Accent = Color.FromRgb(0x3B, 0x82, 0xF6),
        AccentSecondary = Color.FromRgb(0x63, 0x66, 0xF1),
        AccentText = Colors.White,
        RecordRed = Color.FromRgb(0xF4, 0x3F, 0x5E),
        Success = Color.FromRgb(0x10, 0xB9, 0x81),
        Warning = Color.FromRgb(0xF5, 0x9E, 0x0B),
        ZoomPurple = Color.FromRgb(0x8B, 0x5C, 0xF6),
        CaptionTeal = Color.FromRgb(0x10, 0xB9, 0x81),
        WaveCyan = Color.FromRgb(0x38, 0xBD, 0xF8),
        AccentStrong = Color.FromRgb(0x25, 0x63, 0xEB), // white text 5.17:1
        RecordStrong = Color.FromRgb(0xE1, 0x1D, 0x48), // white text 4.70:1
        AccentLight = Color.FromRgb(0x93, 0xC5, 0xFD),
        BgRail = Color.FromRgb(0x0E, 0x12, 0x1B),
        BgSegment = Color.FromRgb(0x13, 0x19, 0x26),
        MiniBarBg = Color.FromRgb(0x0B, 0x0E, 0x14),
        MiniBarText = Colors.White,
        MiniBarMuted = Color.FromRgb(0x94, 0xA3, 0xB8),
        GlassTop = Color.FromArgb(0xE6, 0x3D, 0x5F, 0xA8),
        GlassMid = Color.FromArgb(0xF2, 0x1A, 0x2E, 0x5C),
        GlassBottom = Color.FromArgb(0xFA, 0x05, 0x0A, 0x1C),
        GlassBorder = Color.FromArgb(0x6B, 0xFF, 0xFF, 0xFF),
        GlassText = Color.FromRgb(0xEE, 0xF4, 0xFF),
        GlassMuted = Color.FromRgb(0xA9, 0xBF, 0xE6),
        GlassRow = Color.FromArgb(0x2E, 0x94, 0xB2, 0xE6),
        PillTop = Colors.White,
        PillBottom = Color.FromRgb(0xE8, 0xEE, 0xF9),
        PillText = Color.FromRgb(0x0B, 0x16, 0x30),
        Gold = Color.FromRgb(0xFA, 0xCC, 0x15),
        GoldSoft = Color.FromRgb(0xFD, 0xE0, 0x47),
        GoldText = Color.FromRgb(0x42, 0x20, 0x06)
    };

    public static readonly ThemePalette ObsidianLight = new()
    {
        Name = "ObsidianLight",
        IsDark = false,
        BgCanvas = Color.FromRgb(0xF3, 0xF5, 0xF9),
        BgSurface = Color.FromRgb(0xF8, 0xFA, 0xFC),
        BgElevated = Colors.White,
        BgGlass = Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF),
        BgInput = Color.FromRgb(0xEA, 0xEF, 0xF6),
        BorderSubtle = Color.FromRgb(0xE2, 0xE8, 0xF0),
        BorderHighlight = Color.FromRgb(0xCB, 0xD5, 0xE1),
        TextPrimary = Color.FromRgb(0x0F, 0x17, 0x2A),
        TextSecondary = Color.FromRgb(0x47, 0x55, 0x69),
        TextMuted = Color.FromRgb(0x64, 0x74, 0x8B),
        Accent = Color.FromRgb(0x3B, 0x82, 0xF6),
        AccentSecondary = Color.FromRgb(0x63, 0x66, 0xF1),
        AccentText = Colors.White,
        RecordRed = Color.FromRgb(0xE1, 0x1D, 0x48),
        Success = Color.FromRgb(0x05, 0x96, 0x69),
        Warning = Color.FromRgb(0xD9, 0x77, 0x06),
        ZoomPurple = Color.FromRgb(0x7C, 0x3A, 0xED),
        CaptionTeal = Color.FromRgb(0x0D, 0x94, 0x88),
        WaveCyan = Color.FromRgb(0x02, 0x84, 0xC7),
        AccentStrong = Color.FromRgb(0x1D, 0x4E, 0xD8), // white text 6.70:1
        RecordStrong = Color.FromRgb(0xBE, 0x12, 0x3C), // white text 6.29:1
        AccentLight = Color.FromRgb(0x25, 0x63, 0xEB),
        BgRail = Color.FromRgb(0xEE, 0xF2, 0xF7),
        BgSegment = Color.FromRgb(0xE8, 0xED, 0xF5),
        MiniBarBg = Color.FromRgb(0x0B, 0x0E, 0x14),
        MiniBarText = Colors.White,
        MiniBarMuted = Color.FromRgb(0x94, 0xA3, 0xB8),
        GlassTop = Color.FromArgb(0xE6, 0x3D, 0x5F, 0xA8),
        GlassMid = Color.FromArgb(0xF2, 0x1A, 0x2E, 0x5C),
        GlassBottom = Color.FromArgb(0xFA, 0x05, 0x0A, 0x1C),
        GlassBorder = Color.FromArgb(0x6B, 0xFF, 0xFF, 0xFF),
        GlassText = Color.FromRgb(0xEE, 0xF4, 0xFF),
        GlassMuted = Color.FromRgb(0xA9, 0xBF, 0xE6),
        GlassRow = Color.FromArgb(0x2E, 0x94, 0xB2, 0xE6),
        PillTop = Colors.White,
        PillBottom = Color.FromRgb(0xE8, 0xEE, 0xF9),
        PillText = Color.FromRgb(0x0B, 0x16, 0x30),
        Gold = Color.FromRgb(0xFA, 0xCC, 0x15),
        GoldSoft = Color.FromRgb(0xFD, 0xE0, 0x47),
        GoldText = Color.FromRgb(0x42, 0x20, 0x06)
    };
}

static class Theme
{
    public static ThemePalette Current { get; private set; } = ThemePalette.Obsidian;

    public static void Set(bool dark)
    {
        Current = dark ? ThemePalette.Obsidian : ThemePalette.ObsidianLight;
    }
}

/// <summary>Windows 11 DWM rounded corners, dark mode, and custom WindowChrome helpers.</summary>
static class WindowChromeHelper
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void ApplyDwm(Window w, ThemePalette p)
    {
        void ApplyNow()
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = p.IsDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            int corner = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            int border = (p.BorderHighlight.B << 16) | (p.BorderHighlight.G << 8) | p.BorderHighlight.R;
            DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
        }
        if (w.IsLoaded) ApplyNow();
        else w.SourceInitialized += (_, _) => ApplyNow();
    }

    private static readonly Style ChromeWinButtonStyle = (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Setter Property="OverridesDefaultStyle" Value="True"/>
          <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
            <Border CornerRadius="6" Background="{TemplateBinding Background}">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);

    public static Grid WrapChrome(Window w, UIElement content, UIElement? titleRight, UIElement? titleCenter = null, bool canMaximize = true, Action? onClose = null, bool aurora = false)
    {
        var p = Theme.Current;
        ApplyDwm(w, p);
        w.Background = p.BgCanvasBrush;

        double barHeight = aurora ? 38 : 42;
        var chrome = new WindowChrome
        {
            CaptionHeight = barHeight,
            CornerRadius = new CornerRadius(12),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(canMaximize ? 6 : 0),
            UseAeroCaptionButtons = false
        };
        WindowChrome.SetWindowChrome(w, chrome);

        Button WinBtn(string svg, Action click, bool isClose = false)
        {
            var icon = Icons.Svg(svg, 11, p.TextSecondaryBrush, 1.6);
            var b = new Button
            {
                Style = ChromeWinButtonStyle,
                Width = 34, Height = 26,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                Content = icon
            };
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            b.MouseEnter += (_, _) =>
            {
                b.Background = isClose ? p.RecordStrongBrush : p.BrushOf(p.IsDark ? Colors.White : Colors.Black, 0.08);
                icon.Stroke = isClose ? Brushes.White : p.TextPrimaryBrush;
            };
            b.MouseLeave += (_, _) =>
            {
                b.Background = Brushes.Transparent;
                icon.Stroke = p.TextSecondaryBrush;
            };
            b.Click += (_, _) => click();
            return b;
        }

        var winButtons = Ui.Line(2,
            WinBtn(Icons.Minimize, () => w.WindowState = WindowState.Minimized),
            canMaximize ? WinBtn(Icons.Maximize, () => w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized) : null,
            WinBtn(Icons.Close, onClose ?? w.Close, isClose: true));
        winButtons.VerticalAlignment = VerticalAlignment.Center;

        var titleGrid = new Grid { Height = barHeight, Background = Brushes.Transparent };
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (titleRight != null)
        {
            if (titleRight is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(14, 0, 14, 0); }
            Grid.SetColumn(titleRight, 0);
            titleGrid.Children.Add(titleRight);
        }
        if (titleCenter != null)
        {
            if (titleCenter is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.HorizontalAlignment = HorizontalAlignment.Center; }
            Grid.SetColumn(titleCenter, 1);
            titleGrid.Children.Add(titleCenter);
        }
        winButtons.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(winButtons, 2);
        titleGrid.Children.Add(winButtons);

        var barBorder = new Border
        {
            Child = titleGrid,
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = aurora ? p.BrushOf(p.IsDark ? Colors.White : Color.FromRgb(0x0F, 0x17, 0x2A), p.IsDark ? 0.10 : 0.08) : p.BorderSubtleBrush,
            Background = aurora ? p.BrushOf(p.IsDark ? Colors.White : Colors.Black, p.IsDark ? 0.02 : 0.015) : p.BgSurfaceBrush
        };

        var shell = new DockPanel();
        DockPanel.SetDock(barBorder, Dock.Top);
        shell.Children.Add(barBorder);
        shell.Children.Add(content);

        var outer = new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = aurora ? p.AuroraPanelBorderBrush : p.BorderSubtleBrush,
            Background = aurora ? p.AuroraStageBrush : p.BgCanvasBrush,
            Child = shell
        };
        var root = new Grid();
        root.Children.Add(outer);
        return root;
    }
}
