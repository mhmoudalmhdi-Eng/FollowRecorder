using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using FollowCore;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace FollowRecorder.Engine;

readonly record struct RippleMark(double X, double Y, double Age, bool Right);

/// <summary>Everything visible in one output frame. Coordinates are monitor pixels.</summary>
sealed class Scene
{
    public required ID2D1Bitmap Screen;
    /// <summary>Size of the recorded monitor; the bitmap may have another resolution.</summary>
    public required Size ScreenSize;
    public RectD Crop;
    public CursorImage? Cursor;
    public double CursorX, CursorY, CursorScale = 1;
    public bool Halo;
    public List<RippleMark> Ripples = [];
    public string? KeyLabel; public double KeyOpacity = 1; public bool TactileKeys = true;
    public ID2D1Bitmap? Webcam; public WebcamStyle? WebcamStyle;
    public double ZoomLevel = 1.0;
    public string? Caption; public Caption? ActiveCaption; public double CaptionTime; public CaptionStyle? CaptionStyle;
    public StudioCanvasStyle? Canvas;
    /// <summary>Normalized 0..1 boxes in output coordinates to blur.</summary>
    public IReadOnlyList<RectD>? BlurBoxes;
    public ID2D1Bitmap? WatermarkBitmap; public WatermarkStyle? WatermarkStyle;
    /// <summary>When set, only these parts of the screen (monitor pixels) are shown as they are; everything else is hidden.</summary>
    public IReadOnlyList<RectD>? Visible; public HideStyle Hide = HideStyle.Blur;
    /// <summary>Timed annotations in output-frame relative coordinates (0..1).</summary>
    public IReadOnlyList<AnnotationItem>? Annotations;
    /// <summary>Main-output time (seconds) the annotations are evaluated at.</summary>
    public double AnnotationTime;
    /// <summary>0..1 black overlay drawn last, for fade-to-black transitions.</summary>
    public double BlackOpacity;
}

/// <summary>Draws a scene on the graphics card. Recording, preview and export all use this same code.</summary>
sealed class Compositor(Gpu gpu) : IDisposable
{
    public const double RippleSeconds = 0.55;
    private readonly Dictionary<(string, string, int, int, bool, TextAlignment, bool?), (IDWriteTextLayout Layout, float W, float H)> texts = [];
    private readonly Dictionary<uint, ID2D1SolidColorBrush> brushes = [];
    private Vortice.Direct2D1.Effects.GaussianBlur? blur;
    private Vortice.Direct2D1.Effects.Scale? shrink;
    private readonly Dictionary<(int W, int H), RectD> lastCrops = [];

    /// <summary>The screen is blurred at an eighth of its size: as strong, and much less work for the graphics card.</summary>
    private const float Shrink = 8;

    private ID2D1SolidColorBrush Brush(Color c, double opacity = 1)
    {
        uint key = (uint)Color.FromArgb((int)Math.Round(Math.Clamp(opacity, 0, 1) * c.A), c).ToArgb();
        if (brushes.TryGetValue(key, out var b)) return b;
        if (brushes.Count > 600) { foreach (var old in brushes.Values) old.Dispose(); brushes.Clear(); }
        return brushes[key] = gpu.D2D.CreateSolidColorBrush(new Color4(c.R / 255f, c.G / 255f, c.B / 255f, (key >> 24) / 255f));
    }

    public static bool IsRightToLeft(string text) => text.Any(c => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFC');

    /// <param name="rtl">Reading direction override; null keeps the historical any-RTL-character test.</param>
    private (IDWriteTextLayout Layout, float W, float H) Text(string text, string fontName, float size, float maxWidth, bool wrap, TextAlignment align = TextAlignment.Center, bool? rtl = null)
    {
        string f = string.IsNullOrWhiteSpace(fontName) ? "Segoe UI" : fontName;
        var key = (text, f, (int)(size * 10), (int)maxWidth, wrap, align, rtl);
        if (texts.TryGetValue(key, out var t)) return t;
        if (texts.Count > 200) { foreach (var old in texts.Values) old.Layout.Dispose(); texts.Clear(); }
        using var format = gpu.DWrite.CreateTextFormat(f, FontWeight.Bold, Vortice.DirectWrite.FontStyle.Normal, size);
        format.TextAlignment = align;
        format.WordWrapping = wrap ? WordWrapping.Wrap : WordWrapping.NoWrap;
        if (rtl ?? IsRightToLeft(text)) format.ReadingDirection = ReadingDirection.RightToLeft;
        var layout = gpu.DWrite.CreateTextLayout(text, format, maxWidth, 10000);
        var m = layout.Metrics;
        return texts[key] = (layout, m.Width, m.Height);
    }

    public void Draw(ID2D1Bitmap1 target, Size output, Scene s)
    {
        using var scope = gpu.Lock();
        var d = gpu.D2D;
        d.Target = target; d.Transform = Matrix3x2.Identity;
        d.AntialiasMode = AntialiasMode.PerPrimitive; d.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        d.BeginDraw();
        d.Clear(new Color4(0, 0, 0, 1));

        var pixels = s.Screen.PixelSize;
        double bx = pixels.Width / (double)s.ScreenSize.Width, by = pixels.Height / (double)s.ScreenSize.Height;
        var source = new RawRectF((float)(s.Crop.X * bx), (float)(s.Crop.Y * by), (float)((s.Crop.X + s.Crop.W) * bx), (float)((s.Crop.Y + s.Crop.H) * by));

        double shortSide = Math.Min(output.Width, output.Height);
        double unit = shortSide / 1080.0;
        bool hasCanvas = s.Canvas is { Background: not CanvasBackground.None };
        RectangleF dest = new(0, 0, output.Width, output.Height);

        if (hasCanvas)
        {
            var canvas = s.Canvas!;
            DrawStudioBackground(d, output, s, canvas);
            float pad = (float)(shortSide * Math.Clamp(canvas.Padding, 0, 0.24));
            float availW = Math.Max(16, output.Width - pad * 2);
            float availH = Math.Max(16, output.Height - pad * 2);
            double srcRatio = s.Crop.W / Math.Max(1, s.Crop.H);
            float w = availW, h = (float)(w / srcRatio);
            if (h > availH) { h = availH; w = (float)(h * srcRatio); }
            dest = new RectangleF((output.Width - w) / 2f, (output.Height - h) / 2f, w, h);
            float radius = (float)(canvas.CornerRadius * unit);
            DrawDropShadow(d, dest, radius, canvas.Shadow, unit);
        }

        double scaleX = dest.Width / Math.Max(1, s.Crop.W);
        double scaleY = dest.Height / Math.Max(1, s.Crop.H);

        double drawCropX = s.Crop.X, drawCropY = s.Crop.Y;
        if (!hasCanvas)
        {
            var cropKey = (output.Width, output.Height);
            bool isStill = lastCrops.TryGetValue(cropKey, out var prevCrop) && prevCrop == s.Crop;
            lastCrops[cropKey] = s.Crop;
            float srcW = source.Right - source.Left, srcH = source.Bottom - source.Top;
            // 4.1: a whole number of video pixels per screen pixel, starting on a whole video pixel: copied, never resampled.
            float whole = MathF.Round(dest.Width / Math.Max(1, srcW));
            if (whole >= 2 && Math.Abs(srcW * whole - dest.Width) < 0.05f && Math.Abs(srcH * whole - dest.Height) < 0.05f
                && Math.Abs(source.Left * whole - MathF.Round(source.Left * whole)) < 0.01f && Math.Abs(source.Top * whole - MathF.Round(source.Top * whole)) < 0.01f)
            {
                d.DrawBitmap(s.Screen, new RawRectF(dest.Left, dest.Top, dest.Right, dest.Bottom), 1, InterpolationMode.NearestNeighbor, source, null);
                goto drawn;
            }
            bool exactScale = Math.Abs(srcW - dest.Width) < 0.05f && Math.Abs(srcH - dest.Height) < 0.05f;
            bool aligned = Math.Abs(source.Left - MathF.Round(source.Left)) < 0.01f && Math.Abs(source.Top - MathF.Round(source.Top)) < 0.01f;
            if (exactScale && (aligned || isStill))
            {
                float sx0 = Math.Clamp(MathF.Round(source.Left), 0, Math.Max(0, pixels.Width - dest.Width));
                float sy0 = Math.Clamp(MathF.Round(source.Top), 0, Math.Max(0, pixels.Height - dest.Height));
                drawCropX = sx0 / bx;
                drawCropY = sy0 / by;
                var snapped = new RawRectF(sx0, sy0, sx0 + dest.Width, sy0 + dest.Height);
                d.DrawBitmap(s.Screen, new RawRectF(dest.Left, dest.Top, dest.Right, dest.Bottom), 1, InterpolationMode.NearestNeighbor, snapped, null);
            }
            else
            {
                // 3.3.2: one faithful resampler for every non-1:1 frame. The old
                // Sharpen + 0.80 cubic path made halos around text and fine lines and
                // popped in and out as zoom crossed 1.04x.
                d.DrawBitmap(s.Screen, new RawRectF(dest.Left, dest.Top, dest.Right, dest.Bottom), 1, InterpolationMode.HighQualityCubic, source, null);
            }
            drawn:;
        }
        else
        {
            float radius = (float)(s.Canvas!.CornerRadius * unit);
            float sx = dest.Width / Math.Max(1, source.Right - source.Left);
            float sy = dest.Height / Math.Max(1, source.Bottom - source.Top);
            using var screenBrush = d.CreateBitmapBrush(s.Screen, new BitmapBrushProperties1(ExtendMode.Clamp, ExtendMode.Clamp, InterpolationMode.HighQualityCubic), null);
            screenBrush.Transform = Matrix3x2.CreateTranslation(-source.Left, -source.Top) * Matrix3x2.CreateScale(sx, sy) * Matrix3x2.CreateTranslation(dest.X, dest.Y);
            var rr = new RoundedRectangle(dest, radius, radius);
            d.FillRoundedRectangle(rr, screenBrush);
            d.DrawRoundedRectangle(rr, Brush(Color.White, 0.14), (float)Math.Max(1, 1.5 * unit));
        }

        // Clip overlays that belong to the screen frame inside dest when Studio Canvas is active
        ID2D1RoundedRectangleGeometry? screenClip = null;
        if (hasCanvas)
        {
            float radius = (float)(s.Canvas!.CornerRadius * unit);
            screenClip = d.Factory.CreateRoundedRectangleGeometry(new RoundedRectangle(dest, radius, radius));
            d.PushLayer(new LayerParameters1 { ContentBounds = new RawRectF(dest.Left, dest.Top, dest.Right, dest.Bottom), GeometricMask = screenClip }, null!);
        }

        if (s.Visible != null) HideOthers(d, s, bx, by, dest, scaleX, drawCropX, drawCropY);

        Vector2 Map(double x, double y) => new((float)(dest.X + (x - drawCropX) * scaleX), (float)(dest.Y + (y - drawCropY) * scaleY));

        if (s.Halo && s.Cursor != null)
        {
            var c = Map(s.CursorX, s.CursorY); float r = (float)(58 * unit);
            d.FillEllipse(new Ellipse(c, r, r), Brush(Color.FromArgb(255, 210, 60), 0.30));
            d.DrawEllipse(new Ellipse(c, r, r), Brush(Color.FromArgb(255, 180, 0), 0.75), (float)(4 * unit));
        }
        foreach (var ripple in s.Ripples)
        {
            double t = Math.Clamp(ripple.Age / RippleSeconds, 0, 1), ease = 1 - Math.Pow(1 - t, 3);
            var c = Map(ripple.X, ripple.Y); float r = (float)((14 + 74 * ease) * unit);
            var color = ripple.Right ? Color.FromArgb(255, 92, 92) : Color.FromArgb(46, 190, 255);
            d.FillEllipse(new Ellipse(c, r, r), Brush(color, 0.22 * (1 - t)));
            d.DrawEllipse(new Ellipse(c, r, r), Brush(color, 0.95 * (1 - t)), (float)((8 - 5 * t) * unit));
        }
        if (s.Cursor is { } cursor)
        {
            double k = scaleX * s.CursorScale; var p = Map(s.CursorX, s.CursorY);
            float x = (float)(p.X - cursor.HotX * k), y = (float)(p.Y - cursor.HotY * k);
            d.DrawBitmap(cursor.Bitmap, new RawRectF(x, y, (float)(x + cursor.Width * k), (float)(y + cursor.Height * k)), 1, InterpolationMode.HighQualityCubic, null, null);
        }

        if (screenClip != null)
        {
            d.PopLayer();
            screenClip.Dispose();
        }

        if (s.BlurBoxes is { Count: > 0 } blurBoxes) DrawBlurBoxes(d, output, s, blurBoxes, unit);
        if (s.Webcam != null && s.WebcamStyle is { Visible: true } cam) DrawWebcam(d, output, s.Webcam, cam, s.ZoomLevel, unit);
        if (!string.IsNullOrEmpty(s.KeyLabel) && s.KeyOpacity > 0.01) DrawKeys(d, output, s.KeyLabel, s.KeyOpacity, s.TactileKeys, unit);
        // Annotations sit above the webcam but below captions and the watermark.
        if (s.Annotations is { Count: > 0 } annotations) DrawAnnotations(d, output, annotations, s.AnnotationTime, unit);
        if (!string.IsNullOrWhiteSpace(s.Caption) && s.CaptionStyle is { Visible: true } style) DrawCaption(d, output, s.Caption, s.ActiveCaption, s.CaptionTime, style);
        if (s.WatermarkBitmap != null && s.WatermarkStyle is { Visible: true } wm) DrawWatermark(d, output, s.WatermarkBitmap, wm);
        if (s.BlackOpacity > 0.001)
            d.FillRectangle(new RawRectF(0, 0, output.Width, output.Height), Brush(Color.Black, Math.Clamp(s.BlackOpacity, 0, 1)));

        var result = d.EndDraw();
        d.Target = null;
        result.CheckError();
    }

    /// <summary>Clear a target to black (intro/outro cards, transition bases).</summary>
    public void Clear(ID2D1Bitmap1 target)
    {
        using var scope = gpu.Lock();
        var d = gpu.D2D;
        d.Target = target; d.Transform = Matrix3x2.Identity;
        d.BeginDraw();
        d.Clear(new Color4(0, 0, 0, 1));
        var result = d.EndDraw();
        d.Target = null;
        result.CheckError();
    }

    /// <summary>
    /// Draw a bitmap contain-fitted over the whole frame, on top of whatever the
    /// target already holds (no clear). Used for intro/outro cards and crossfades.
    /// </summary>
    public void DrawBitmapOverlay(ID2D1Bitmap1 target, Size output, ID2D1Bitmap bitmap, double opacity)
    {
        if (opacity <= 0.001) return;
        var px = bitmap.PixelSize;
        if (px.Width <= 0 || px.Height <= 0) return;
        float k = Math.Min(output.Width / (float)px.Width, output.Height / (float)px.Height);
        float w = px.Width * k, h = px.Height * k;
        var dest = new RawRectF((output.Width - w) / 2f, (output.Height - h) / 2f,
            (output.Width + w) / 2f, (output.Height + h) / 2f);
        using var scope = gpu.Lock();
        var d = gpu.D2D;
        d.Target = target; d.Transform = Matrix3x2.Identity;
        d.AntialiasMode = AntialiasMode.PerPrimitive;
        d.BeginDraw();
        // Exact-size overlays (crossfade frames) stay pixel-exact 1:1.
        var interpolation = px.Width == output.Width && px.Height == output.Height
            ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityCubic;
        d.DrawBitmap(bitmap, dest, (float)Math.Clamp(opacity, 0, 1), interpolation, null, null);
        var result = d.EndDraw();
        d.Target = null;
        result.CheckError();
    }

    /// <summary>Black overlay over existing target content, for fade-to-black on cards.</summary>
    public void DrawBlackOverlay(ID2D1Bitmap1 target, Size output, double opacity)
    {
        if (opacity <= 0.001) return;
        using var scope = gpu.Lock();
        var d = gpu.D2D;
        d.Target = target; d.Transform = Matrix3x2.Identity;
        d.BeginDraw();
        d.FillRectangle(new RawRectF(0, 0, output.Width, output.Height),
            Brush(Color.Black, Math.Clamp(opacity, 0, 1)));
        var result = d.EndDraw();
        d.Target = null;
        result.CheckError();
    }

    private static Color AnnotationColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                var c = ColorTranslator.FromHtml(hex.Trim());
                if (c.A > 0) return Color.FromArgb(255, c);
            }
            catch { }
        }
        return Color.FromArgb(255, 210, 63); // warm amber, readable on light and dark screens
    }

    /// <summary>
    /// Timed annotations in output-frame relative coordinates. Thickness and
    /// corner radius are 1080-short-side reference pixels (scaled by unit);
    /// font size is a fraction of the short side.
    /// </summary>
    private void DrawAnnotations(ID2D1DeviceContext d, Size output, IReadOnlyList<AnnotationItem> items, double time, double unit)
    {
        foreach (var a in items)
        {
            double opacity = Math.Clamp(a.OpacityAt(time), 0, 1);
            if (opacity <= 0.001) continue;
            var color = AnnotationColor(a.Color);
            float thick = (float)(Math.Clamp(a.Thickness > 0 ? a.Thickness : 5, 1, 60) * unit);
            float x = (float)(Math.Clamp(a.X, -0.5, 1.5) * output.Width), y = (float)(Math.Clamp(a.Y, -0.5, 1.5) * output.Height);
            float x2 = (float)(Math.Clamp(a.X2, -0.5, 1.5) * output.Width), y2 = (float)(Math.Clamp(a.Y2, -0.5, 1.5) * output.Height);
            var rect = RectangleF.FromLTRB(Math.Min(x, x2), Math.Min(y, y2), Math.Max(x, x2), Math.Max(y, y2));
            float radius = (float)(Math.Clamp(a.CornerRadius, 0, 200) * unit);

            switch (a.Kind)
            {
                case AnnotationKind.Arrow:
                {
                    var from = new Vector2(x, y); var tip = new Vector2(x2, y2);
                    var dir = tip - from;
                    float len = dir.Length();
                    if (len < 2) break;
                    dir /= len;
                    float head = Math.Min(len * 0.6f, Math.Max((float)(20 * unit), thick * 4.5f));
                    var baseC = tip - dir * head;
                    var side = new Vector2(-dir.Y, dir.X) * (head * 0.42f);
                    // Shaft stops at the head base so the filled head stays crisp.
                    d.DrawLine(from, baseC, Brush(color, opacity), thick);
                    using var geo = d.Factory.CreatePathGeometry();
                    using (var sink = geo.Open())
                    {
                        sink.BeginFigure(tip, FigureBegin.Filled);
                        sink.AddLines([baseC + side, baseC - side]);
                        sink.EndFigure(FigureEnd.Closed);
                        sink.Close();
                    }
                    d.FillGeometry(geo, Brush(color, opacity), null!);
                    break;
                }
                case AnnotationKind.Rectangle:
                {
                    if (rect.Width < 2 || rect.Height < 2) break;
                    float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f);
                    var rr = new RoundedRectangle(rect, r, r);
                    if (a.Fill)
                        d.FillRoundedRectangle(rr, Brush(color, opacity * Math.Clamp(a.FillOpacity, 0, 1)));
                    d.DrawRoundedRectangle(rr, Brush(color, opacity), thick);
                    break;
                }
                case AnnotationKind.Spotlight:
                {
                    if (rect.Width < 2 || rect.Height < 2) break;
                    var dim = Brush(Color.Black, 0.55 * opacity);
                    float l = Math.Clamp(rect.Left, 0, output.Width), t = Math.Clamp(rect.Top, 0, output.Height);
                    float rgt = Math.Clamp(rect.Right, 0, output.Width), bot = Math.Clamp(rect.Bottom, 0, output.Height);
                    d.FillRectangle(new RawRectF(0, 0, output.Width, t), dim);
                    d.FillRectangle(new RawRectF(0, bot, output.Width, output.Height), dim);
                    d.FillRectangle(new RawRectF(0, t, l, bot), dim);
                    d.FillRectangle(new RawRectF(rgt, t, output.Width, bot), dim);
                    float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f);
                    d.DrawRoundedRectangle(new RoundedRectangle(rect, r, r),
                        Brush(color, 0.85 * opacity), Math.Max(1f, thick * 0.6f));
                    break;
                }
                case AnnotationKind.Callout:
                {
                    string text = a.Text ?? "";
                    if (string.IsNullOrWhiteSpace(text)) break;
                    float font = (float)(Math.Clamp(a.FontSize > 0 ? a.FontSize : 0.045, 0.01, 0.20) * 1080 * unit);
                    float padX = font * 0.55f, padY = font * 0.34f;
                    bool hasBox = rect.Width >= output.Width * 0.04f && rect.Height >= font;
                    float maxTextW = hasBox
                        ? Math.Max(40, rect.Width - padX * 2)
                        : Math.Min(output.Width * 0.46f, Math.Max(120, output.Width - x - padX * 2));
                    var (layout, tw, th) = Text(text, "Segoe UI", font, maxTextW, true,
                        TextAlignment.Leading, TextNoteLogic.IsRightToLeft(text));
                    var box = hasBox ? rect : new RectangleF(x, y, tw + padX * 2, th + padY * 2);
                    // Grow a too-short box so wrapped text is never clipped, then
                    // keep the box inside the frame.
                    if (box.Height < th + padY * 2) box.Height = th + padY * 2;
                    box.X = Math.Clamp(box.X, 0, Math.Max(0, output.Width - box.Width));
                    box.Y = Math.Clamp(box.Y, 0, Math.Max(0, output.Height - box.Height));
                    float r = Math.Min(Math.Max(radius, (float)(14 * unit)), Math.Min(box.Width, box.Height) / 2f);
                    var rr = new RoundedRectangle(box, r, r);
                    d.FillRoundedRectangle(rr, Brush(Color.FromArgb(14, 18, 28), 0.86 * opacity));
                    d.DrawRoundedRectangle(rr, Brush(color, opacity), Math.Max(1f, thick * 0.7f));
                    d.PushAxisAlignedClip(new RawRectF(box.Left, box.Top, box.Right, box.Bottom), AntialiasMode.Aliased);
                    d.DrawTextLayout(new Vector2(box.X + padX, box.Y + Math.Max(padY, (box.Height - th) / 2f)),
                        layout, Brush(Color.White, opacity));
                    d.PopAxisAlignedClip();
                    break;
                }
                case AnnotationKind.StepBadge:
                {
                    // Centred on X,Y; the badge size follows the font size.
                    float font = (float)(Math.Clamp(a.FontSize > 0 ? a.FontSize : 0.045, 0.01, 0.20) * 1080 * unit);
                    float r = Math.Max(font * 0.72f, (float)(26 * unit));
                    var center = new Vector2(x, y);
                    d.FillEllipse(new Ellipse(center, r, r), Brush(color, opacity));
                    d.DrawEllipse(new Ellipse(center, r, r), Brush(Color.White, 0.9 * opacity),
                        Math.Max(1f, (float)(3 * unit)));
                    string label = a.StepNumber.ToString();
                    float labelFont = Math.Min(font, r * 1.15f);
                    var (layout, _, lh) = Text(label, "Segoe UI", labelFont, r * 2, false,
                        TextAlignment.Center, false);
                    d.DrawTextLayout(new Vector2(center.X - r, center.Y - lh / 2f), layout,
                        Brush(Color.White, opacity));
                    break;
                }
            }
        }
    }

    private void DrawStudioBackground(ID2D1DeviceContext d, Size output, Scene s, StudioCanvasStyle canvas)
    {
        if (canvas.Background == CanvasBackground.BlurredScreen)
        {
            EnsureBlur(d, s.Screen, 36);
            var px = s.Screen.PixelSize;
            float k = Math.Max(output.Width / (float)px.Width, output.Height / (float)px.Height);
            float w = px.Width * k, h = px.Height * k;
            d.Transform = Matrix3x2.CreateScale(Shrink * k) * Matrix3x2.CreateTranslation((output.Width - w) / 2f, (output.Height - h) / 2f);
            d.DrawImage(blur!.Output, null, null, InterpolationMode.Linear, CompositeMode.SourceOver);
            d.Transform = Matrix3x2.Identity;
            d.FillRectangle(new RawRectF(0, 0, output.Width, output.Height), Brush(Color.FromArgb(14, 18, 28), 0.42));
            return;
        }

        var (c1, c2, c3) = canvas.Background switch
        {
            CanvasBackground.VioletIndigo => (Color.FromArgb(30, 27, 75), Color.FromArgb(76, 29, 149), Color.FromArgb(15, 23, 42)),
            CanvasBackground.OceanTeal => (Color.FromArgb(12, 74, 110), Color.FromArgb(13, 148, 136), Color.FromArgb(15, 23, 42)),
            CanvasBackground.WarmSunset => (Color.FromArgb(124, 45, 18), Color.FromArgb(190, 24, 93), Color.FromArgb(30, 27, 75)),
            CanvasBackground.PearlLight => (Color.FromArgb(224, 231, 255), Color.FromArgb(241, 245, 249), Color.FromArgb(219, 234, 254)),
            _ => (Color.FromArgb(24, 26, 32), Color.FromArgb(38, 41, 50), Color.FromArgb(14, 16, 20))
        };
        static Color4 ToC4(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, 1f);
        var stops = new GradientStop[]
        {
            new(0f, ToC4(c1)),
            new(0.55f, ToC4(c2)),
            new(1f, ToC4(c3))
        };
        using var collection = d.CreateGradientStopCollection(stops);
        using var grad = d.CreateLinearGradientBrush(new LinearGradientBrushProperties(new Vector2(0, 0), new Vector2(output.Width, output.Height)), collection);
        d.FillRectangle(new RawRectF(0, 0, output.Width, output.Height), grad);
    }

    private void DrawDropShadow(ID2D1DeviceContext d, RectangleF dest, float radius, double strength, double unit)
    {
        if (strength <= 0.01) return;
        for (int i = 5; i >= 1; i--)
        {
            float spread = (float)(i * 8 * unit);
            float dy = (float)(i * 4.5 * unit);
            var r = new RectangleF(dest.X - spread * 0.5f, dest.Y + dy - spread * 0.25f, dest.Width + spread, dest.Height + spread);
            d.FillRoundedRectangle(new RoundedRectangle(r, radius + spread * 0.35f, radius + spread * 0.35f),
                Brush(Color.Black, 0.08 * strength * (6 - i) / 5.0));
        }
    }

    private void EnsureBlur(ID2D1DeviceContext d, ID2D1Bitmap source, float deviation)
    {
        shrink ??= new Vortice.Direct2D1.Effects.Scale(d) { Value = new Vector2(1 / Shrink, 1 / Shrink), InterpolationMode = ScaleInterpolationMode.Linear, BorderMode = BorderMode.Hard };
        if (blur == null) { blur = new Vortice.Direct2D1.Effects.GaussianBlur(d) { BorderMode = BorderMode.Hard }; blur.SetInputEffect(0, shrink, true); }
        blur.StandardDeviation = deviation / Shrink;
        shrink.SetInput(0, source, true);
    }

    private void DrawBlurBoxes(ID2D1DeviceContext d, Size output, Scene s, IReadOnlyList<RectD> boxes, double unit)
    {
        if (s.Screen == null) return;
        EnsureBlur(d, s.Screen, 30);
        var pixels = s.Screen.PixelSize;
        double bx = pixels.Width / (double)s.ScreenSize.Width, by = pixels.Height / (double)s.ScreenSize.Height;
        var source = new RawRectF((float)(s.Crop.X * bx), (float)(s.Crop.Y * by), (float)((s.Crop.X + s.Crop.W) * bx), (float)((s.Crop.Y + s.Crop.H) * by));
        float sx = output.Width / Math.Max(1, source.Right - source.Left);
        float sy = output.Height / Math.Max(1, source.Bottom - source.Top);

        foreach (var box in boxes)
        {
            var r = new RectangleF((float)(box.X * output.Width), (float)(box.Y * output.Height), (float)(box.W * output.Width), (float)(box.H * output.Height));
            if (r.Width < 2 || r.Height < 2) continue;
            var rr = new RoundedRectangle(r, (float)(10 * unit), (float)(10 * unit));
            using var geo = d.Factory.CreateRoundedRectangleGeometry(rr);
            d.PushLayer(new LayerParameters1 { ContentBounds = new RawRectF(r.Left, r.Top, r.Right, r.Bottom), GeometricMask = geo }, null!);
            var old = d.Transform;
            d.Transform = Matrix3x2.CreateScale(Shrink) * Matrix3x2.CreateTranslation(-source.Left, -source.Top) * Matrix3x2.CreateScale(sx, sy);
            d.DrawImage(blur!.Output, null, null, InterpolationMode.Linear, CompositeMode.SourceOver);
            d.Transform = old;
            d.FillRectangle(new RawRectF(r.Left, r.Top, r.Right, r.Bottom), Brush(Color.FromArgb(20, 26, 38), 0.35));
            d.PopLayer();
            d.DrawRoundedRectangle(rr, Brush(Color.White, 0.18), (float)Math.Max(1, 1.5 * unit));
        }
    }

    /// <summary>Everything outside the chosen program is blurred, darkened or blacked out.</summary>
    private void HideOthers(ID2D1DeviceContext d, Scene s, double bx, double by, RectangleF dest, double scale, double drawCropX, double drawCropY)
    {
        var hidden = Regions.Outside(s.Crop, s.Visible!); if (hidden.Count == 0) return;
        if (s.Hide == HideStyle.Blur) EnsureBlur(d, s.Screen, (float)(26 * Math.Max(bx, by)));
        // Draw in the pixels of the screen picture; the transform puts them where they belong in the video.
        d.Transform = Matrix3x2.CreateScale((float)(1 / bx), (float)(1 / by)) * Matrix3x2.CreateTranslation((float)-drawCropX, (float)-drawCropY) * Matrix3x2.CreateScale((float)scale) * Matrix3x2.CreateTranslation(dest.X, dest.Y);
        foreach (var r in hidden)
        {
            var area = new RawRectF((float)(r.X * bx), (float)(r.Y * by), (float)((r.X + r.W) * bx), (float)((r.Y + r.H) * by));
            d.PushAxisAlignedClip(area, AntialiasMode.Aliased);
            switch (s.Hide)
            {
                case HideStyle.Blur:
                    var place = d.Transform; d.Transform = Matrix3x2.CreateScale(Shrink) * place;
                    d.DrawImage(blur!.Output, null, null, InterpolationMode.Linear, CompositeMode.SourceOver); d.Transform = place; d.FillRectangle(area, Brush(Color.FromArgb(12, 15, 21), 0.45)); break;
                case HideStyle.Dim: d.FillRectangle(area, Brush(Color.FromArgb(8, 10, 14), 0.86)); break;
                default: d.FillRectangle(area, Brush(Color.FromArgb(12, 14, 18))); break;
            }
            d.PopAxisAlignedClip();
        }
        d.Transform = Matrix3x2.Identity;
    }

    private void DrawKeys(ID2D1DeviceContext d, Size output, string label, double opacity, bool tactile, double unit)
    {
        if (!tactile)
        {
            var (layout, w, h) = Text(label, "Segoe UI", (float)(46 * unit), output.Width, false);
            float px = (float)(30 * unit), py = (float)(12 * unit), y = (float)(output.Height * 0.90 - h);
            var box = new RectangleF((output.Width - w) / 2 - px, y - py, w + px * 2, h + py * 2);
            d.FillRoundedRectangle(new RoundedRectangle(box, (float)(18 * unit), (float)(18 * unit)), Brush(Color.FromArgb(16, 22, 32), 0.84 * opacity));
            d.DrawTextLayout(new Vector2(0, y), layout, Brush(Color.White, opacity));
            return;
        }

        var parts = label.Split(" + ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return;
        float fontSz = (float)(34 * unit), capPadX = (float)(22 * unit), capPadY = (float)(10 * unit);
        float plusGap = (float)(12 * unit), radius = (float)(14 * unit), bevel = (float)(5 * unit);

        var items = new List<(IDWriteTextLayout Layout, float W, float H, float BoxW, float BoxH)>();
        float totalW = 0;
        var (plusLayout, plusW, plusH) = Text("+", "Segoe UI", (float)(28 * unit), 100, false, TextAlignment.Leading);
        foreach (var part in parts)
        {
            var (tl, tw, th) = Text(part, "Segoe UI", fontSz, output.Width * 0.4f, false, TextAlignment.Leading);
            float bw = Math.Max(th + capPadY * 2, tw + capPadX * 2);
            float bh = th + capPadY * 2;
            items.Add((tl, tw, th, bw, bh));
            totalW += bw;
        }
        totalW += Math.Max(0, parts.Length - 1) * (plusW + plusGap * 2);

        float x = (output.Width - totalW) / 2f;
        float maxH = items.Max(it => it.BoxH);
        float yTop = (float)(output.Height * 0.90 - maxH);

        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var baseRect = new RectangleF(x, yTop + bevel, it.BoxW, it.BoxH);
            var topRect = new RectangleF(x, yTop, it.BoxW, it.BoxH);
            d.FillRoundedRectangle(new RoundedRectangle(baseRect, radius, radius), Brush(Color.FromArgb(8, 11, 18), 0.92 * opacity));
            d.FillRoundedRectangle(new RoundedRectangle(topRect, radius, radius), Brush(Color.FromArgb(26, 33, 48), 0.94 * opacity));
            d.DrawRoundedRectangle(new RoundedRectangle(topRect, radius, radius), Brush(Color.White, 0.22 * opacity), (float)Math.Max(1, 1.5 * unit));
            d.DrawTextLayout(new Vector2(x + (it.BoxW - it.W) / 2f, yTop + (it.BoxH - it.H) / 2f), it.Layout, Brush(Color.White, opacity));
            x += it.BoxW;
            if (i + 1 < items.Count)
            {
                x += plusGap;
                d.DrawTextLayout(new Vector2(x, yTop + (it.BoxH - plusH) / 2f), plusLayout, Brush(Color.FromArgb(180, 195, 220), 0.85 * opacity));
                x += plusW + plusGap;
            }
        }
    }

    private void DrawCaption(ID2D1DeviceContext d, Size output, string text, Caption? active, double captionTime, CaptionStyle style)
    {
        float size = (float)(Math.Min(output.Width, output.Height) * style.Size);
        var (layout, w, h) = Text(text, style.Font, size, output.Width * 0.86f, true);
        float x = output.Width * 0.07f;
        float y = (float)Math.Clamp(output.Height * style.PlaceFor(output.Width, output.Height) - h / 2, size * 0.4, Math.Max(size * 0.4, output.Height - h - size * 0.4));
        Color color; try { color = ColorTranslator.FromHtml(style.Color); } catch { color = Color.White; }
        Color hiColor; try { hiColor = ColorTranslator.FromHtml(style.HighlightColor); } catch { hiColor = Color.FromArgb(255, 217, 59); }

        if (style.Box || style.Preset == CaptionPreset.GlassPill)
        {
            float px = size * 0.55f, py = size * 0.24f;
            var box = new RoundedRectangle(new RectangleF((output.Width - w) / 2 - px, y - py, w + px * 2, h + py * 2), size * 0.34f, size * 0.34f);
            Color boxBg = style.Preset == CaptionPreset.GlassPill ? Color.FromArgb(18, 24, 38) : Color.FromArgb(10, 14, 22);
            d.FillRoundedRectangle(box, Brush(boxBg, style.Preset == CaptionPreset.GlassPill ? 0.72 : 0.82));
            if (style.Preset == CaptionPreset.GlassPill)
                d.DrawRoundedRectangle(box, Brush(Color.White, 0.18), Math.Max(1f, size * 0.04f));
        }
        else
        {
            float o = Math.Max(1.5f, size * 0.065f);
            var shadow = Brush(style.Preset == CaptionPreset.NeonGlow ? Color.FromArgb(30, 58, 138) : Color.Black, 0.92);
            for (int i = 0; i < 12; i++) d.DrawTextLayout(new Vector2(x + o * MathF.Cos(i * MathF.PI / 6), y + o * MathF.Sin(i * MathF.PI / 6)), layout, shadow);
        }

        d.DrawTextLayout(new Vector2(x, y), layout, Brush(color));

        if (style.HighlightWord && active != null && style.Preset != CaptionPreset.Classic)
        {
            if (Captions.ActiveWordRange(active, captionTime) is { StartIndex: >= 0, Length: > 0 } span)
            {
                var metrics = layout.HitTestTextRange((uint)span.StartIndex, (uint)span.Length, x, y);
                foreach (var m in metrics)
                {
                    if (m.Width < 1 || m.Height < 1) continue;
                    var padX = size * 0.18f;
                    var padY = size * 0.06f;
                    var r = new RoundedRectangle(new RectangleF(m.Left - padX, m.Top - padY, m.Width + padX * 2, m.Height + padY * 2), size * 0.22f, size * 0.22f);
                    if (style.Preset == CaptionPreset.ReelsPop)
                    {
                        d.FillRoundedRectangle(r, Brush(hiColor, 0.95));
                        d.PushAxisAlignedClip(new RawRectF(m.Left - padX, m.Top - padY, m.Left + m.Width + padX, m.Top + m.Height + padY), AntialiasMode.Aliased);
                        d.DrawTextLayout(new Vector2(x, y), layout, Brush(Color.FromArgb(14, 18, 26)));
                        d.PopAxisAlignedClip();
                    }
                    else
                    {
                        d.FillRoundedRectangle(r, Brush(hiColor, 0.28));
                        d.PushAxisAlignedClip(new RawRectF(m.Left - padX, m.Top - padY, m.Left + m.Width + padX, m.Top + m.Height + padY), AntialiasMode.Aliased);
                        d.DrawTextLayout(new Vector2(x, y), layout, Brush(hiColor));
                        d.PopAxisAlignedClip();
                    }
                }
            }
        }
    }

    public static RectangleF WebcamBox(Size output, WebcamStyle style, double zoomLevel = 1.0)
    {
        double shrinkFactor = style.AutoShrinkOnZoom && zoomLevel > 1.05
            ? Math.Max(0.62, 1.0 - (zoomLevel - 1.0) * 0.45)
            : 1.0;
        float shortSide = Math.Min(output.Width, output.Height);
        float h = (float)(shortSide * style.Size * shrinkFactor);
        float w = style.Shape == WebcamShape.Rounded ? h * 4 / 3 : h;
        float margin = shortSide * 0.035f;
        return new RectangleF((float)(margin + (output.Width - 2 * margin - w) * style.X), (float)(margin + (output.Height - 2 * margin - h) * style.Y), w, h);
    }

    private void DrawWebcam(ID2D1DeviceContext d, Size output, ID2D1Bitmap image, WebcamStyle style, double zoomLevel, double unit)
    {
        var box = WebcamBox(output, style, zoomLevel); var size = image.PixelSize;
        float k = Math.Max(box.Width / size.Width, box.Height / size.Height); // cover, centred
        using var brush = d.CreateBitmapBrush(image, new BitmapBrushProperties1(ExtendMode.Clamp, ExtendMode.Clamp, InterpolationMode.HighQualityCubic), null);
        brush.Transform = Matrix3x2.CreateTranslation(-size.Width / 2f, -size.Height / 2f) * Matrix3x2.CreateScale(style.Mirror ? -k : k, k)
            * Matrix3x2.CreateTranslation(box.X + box.Width / 2, box.Y + box.Height / 2);
        var border = Brush(Color.White, 0.95); float line = (float)(6 * unit);
        if (style.Shape == WebcamShape.Circle)
        {
            var e = new Ellipse(new Vector2(box.X + box.Width / 2, box.Y + box.Height / 2), box.Width / 2, box.Height / 2);
            d.FillEllipse(e, brush); d.DrawEllipse(e, border, line);
        }
        else
        {
            float r = style.Shape == WebcamShape.Rounded ? box.Height * 0.12f : (float)(8 * unit);
            var rr = new RoundedRectangle(box, r, r); d.FillRoundedRectangle(rr, brush); d.DrawRoundedRectangle(rr, border, line);
        }
    }

    private void DrawWatermark(ID2D1DeviceContext d, Size output, ID2D1Bitmap image, WatermarkStyle style)
    {
        var px = image.PixelSize;
        if (px.Width <= 0 || px.Height <= 0) return;
        float shortSide = Math.Min(output.Width, output.Height);
        float h = (float)(shortSide * Math.Clamp(style.Size, 0.03, 0.25));
        float w = h * px.Width / px.Height;
        float margin = shortSide * 0.035f;
        float x = (float)(margin + Math.Max(0, output.Width - 2 * margin - w) * Math.Clamp(style.X, 0, 1));
        float y = (float)(margin + Math.Max(0, output.Height - 2 * margin - h) * Math.Clamp(style.Y, 0, 1));
        d.DrawBitmap(image, new RawRectF(x, y, x + w, y + h), (float)Math.Clamp(style.Opacity, 0.05, 1.0), InterpolationMode.HighQualityCubic, null, null);
    }

    public static ID2D1Bitmap Upload(Gpu gpu, Bitmap premultiplied)
    {
        var data = premultiplied.LockBits(new Rectangle(0, 0, premultiplied.Width, premultiplied.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            using (gpu.Lock())
                return gpu.D2D.CreateBitmap(new SizeI(premultiplied.Width, premultiplied.Height), data.Scan0, (uint)data.Stride,
                    new BitmapProperties1(new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.None));
        }
        finally { premultiplied.UnlockBits(data); }
    }

    public void Dispose()
    {
        foreach (var t in texts.Values) t.Layout.Dispose(); foreach (var b in brushes.Values) b.Dispose();
        blur?.Dispose(); blur = null; shrink?.Dispose(); shrink = null;
        texts.Clear(); brushes.Clear(); lastCrops.Clear();
    }
}
