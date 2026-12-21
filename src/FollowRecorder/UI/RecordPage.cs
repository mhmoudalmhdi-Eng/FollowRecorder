using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using FollowCore;
using FollowRecorder.Engine;

namespace FollowRecorder.UI;

/// <summary>
/// 2.4 Record page (proposal 11, the hybrid): a control panel on the start
/// side, a narrow vertical shape rail beside it, and one big clean preview
/// filling the end side. Grid columns are logical, so under RTL (Arabic) the
/// panel and rail sit on the right and the preview on the left, and mirrored
/// in LTR. UI only — every setting from 2.1.0 still exists, most of them moved.
/// </summary>
sealed class RecordPage
{
    private readonly MainWindow window;
    private Session Session => window.Session;
    private static Settings S => Settings.Now;
    private static Profile P => Settings.Now.Current;
    private TextBlock? specs, qualityHintText, resHintText, codecHintText;
    private Button? detailButton;
    private Button? recordButton;
    private StackPanel? frameSlider;
    private Border? micRow;
    private DispatcherTimer? meterTimer, frameTimer, hoverTimer;
    private AudioInput? meterMic;
    private bool updating;
    /// <summary>Aspect the preview frame had before the last rebuild, so it can animate to the new one.</summary>
    private static double lastAspect;
    /// <summary>Whether the rail's "Other" shapes are unfolded (the selected other shape unfolds them anyway).</summary>
    private static bool otherShapesOpen;
    /// <summary>Scroll the panel to the expanded More options block right after toggling it open.</summary>
    private static bool scrollToMore;

    public RecordPage(MainWindow window) { this.window = window; window.Session.Changed += Sync; }

    public void Leave() { StopMeter(); frameTimer?.Stop(); hoverTimer?.Stop(); }

    private void Change(Action change, bool rebuild = false)
    {
        if (updating) return;
        change(); S.Save();
        if (rebuild) window.Go(0);
        else Sync();
    }

    private void Sync()
    {
        updating = true;
        if (frameSlider != null) Ui.SliderOf(frameSlider).Value = P.FrameScale * 100;
        if (recordButton != null) recordButton.IsEnabled = !Session.Busy;
        if (specs != null)
        {
            // Effective-detail indicator (3.1.0), always visible: how many real
            // screen pixels the frame holds vs the output size. Raising
            // "quality" cannot invent detail — this line shows the real limit.
            var mon = Session.CaptureMonitor;
            var outSize = Session.OutputSize;
            var region = Session.RegionOn(mon);
            var (cropW, cropH) = region != null ? (region.W, region.H)
                : P.WholeScreen ? (mon.Width, mon.Height)
                : VideoFormats.CropAtScale(mon.Width, mon.Height, Session.Aspect, P.FrameScale);
            double factor = VideoFormats.UpscaleFactor(Math.Min(cropW, cropH), Math.Min(outSize.Width, outSize.Height));
            string zoomNote = "";
            if (region == null && P.AutoZoom && !P.WholeScreen)
            {
                var (zw, zh) = VideoFormats.ZoomCrop(cropW, cropH, P.ZoomFactor, Session.Aspect);
                double zf = VideoFormats.UpscaleFactor(Math.Min(zw, zh), Math.Min(outSize.Width, outSize.Height));
                if (zf > factor + 0.05) zoomNote = Loc.T($" (×{zf:0.0} while zoomed)", $" (×{zf:0.0} أثناء التكبير)");
            }
            int level = VideoFormats.DetailLevel(factor);
            string verdict = level switch
            {
                0 => Loc.T("1:1 — sharpest", "1:1 — أعلى حدّة"),
                1 => Loc.T("mild upscale", "تكبير بسيط"),
                _ => Loc.T("large upscale — lines will soften", "تكبير كبير — الخطوط هتليّن")
            };
            var pal = Theme.Current;
            specs.Foreground = level == 0 ? pal.SuccessBrush : level == 1 ? (pal.IsDark ? pal.AccentLightBrush : pal.AccentStrongBrush) : pal.WarningBrush;
            specs.Text = Loc.T(
                    $"Screen detail {cropW}×{cropH} → output {outSize.Width}×{outSize.Height} · ×{factor:0.0} upscale{zoomNote} · {verdict} · {P.Fps} fps",
                    $"تفاصيل الشاشة \u2066{cropW}×{cropH}\u2069 ← الإخراج \u2066{outSize.Width}×{outSize.Height}\u2069 · تكبير ×{factor:0.0}{zoomNote} · {verdict} · {P.Fps} إطار")
                + (P.Mode == RecordMode.Project ? " · " + Loc.T("Editable project", "مشروع قابل للتحرير") : "");
            if (detailButton != null)
            {
                // One click to the size that matches the real detail.
                // Prioritize Native 1:1 when the user chose Full Color 4:4:4 or Best quality.
                bool preferNative = P.Codec == VideoCodec.Hevc444 || P.Quality == 2;
                bool toPlatform = region == null && !preferNative && factor > 1.35 && P.ShortSide != 720;
                bool toNative = !toPlatform && P.ShortSide != 0 && level > 0;
                detailButton.Visibility = toPlatform || toNative ? Visibility.Visible : Visibility.Collapsed;
                detailButton.Content = toPlatform
                    ? Loc.T("Tune for platforms: 720p · 30 fps · Balanced", "اضبط للمنصات: 720p · 30 إطار · متوازنة")
                    : Loc.T("Switch to Native 1:1 (sharpest)", "التحويل إلى الأصلية 1:1 (أعلى حدّة)");
                detailButton.Tag = toPlatform ? 720 : 0;
            }
        }
        if (qualityHintText != null) qualityHintText.Text = QualityHint();
        if (codecHintText != null) codecHintText.Text = CodecHint();
        if (resHintText != null)
        {
            string? h = ResolutionHint();
            resHintText.Text = h ?? "";
            resHintText.Visibility = h == null ? Visibility.Collapsed : Visibility.Visible;
        }
        updating = false;
    }

    private static bool Same(Profile a, Profile b) => System.Text.Json.JsonSerializer.Serialize(a.Clone("")) == System.Text.Json.JsonSerializer.Serialize(b.Clone(""));

    public static string Seconds(double v) => Loc.Arabic ? $"‎{v:0.0}‎ ث" : $"{v:0.0} s";

    private static string ShapeName(int w, int h) => w == 0 ? Loc.T("Whole screen", "الشاشة كاملة") : $"{w}:{h}";
    private static readonly (int W, int H)[] OtherShapes = [(3, 4), (4, 3), (21, 9), (0, 0)];

    // ---------- header ----------

    /// <summary>True while the fixed custom region is the source; mouse-follow settings stay saved and untouched.</summary>
    private static bool RegionActive => S.UseCustomRegion && S.LastRegion != null;

    /// <summary>Open the region picker on the chosen monitor; confirming switches the source to that fixed region.</summary>
    private void PickRegion()
    {
        var monitor = Session.Monitor;
        if (RegionPicker.Show(window, monitor, S.LastRegion) is { } picked)
            Change(() => { S.LastRegion = picked; S.UseCustomRegion = true; }, true);
        else if (!RegionActive) window.Go(0); // cancelled: the choice falls back to follow, exactly as before
    }

    private (string Name, string Detail, bool App, IntPtr Win, System.Drawing.Rectangle Monitor) SourceInfo()
    {
        if (RegionActive)
        {
            var bounds = Session.Monitor;
            var r = S.LastRegion!.Normalized(bounds.Width, bounds.Height);
            return (Loc.T("Custom region", "منطقة مخصصة من الشاشة"), $"‎{r.W}×{r.H} · " + Loc.T("fixed", "ثابتة"), false, IntPtr.Zero, bounds);
        }
        bool app = !string.IsNullOrEmpty(S.AppExe);
        var win = app ? WindowList.Find(S.AppExe!, Session.ChosenWindow) : IntPtr.Zero;
        var screens = System.Windows.Forms.Screen.AllScreens;
        int monitor = Math.Max(0, Array.FindIndex(screens, x => x.DeviceName == (S.Monitor ?? System.Windows.Forms.Screen.PrimaryScreen!.DeviceName)));
        string name = app ? S.AppName ?? S.AppExe! : screens.Length > 1 ? Loc.T($"Screen {monitor + 1}", $"الشاشة {monitor + 1}") : Loc.T("Whole screen", "الشاشة كاملة");
        string detail = app
            ? win == IntPtr.Zero ? Loc.T("not open right now", "غير مفتوح الآن")
                : S.AppOnlyWindow ? Loc.T("this window only", "هذه النافذة فقط")
                : Loc.T("only this program", "هذا البرنامج فقط")
            : Loc.T("everything on the screen", "كل ما يظهر على الشاشة");
        return (name, detail, app, win, screens[monitor].Bounds);
    }

    private UIElement SourceButton()
    {
        var p = Theme.Current;
        var (name, detail, app, win, _) = SourceInfo();
        string? path = win != IntPtr.Zero ? WindowList.PathOf(WindowList.ProcessOf(win)) : null;
        ImageSource? icon = SourcePicker.IconOf(path);
        UIElement badge = icon != null ? new Image { Source = icon, Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center }
            : new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(7), Background = p.BrushOf(p.Accent, 0.18), VerticalAlignment = VerticalAlignment.Center, Child = Icons.Svg(app ? Icons.AppWindow : Icons.Monitor, 13, p.AuroraTextBrush) };
        var nameText = new TextBlock { Text = name, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = p.AuroraTextBrush, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var detailText = new TextBlock { Text = detail, FontSize = 9.5, Foreground = app && win == IntPtr.Zero ? Ui.Amber : p.AuroraMutedBrush, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var texts = Ui.Stack(-1, nameText, detailText);
        texts.VerticalAlignment = VerticalAlignment.Center;
        texts.Margin = new Thickness(7, 0, 6, 0);
        var chevron = Icons.Svg(Icons.ChevronDown, 13, p.AuroraMutedBrush);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(badge.At(0, 0));
        grid.Children.Add(texts.At(0, 1));
        grid.Children.Add(chevron.At(0, 2));
        return Ui.GlassPill(grid, radius: 12, padding: new Thickness(9, 0, 8, 0), sheen: true)
            .With(b => b.Height = 40)
            .Tip(Loc.T("Change source", "تغيير المصدر"))
            .Clickable(Loc.T("Change source", "تغيير المصدر"), () => { if (SourcePicker.Choose(window)) window.Go(0); });
    }

    // ---------- preview ----------

    private UIElement Preview()
    {
        var p = Theme.Current;
        var (name, _, app, win, monitor) = SourceInfo();
        var region = RegionActive ? S.LastRegion!.Normalized(monitor.Width, monitor.Height) : null;
        double frameAspect = region != null ? (double)region.W / region.H : P.WholeScreen ? 0 : (double)P.AspectW / P.AspectH;
        double imageAspect = (double)monitor.Width / monitor.Height;
        double scale = P.FrameScale;

        var picture = new Image { Stretch = Stretch.Uniform };
        var overlay = new Canvas { IsHitTestVisible = false };
        var dimBrush = Ui.Frozen(0, 0, 0, 140);
        var dims = Enumerable.Range(0, 4).Select(_ => new Border { Background = dimBrush }).ToArray();
        foreach (var d in dims) overlay.Children.Add(d);
        var frame = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), BorderBrush = p.AccentBrush,
            Effect = new DropShadowEffect { Color = p.Accent, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.35 }
        };
        overlay.Children.Add(frame);
        var safe = new Rectangle { Stroke = p.WarningBrush, StrokeThickness = 1.5, StrokeDashArray = [6, 4], Visibility = Visibility.Collapsed };
        overlay.Children.Add(safe);
        Border? camBubble = null;
        if (S.UseWebcam)
        {
            camBubble = new Border
            {
                Background = p.BgElevatedBrush, BorderBrush = Brushes.White, BorderThickness = new Thickness(2),
                Child = Icons.Svg(Icons.Camera, 22, p.TextSecondaryBrush)
            };
            overlay.Children.Add(camBubble);
        }

        var headingBadge = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 5, 10, 5),
            Background = Ui.Frozen(0, 0, 0, 150), BorderThickness = new Thickness(1), BorderBrush = Ui.Frozen(255, 255, 255, 34),
            Margin = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Child = Ui.Line(6,
                new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = p.RecordRedBrush, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = Loc.T("New recording", "تسجيل جديد"), FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = Loc.T(" — live preview", " — معاينة حية"), FontSize = 11, Foreground = Ui.Frozen(255, 255, 255, 175), VerticalAlignment = VerticalAlignment.Center })
        };

        string caption = region != null
            ? Loc.T($"Custom region {region.W}×{region.H} · fixed", $"منطقة مخصصة \u2066{region.W}×{region.H}\u2069 · ثابتة")
            : P.WholeScreen
            ? Loc.T("The whole screen is recorded", "تُسجَّل الشاشة كاملة")
            : Loc.T($"The frame follows your mouse · {P.AspectW}:{P.AspectH}", $"الإطار يتبع الفأرة · {P.AspectW}:{P.AspectH}");
        var chip = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5),
            Background = Ui.Frozen(0, 0, 0, 155), BorderThickness = new Thickness(1), BorderBrush = Ui.Frozen(255, 255, 255, 28),
            Margin = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = caption, FontSize = 11.5, Foreground = Brushes.White }
        };
        var empty = Ui.Text(Loc.T("Open the program, then come back here.", "افتح البرنامج، ثم عُد إلى هنا."), 13.5, dim: true)
            .With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; t.TextAlignment = TextAlignment.Center; });
        empty.Visibility = app && win == IntPtr.Zero ? Visibility.Visible : Visibility.Collapsed;

        var stage = new Grid { Children = { picture, overlay, headingBadge, chip, empty } };
        var box = new Border
        {
            CornerRadius = new CornerRadius(16), ClipToBounds = true, MinHeight = 200,
            Background = Ui.Frozen(0x0A, 0x0F, 0x18), BorderThickness = new Thickness(1), BorderBrush = Ui.Frozen(255, 255, 255, 22),
            Child = stage
        };
        var shell = Ui.GlassPanel(box, radius: 22, padding: new Thickness(9), shadow: true);

        void Place(UIElement e, double x, double y, double w, double h)
        {
            Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
            if (e is FrameworkElement f) { f.Width = Math.Max(0, w); f.Height = Math.Max(0, h); }
        }

        void Layout(double aspect, double? centerNormX = null, double? centerNormY = null)
        {
            double sw = stage.ActualWidth, sh = stage.ActualHeight;
            if (sw < 10 || sh < 10) return;
            double iw = Math.Min(sw, sh * imageAspect), ih = iw / imageAspect;
            double ix = (sw - iw) / 2, iy = (sh - ih) / 2;
            double fw, fh, fx, fy;
            if (region != null)
            {
                // The fixed region, exactly where it sits on the monitor.
                fw = iw * region.W / monitor.Width; fh = ih * region.H / monitor.Height;
                fx = ix + iw * region.X / monitor.Width; fy = iy + ih * region.Y / monitor.Height;
            }
            else
            {
                if (aspect <= 0) { fw = iw; fh = ih; }
                else { fh = Math.Min(ih, iw / aspect) * scale; fw = fh * aspect; }
                fx = centerNormX is { } nx ? ix + Math.Clamp(nx * iw - fw / 2, 0, Math.Max(0, iw - fw)) : ix + (iw - fw) / 2;
                fy = centerNormY is { } ny ? iy + Math.Clamp(ny * ih - fh / 2, 0, Math.Max(0, ih - fh)) : iy + (ih - fh) / 2;
            }
            Place(dims[0], ix, iy, iw, fy - iy);
            Place(dims[1], ix, fy + fh, iw, iy + ih - fy - fh);
            Place(dims[2], ix, fy, fx - ix, fh);
            Place(dims[3], fx + fw, fy, ix + iw - fx - fw, fh);
            Place(frame, fx, fy, fw, fh);
            if (P.SafeZones && aspect > 0 && aspect < 0.8)
            {
                var a = FrameOverlay.SafeArea(new System.Drawing.RectangleF((float)fx, (float)fy, (float)fw, (float)fh));
                safe.Visibility = Visibility.Visible;
                Place(safe, a.X, a.Y, a.Width, a.Height);
            }
            else safe.Visibility = Visibility.Collapsed;
            if (camBubble != null)
            {
                double d = Math.Min(fw, fh) * S.Webcam.Size;
                camBubble.CornerRadius = new CornerRadius(S.Webcam.Shape == WebcamShape.Circle ? d / 2 : d * 0.14);
                Place(camBubble, fx + fw * 0.04 + (fw * 0.92 - d) * S.Webcam.X, fy + fh * 0.04 + (fh * 0.92 - d) * S.Webcam.Y, d, d);
            }
        }

        double shownAspect = frameAspect;
        // 3.3.0: live hover preview lets the user feel Frame calmness & Room ahead right in the preview stage.
        CameraRig? hoverRig = null;
        double hoverPtrX = 0.5, hoverPtrY = 0.5;
        bool hovering = false;
        long hoverLastTick = 0;
        double hoverCurX = 0.5, hoverCurY = 0.5;
        void EnsureHoverTimer()
        {
            if (frameAspect <= 0) return;
            hoverTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            if (hoverTimer.IsEnabled) return;
            hoverLastTick = Environment.TickCount64;
            hoverTimer.Tick += (_, _) =>
            {
                long now = Environment.TickCount64;
                double dt = Math.Clamp((now - hoverLastTick) / 1000.0, 0.001, 0.08);
                hoverLastTick = now;
                if (hovering)
                {
                    int rw = 1000, rh = Math.Max(100, (int)Math.Round(1000 / imageAspect));
                    hoverRig ??= new CameraRig(rw, rh) { EdgeMargin = P.EdgeMargin, PanTime = CameraRig.ClampPanSeconds(P.FramePanSeconds) };
                    hoverRig.EdgeMargin = P.EdgeMargin;
                    hoverRig.PanTime = CameraRig.ClampPanSeconds(P.FramePanSeconds);
                    double baseW = Math.Min(rw, rh * frameAspect) * scale;
                    var r = hoverRig.Step(dt, baseW, frameAspect, 1.0, hoverPtrX * rw, hoverPtrY * rh);
                    hoverCurX = r.CenterX / rw; hoverCurY = r.CenterY / rh;
                    Layout(shownAspect, hoverCurX, hoverCurY);
                }
                else
                {
                    // Return smoothly to center on mouse leave.
                    double k = 1 - Math.Exp(-dt / Math.Max(0.10, CameraRig.ClampPanSeconds(P.FramePanSeconds) * 0.6));
                    hoverCurX += (0.5 - hoverCurX) * k;
                    hoverCurY += (0.5 - hoverCurY) * k;
                    if (Math.Abs(hoverCurX - 0.5) < 0.001 && Math.Abs(hoverCurY - 0.5) < 0.001)
                    {
                        hoverCurX = 0.5; hoverCurY = 0.5; hoverRig = null;
                        Layout(shownAspect);
                        hoverTimer?.Stop();
                    }
                    else Layout(shownAspect, hoverCurX, hoverCurY);
                }
            };
            hoverTimer.Start();
        }
        if (region == null && !P.WholeScreen)
        {
            stage.Background = Brushes.Transparent;
            stage.MouseMove += (_, e) =>
            {
                double sw = stage.ActualWidth, sh = stage.ActualHeight;
                if (sw < 10 || sh < 10) return;
                double iw = Math.Min(sw, sh * imageAspect), ih = iw / imageAspect;
                double ix = (sw - iw) / 2, iy = (sh - ih) / 2;
                var pt = e.GetPosition(stage);
                hoverPtrX = Math.Clamp((pt.X - ix) / iw, 0, 1);
                hoverPtrY = Math.Clamp((pt.Y - iy) / ih, 0, 1);
                hovering = true;
                EnsureHoverTimer();
            };
            stage.MouseLeave += (_, _) => { hovering = false; if (hoverTimer != null && !hoverTimer.IsEnabled && (Math.Abs(hoverCurX - 0.5) > 0.001 || Math.Abs(hoverCurY - 0.5) > 0.001)) hoverTimer.Start(); };
        }
        stage.SizeChanged += (_, _) => Layout(shownAspect);
        stage.Loaded += (_, _) =>
        {
            Layout(shownAspect);
            // Animate from the previous shape to this one (~250 ms, in log space so portrait↔landscape feels even).
            if (lastAspect > 0 && frameAspect > 0 && Math.Abs(lastAspect - frameAspect) > 0.01)
            {
                double from = Math.Log(lastAspect), to = Math.Log(frameAspect);
                var start = Environment.TickCount64;
                frameTimer?.Stop();
                frameTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                frameTimer.Tick += (_, _) =>
                {
                    double t = Math.Min(1, (Environment.TickCount64 - start) / 250.0);
                    double ease = 1 - Math.Pow(1 - t, 3);
                    shownAspect = Math.Exp(from + (to - from) * ease);
                    Layout(shownAspect);
                    if (t >= 1) frameTimer.Stop();
                };
                frameTimer.Start();
            }
            lastAspect = frameAspect;
        };

        if (!(app && win == IntPtr.Zero))
            _ = ShowPicture(picture, empty, win, monitor, a => { imageAspect = a; Layout(shownAspect); });
        return shell;
    }

    private async Task ShowPicture(Image target, TextBlock empty, IntPtr winHandle, System.Drawing.Rectangle monitor, Action<double> gotAspect)
    {
        var result = await Task.Run(() =>
        {
            try
            {
                System.Drawing.Bitmap? b = winHandle != IntPtr.Zero ? WindowList.Picture(winHandle) : null;
                if (b == null && winHandle == IntPtr.Zero)
                {
                    b = new System.Drawing.Bitmap(monitor.Width, monitor.Height);
                    using var g = System.Drawing.Graphics.FromImage(b); g.CopyFromScreen(monitor.Location, System.Drawing.Point.Empty, monitor.Size);
                }
                if (b == null) return null;
                using (b)
                {
                    double k = Math.Min(1, 1280.0 / b.Width);
                    using var small = new System.Drawing.Bitmap(b, Math.Max(1, (int)(b.Width * k)), Math.Max(1, (int)(b.Height * k)));
                    var ms = new MemoryStream(); small.Save(ms, System.Drawing.Imaging.ImageFormat.Png); ms.Position = 0; return ms;
                }
            }
            catch (Exception e) { AppLog.Write("Source picture: " + e.Message); return null; }
        });
        if (result == null)
        {
            empty.Text = Loc.T("No picture of this window yet", "لا توجد صورة لهذه النافذة بعد");
            empty.Visibility = Visibility.Visible;
            return;
        }
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit(); image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; image.StreamSource = result; image.EndInit(); image.Freeze(); result.Dispose();
        target.Source = image;
        gotAspect((double)image.PixelWidth / image.PixelHeight);
    }

    // ---------- shape rail (the shape lives here, and only here) ----------

    private UIElement ShapeRail()
    {
        var p = Theme.Current;
        var shapes = new (int W, int H, string Name)[]
        {
            (9, 16, Loc.T("Portrait", "طولي")),
            (16, 9, Loc.T("Landscape", "عرضي")),
            (1, 1, Loc.T("Square", "مربع")),
            (4, 5, Loc.T("Post", "منشور"))
        };
        var others = new (int W, int H, string Ratio, string Name)[]
        {
            (3, 4, "3:4", Loc.T("Tall", "طولي")),
            (4, 3, "4:3", Loc.T("Classic", "كلاسيك")),
            (21, 9, "21:9", Loc.T("Cinema", "سينما")),
            (0, 0, Loc.T("Full", "كاملة"), Loc.T("Screen", "الشاشة"))
        };
        bool other = OtherShapes.Contains((P.AspectW, P.AspectH));
        var stack = Ui.Stack(5, Ui.Text(Loc.T("Shape", "الشكل"), 11, dim: true, bold: true)
            .With(t => t.HorizontalAlignment = HorizontalAlignment.Center));
        stack.VerticalAlignment = VerticalAlignment.Center;
        foreach (var (w, h, name) in shapes)
            stack.Children.Add(Ui.ShapeRailItem($"{w}:{h}", name, w, h, !RegionActive && P.AspectW == w && P.AspectH == h,
                () => Change(() => { (P.AspectW, P.AspectH) = (w, h); S.UseCustomRegion = false; }, true), $"{name} {w}:{h}")); // a shape means mouse-follow
        // "Other" unfolds the remaining shapes inside the rail itself, so no
        // popup ever floats over the preview; a selected other shape keeps
        // them unfolded so its dot stays visible.
        var sub = Ui.Stack(5);
        foreach (var (w, h, ratio, name) in others)
            sub.Children.Add(Ui.ShapeRailItem(ratio, name, w, h, !RegionActive && P.AspectW == w && P.AspectH == h,
                () => Change(() => { (P.AspectW, P.AspectH) = (w, h); S.UseCustomRegion = false; }, true), ShapeName(w, h))); // a shape means mouse-follow
        sub.Visibility = otherShapesOpen || other ? Visibility.Visible : Visibility.Collapsed;
        var otherItem = Ui.ShapeRailItem("", Loc.T("Other", "أخرى"), 3, 4, false,
            () => { otherShapesOpen = sub.Visibility != Visibility.Visible; sub.Visibility = otherShapesOpen ? Visibility.Visible : Visibility.Collapsed; },
            Loc.T("More shapes", "أشكال أخرى"), marked: other, isOther: true);
        stack.Children.Add(otherItem);
        stack.Children.Add(sub);
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = stack
        };
        return Ui.GlassPanel(scroll, radius: 22, padding: new Thickness(6, 8, 6, 8), shadow: true);
    }

    // ---------- mic meter (live while this page is open) ----------

    private void StartMeter()
    {
        StopMeter();
        if (!S.UseMicrophone || micRow == null) return;
        try
        {
            var clock = new RecordingClock(); clock.Start();
            var mic = meterMic = new AudioInput(false, S.MicrophoneId, clock);
            var pill = micRow;
            var samples = new float[2400]; double shown = 0; int ticks = 0;
            meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            meterTimer.Tick += (_, _) =>
            {
                mic.Timeline.Read(samples); float peak = 0; foreach (var v in samples) peak = Math.Max(peak, Math.Abs(v));
                shown = Math.Max(MiniBar.Meter(peak), shown * 0.8);
                Ui.UpdatePillMeter(pill, shown);
                if (++ticks == 40 && mic.Received == 0)
                    window.Notice(Loc.T("No sound is arriving from the microphone. Check Windows Settings > Privacy > Microphone.", "لا يصل صوت من الميكروفون. راجع إعدادات ويندوز > الخصوصية > الميكروفون."), Ui.Amber);
            };
            meterTimer.Start();
        }
        catch (Exception e) { AppLog.Write("Mic meter: " + e.Message); StopMeter(); }
    }
    private void StopMeter() { meterTimer?.Stop(); meterTimer = null; meterMic?.Dispose(); meterMic = null; }

    // ---------- more options ----------

    private UIElement Presets()
    {
        var presets = new WrapPanel();
        foreach (var preset in Profile.BuiltIn().Concat(S.Presets))
        {
            bool on = preset.Name == P.Name && Same(preset, P);
            string display = preset.Name switch
            {
                "Reels" => Loc.T("Reels for platforms (720p · 30 fps)", "ريلز للمنصات (720p · 30 إطار)"),
                "YouTube" => Loc.T("Smooth YouTube (60 fps)", "يوتيوب سلس (60 إطار)"),
                _ => preset.Name
            };
            var b = Ui.SvgButton(preset.AspectH > preset.AspectW ? Icons.Frame : Icons.Monitor, display, () => Change(() => S.Current = preset.Clone(), true), primary: on, size: 12.5);
            b.Margin = new Thickness(0, 0, 6, 6);
            if (S.Presets.Contains(preset))
            {
                var menu = new ContextMenu();
                var delete = new MenuItem { Header = Loc.T("Delete this preset", "حذف هذا الإعداد") };
                delete.Click += (_, _) => Change(() => { S.Presets.Remove(preset); window.RebuildPresets(); }, true);
                menu.Items.Add(delete);
                b.ContextMenu = menu;
                b.ToolTip = Loc.T("Right-click to delete", "انقر بالزر الأيمن للحذف");
            }
            presets.Children.Add(b);
        }
        var addPreset = Ui.SvgButton(Icons.Plus, Loc.T("Save current", "حفظ الحالي"), SavePreset, size: 12.5)
            .Tip(Loc.T("Save current settings as preset", "حفظ الإعدادات الحالية كقالب"));
        addPreset.Margin = new Thickness(0, 0, 0, 6);
        presets.Children.Add(addPreset);
        return presets;
    }

    private UIElement ModeCard() => Ui.Card(Loc.T("Mode & presets", "الوضع والقوالب"), Icons.Sparkles,
        Loc.T("A finished video, or a project you can edit later", "فيديو جاهز، أو مشروع تحرّره بعدين"),
        Ui.Row(Loc.T("Save as editable project", "حفظ كمشروع قابل للتحرير"),
            Ui.Switch(P.Mode == RecordMode.Project, v => Change(() => P.Mode = v ? RecordMode.Project : RecordMode.Video, true)),
            Loc.T("Off = instant MP4, ready to publish", "مغلق = فيديو MP4 جاهز للنشر فورًا")),
        Presets());

    private UIElement? ProgramCard()
    {
        if (string.IsNullOrEmpty(S.AppExe)) return null;
        return Ui.Card(Loc.T("Recording one program", "تسجيل برنامج واحد"), Icons.AppWindow,
            Loc.T("Everything else stays out of the video", "كل ما عداه يبقى خارج الفيديو"),
            Ui.Row(Loc.T("Other windows", "النوافذ الأخرى"), Ui.Choices([(Loc.T("Blur", "تمويه"), HideStyle.Blur), (Loc.T("Darken", "تعتيم"), HideStyle.Dim), (Loc.T("Black", "أسود"), HideStyle.Black)], S.Hide, v => Change(() => S.Hide = v), 11)),
            Ui.Row(Loc.T("When minimized or covered", "عند تصغير البرنامج أو تغطيته"), Ui.Choices([(Loc.T("Pause", "إيقاف مؤقت"), AwayAction.Pause), (Loc.T("Hide screen", "إخفاء الشاشة"), AwayAction.Hide)], S.Away, v => Change(() => S.Away = v), 11)),
            Ui.Row(Loc.T("Hide mouse outside program", "إخفاء مؤشر الفأرة خارج البرنامج"), Ui.Switch(S.HideCursorOutside, v => Change(() => S.HideCursorOutside = v))));
    }

    private UIElement FrameZoomCard()
    {
        frameSlider = Ui.Slider(15, 100, P.FrameScale * 100, v => $"{v:0}%", v => Change(() => P.FrameScale = v / 100));
        return Ui.Card(Loc.T("Frame & zoom", "الإطار والتكبير"), Icons.Frame,
            Loc.T("How the frame follows you", "كيف يتبعك الإطار"),
            Ui.Row(Loc.T("Show the frame while recording", "إظهار الإطار أثناء التسجيل"), Ui.Switch(S.ShowFrame, v => Change(() => S.ShowFrame = v)), Loc.T("Never appears in the video", "لا يظهر في الفيديو أبدًا")),
            Ui.Row(Loc.T("Frame size", "حجم الإطار"), frameSlider, Loc.T("Smaller = closer", "أصغر = أقرب")),
            Ui.Row(Loc.T("Reels safe area", "المنطقة الآمنة للريلز"), Ui.Switch(P.SafeZones, v => Change(() => P.SafeZones = v, true)),
                Loc.T("Shown on portrait shapes", "تظهر مع الأشكال الطولية")),
            Ui.Row(Loc.T("Zoom strength", "قوة التكبير"), Ui.Slider(1.2, 3, P.ZoomFactor, v => $"×{v:0.0}", v => Change(() => P.ZoomFactor = v))));
    }

    private string QualityHint()
    {
        var size = Session.OutputSize;
        int mean = VideoFileWriter.Bitrate(size.Width, size.Height, P.Fps, P.Codec, P.Quality);
        int peak = VideoFormats.EncoderMaxBitrate(mean);
        string encTag = P.Codec == VideoCodec.Hevc444
            ? $" · {Ffmpeg444.ActiveEncoderName(S.AllowHardwareEncoder) ?? Loc.T("fallback", "بديل")}"
            : "";
        return Loc.T($"Peak-VBR{encTag}: mean {mean / 1e6:0.00}, peak {peak / 1e6:0.00} Mbit/s (≈{mean * 60.0 / 8e6:0} MB/min; encoder may vary under the cap)",
            $"Peak-VBR{encTag}: متوسط {mean / 1e6:0.00} وذروة {peak / 1e6:0.00} ميجابت/ث (نحو {mean * 60.0 / 8e6:0} ميجا/دقيقة؛ قد يختلف فعليًا تحت السقف)");
    }

    private string CodecHint()
    {
        if (P.Codec == VideoCodec.Hevc444)
        {
            if (Ffmpeg444.Available)
            {
                string enc = Ffmpeg444.ActiveEncoderName(S.AllowHardwareEncoder) ?? "HEVC 4:4:4";
                return Loc.T($"{enc}: preserves full color fidelity on thin colored lines, diagrams, and small text. Use 'Upload copy' in Library for social platforms.",
                             $"{enc}: يحفظ دقة وألوان الخطوط الرفيعة والرسومات والنصوص الصغيرة كاملةً. استخدم «نسخة للرفع» في المكتبة عند النشر على المنصات.");
            }
            return Loc.T("FFmpeg not found — recording will fall back to standard HEVC/H.264 until FFmpeg is installed.",
                         "لم يُعثر على FFmpeg — سيستخدم البرنامج HEVC/H.264 القياسي حتى يُثبَّت FFmpeg.");
        }
        return Loc.T("Standard MP4 uses 4:2:0 color subsampling, which softens thin colored lines on dark backgrounds. Choose 'Full Color 4:4:4' for razor-sharp lines and UI text.",
                     "ملف MP4 القياسي يضغط الألوان (4:2:0) مما يبهّت الخطوط الملونة الرفيعة على الخلفيات الداكنة. اختر «ألوان كاملة 4:4:4» لأوضح خطوط ونصوص.");
    }

    private string? ResolutionHint()
    {
        var mon = Session.CaptureMonitor;
        if (Session.RegionOn(mon) is { } region)
            return P.Mode == RecordMode.Project
                ? Loc.T("Applied on export", "تُطبَّق عند التصدير")
                : P.ShortSide == 0
                    ? Loc.T($"{region.W}×{region.H}: the fixed region pixel-for-pixel", $"\u2066{region.W}×{region.H}\u2069: المنطقة الثابتة مطابقة للبكسلات")
                    : Loc.T($"The fixed {region.W}×{region.H} region is scaled to the chosen size", $"تُعاد تحجيم المنطقة الثابتة \u2066{region.W}×{region.H}\u2069 إلى الحجم المختار");
        var (nw, nh) = VideoFormats.NativeOutput(mon.Width, mon.Height, Session.Aspect);
        int nativeShort = Math.Min(nw, nh);
        return P.Mode == RecordMode.Project
            ? Loc.T("Applied on export", "تُطبَّق عند التصدير")
            : P.ShortSide == 0
                ? (VideoFormats.NativeFits(mon.Width, mon.Height, Session.Aspect)
                    ? Loc.T($"{nw}×{nh}: pixel-for-pixel at full frame size, zoom off, no studio background", $"{nw}×{nh}: مطابقة للبكسلات مع حجم إطار 100٪ وبدون تقريب أو خلفية استوديو")
                    : Loc.T($"Source exceeds 4096 px; output is scaled to {nw}×{nh}", $"المصدر يتجاوز 4096 بكسل؛ يُعاد تحجيم الناتج إلى {nw}×{nh}"))
                : P.ShortSide > nativeShort
                    ? Loc.T($"Upscales {nw}×{nh} screen pixels — 'Native 1:1' gives sharper lines", $"تُكبّر بكسلات الشاشة (\u2066{nw}×{nh}\u2069) — خيار «الأصلية 1:1» يعطي خطوطًا أحدّ")
                    : null;
    }

    private UIElement VideoCard()
    {
        string? resHint = ResolutionHint();
        var resRow = Ui.Row(Loc.T("Resolution", "الدقة"), Ui.Combo([
                (Loc.T("Native 1:1 (sharpest)", "الأصلية 1:1 (أعلى حدّة)"), 0),
                ("720p", 720),
                ("1080p", 1080),
                ("1440p (2K)", 1440),
                ("2160p (4K)", 2160)], P.ShortSide, v => Change(() => P.ShortSide = v, true), width: 196),
                resHint ?? " ", out resHintText);
        if (resHint == null && resHintText != null) resHintText.Visibility = Visibility.Collapsed;
        var qualityRow = Ui.Row(Loc.T("Quality", "الجودة"), Ui.Combo([(Loc.T("Smaller file", "ملف أصغر"), 0), (Loc.T("Balanced", "متوازنة"), 1), (Loc.T("Best", "أعلى جودة"), 2)], P.Quality, v => Change(() => P.Quality = v, true)),
                QualityHint(), out qualityHintText);
        return Ui.Card(Loc.T("Video", "الفيديو"), Icons.Video,
            Loc.T("Size, smoothness and file", "الحجم والسلاسة والملف"),
            Ui.Row(Loc.T("Studio background", "خلفية الاستوديو"), Ui.Combo([
                (Loc.T("None (full frame)", "بدون (ملء الإطار)"), CanvasBackground.None),
                (Loc.T("Violet Indigo", "بنفسجي نيلي"), CanvasBackground.VioletIndigo),
                (Loc.T("Ocean Teal", "أزرق محيطي"), CanvasBackground.OceanTeal),
                (Loc.T("Warm Sunset", "غروب دافئ"), CanvasBackground.WarmSunset),
                (Loc.T("Dark Carbon", "كربون داكن"), CanvasBackground.DarkCarbon),
                (Loc.T("Blurred Screen", "تمويه الشاشة"), CanvasBackground.BlurredScreen)],
                P.Canvas.Background, v => Change(() => P.Canvas.Background = v))),
            resRow,
            Ui.Row(Loc.T("Frames per second", "الإطارات في الثانية"), Ui.Combo([("24", 24), ("30", 30), ("60", 60)], P.Fps, v => Change(() => P.Fps = v))),
            qualityRow,
            Ui.Row(Loc.T("Video codec", "نوع الفيديو"), Ui.Combo([
                (Loc.T("H.264 (universal)", "H.264 (متوافق مع الكل)"), VideoCodec.H264),
                (Loc.T("H.265 / HEVC (smaller file)", "H.265 / HEVC (حجم أصغر)"), VideoCodec.Hevc),
                (Loc.T("Full Color 4:4:4 (sharpest lines & text)", "ألوان كاملة 4:4:4 (أوضح خطوط ونصوص)"), VideoCodec.Hevc444)],
                P.Codec, v => Change(() => P.Codec = v), width: 230),
                CodecHint(), out codecHintText),
            Ui.Row(Loc.T("Lock 1:1 pixels while panning", "تثبيت البكسل 1:1 أثناء حركة الإطار"), Ui.Switch(P.CrispPan, v => Change(() => P.CrispPan = v)),
                Loc.T("Keeps moving text razor-sharp in Native 1:1; off gives smoother sub-pixel motion",
                      "يبقي النص متحركًا بأقصى حدّة في الأصلية 1:1؛ إيقافه يعطي حركة أنعم")));
    }

    private UIElement SoundCard()
    {
        if (!S.UseMicrophone && !S.UseSystem)
            return Ui.Card(Loc.T("Sound", "الصوت"), Icons.Volume, null,
                Ui.Text(Loc.T("Turn on Mic or PC sound above to set devices and volumes.", "فعّل الميكروفون أو صوت الجهاز بالأعلى لضبط الأجهزة والقوة."), 12.5, dim: true));
        var microphones = AudioDevice.Microphones().Select(d => (d.Name, (string?)d.Id)).Prepend((Loc.T("Windows default", "الافتراضي في ويندوز"), null)).ToList();
        return Ui.Card(Loc.T("Sound", "الصوت"), Icons.Volume,
            Loc.T("Devices and volumes", "الأجهزة وقوة الصوت"),
            !S.UseMicrophone ? null : Ui.Stack(12,
                Ui.Row(Loc.T("Microphone", "الميكروفون"), Ui.Combo(microphones, S.MicrophoneId, v => Change(() => S.MicrophoneId = v, true))),
                Ui.Row(Loc.T("Microphone volume", "قوة صوت الميكروفون"), Ui.Slider(0, 200, S.MicVolume * 100, v => $"{v:0}%", v => Change(() => S.MicVolume = v / 100))),
                Ui.Row(Loc.T("Reduce noise", "تقليل الضوضاء"), Ui.Switch(S.CleanVoice, v => Change(() => S.CleanVoice = v))),
                P.Mode == RecordMode.Video ? Ui.Row(Loc.T("Even out the voice", "توحيد مستوى الصوت"), Ui.Switch(S.AutoLevel, v => Change(() => S.AutoLevel = v))) : null),
            S.UseSystem ? Ui.Row(Loc.T("PC volume", "قوة صوت الجهاز"), Ui.Slider(0, 200, S.SystemVolume * 100, v => $"{v:0}%", v => Change(() => S.SystemVolume = v / 100))) : null);
    }

    private UIElement EffectsCard() => Ui.Card(Loc.T("Mouse and keyboard", "الفأرة ولوحة المفاتيح"), Icons.Keyboard,
        Loc.T("What the viewer sees of your hands", "ما يراه المشاهد من يدك"),
        Ui.Row(Loc.T("Show the cursor", "إظهار المؤشر"), Ui.Switch(P.Cursor, v => Change(() => P.Cursor = v))),
        Ui.Row(Loc.T("Smooth cursor path", "تنعيم حركة المؤشر"), Ui.Switch(P.SmoothCursor, v => Change(() => P.SmoothCursor = v))),
        Ui.Row(Loc.T("Cursor size", "حجم المؤشر"), Ui.Slider(1, 3, P.CursorScale, v => $"×{v:0.0}", v => Change(() => P.CursorScale = v))),
        Ui.Row(Loc.T("Highlight the cursor", "هالة حول المؤشر"), Ui.Switch(P.Halo, v => Change(() => P.Halo = v))),
        Ui.Row(Loc.T("Click effect", "مؤثر النقر"), Ui.Switch(P.Ripple, v => Change(() => P.Ripple = v))),
        Ui.Row(Loc.T("Show shortcuts", "إظهار الاختصارات"), Ui.Switch(P.Keys, v => Change(() => P.Keys = v))),
        Ui.Row(Loc.T("3D Tactile Keycaps", "مفاتيح 3D بارزة"), Ui.Switch(P.TactileKeys, v => Change(() => P.TactileKeys = v))));

    private UIElement WebcamCard()
    {
        var cameras = S.UseWebcam ? CameraDevice.All() : [];
        return Ui.Card(Loc.T("Webcam settings", "إعدادات الكاميرا"), Icons.Camera, null,
            !S.UseWebcam ? Ui.Text(Loc.T("Turn on Camera above to configure camera device and shape.", "فعّل الكاميرا بالأعلى لضبط الجهاز والشكل."), 12.5, dim: true) :
            cameras.Count == 0 ? Ui.Text(Loc.T("No camera was found.", "لا توجد كاميرا متصلة."), 13, dim: true) : Ui.Stack(12,
                Ui.Row(Loc.T("Camera", "الجهاز"), Ui.Combo(cameras.Select(c => (c.Name, (string?)c.Link)), S.WebcamLink ?? cameras[0].Link, v => Change(() => S.WebcamLink = v))),
                Ui.Row(Loc.T("Shape", "الشكل"), Ui.Combo(Shapes, S.Webcam.Shape, v => Change(() => S.Webcam.Shape = v, true))),
                Ui.Row(Loc.T("Place", "الموضع"), Ui.Combo(Corners, (S.Webcam.X, S.Webcam.Y), v => Change(() => (S.Webcam.X, S.Webcam.Y) = v, true))),
                Ui.Row(Loc.T("Size", "الحجم"), Ui.Slider(12, 50, S.Webcam.Size * 100, v => $"{v:0}%", v => Change(() => S.Webcam.Size = v / 100))),
                Ui.Row(Loc.T("Mirror", "عكس الصورة"), Ui.Switch(S.Webcam.Mirror, v => Change(() => S.Webcam.Mirror = v))),
                Ui.Row(Loc.T("Auto-shrink on zoom", "تصغير تلقائي أثناء التكبير"), Ui.Switch(S.Webcam.AutoShrinkOnZoom, v => Change(() => S.Webcam.AutoShrinkOnZoom = v)))));
    }

    public static (string, (double, double))[] Corners =>
        [(Loc.T("Bottom right", "أسفل اليمين"), (1, 1)), (Loc.T("Bottom left", "أسفل اليسار"), (0, 1)), (Loc.T("Top right", "أعلى اليمين"), (1, 0)), (Loc.T("Top left", "أعلى اليسار"), (0, 0))];
    public static (string, WebcamShape)[] Shapes =>
        [(Loc.T("Circle", "دائرة"), WebcamShape.Circle), (Loc.T("Rounded", "مستطيل بحواف ناعمة"), WebcamShape.Rounded), (Loc.T("Square", "مربع"), WebcamShape.Square)];

    private UIElement MoreOptionsGrid()
    {
        UIElement?[] all = [ModeCard(), ProgramCard(), FrameZoomCard(), VideoCard(), SoundCard(), EffectsCard(), WebcamCard()];
        var cards = all.Where(x => x != null).Cast<UIElement>().ToList();
        var colA = Ui.Stack(12);
        var colB = Ui.Stack(12);
        for (int i = 0; i < cards.Count; i++)
            (i % 2 == 0 ? colA : colB).Children.Add(cards[i]);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(colA.At(0, 0));
        g.Children.Add(colB.At(0, 2));
        return g;
    }

    private static Border CompactSlider(string label, double min, double max, double value, Func<double, string> show, Action<double> changed, double step, string? tip = null)
    {
        var p = Theme.Current;
        var title = new TextBlock
        {
            Text = label, FontSize = 11, Foreground = p.AuroraTextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var val = new TextBlock
        {
            Text = show(value), FontSize = 11.5, FontWeight = FontWeights.Bold,
            Foreground = p.IsDark ? p.AccentLightBrush : p.AccentStrongBrush,
            FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(title.At(0, 0));
        head.Children.Add(val.At(0, 1));
        var s = new Slider
        {
            Minimum = min, Maximum = max, Value = value,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            IsMoveToPointEnabled = true, TickFrequency = step, IsSnapToTickEnabled = true,
            SmallChange = step, LargeChange = step * 2, Height = 22,
            // Thumb radius on both sides: at min/max half the thumb used to be
            // clipped by the pill edge (reported on 3.2.1, Frame calmness 0.70s).
            Margin = new Thickness(11, 0, 11, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(s, label);
        s.ValueChanged += (_, e) => { val.Text = show(e.NewValue); changed(e.NewValue); };
        var box = Ui.GlassPill(Ui.Stack(1, head, s), radius: 12, padding: new Thickness(10, 4, 10, 2), sheen: false)
            .With(b => b.Height = 48);
        if (tip != null) box.ToolTip = tip;
        return box;
    }

    // ---------- page ----------

    public UIElement View()
    {
        updating = true;
        var p = Theme.Current;
        frameSlider = null;
        bool more = S.MoreOptionsOpen;

        // TOP: Hero live screen preview + specs strip + vertical glass shape rail (zero scroll!)
        specs = Ui.Text("", 11.5, dim: true).With(t =>
        {
            t.VerticalAlignment = VerticalAlignment.Center;
            t.TextWrapping = TextWrapping.Wrap;
        });
        detailButton = Ui.SvgButton(Icons.Sparkles, "", () =>
        {
            int side = detailButton?.Tag is int v ? v : 720;
            if (side == 0)
            {
                // Keep the user's chosen quality, codec and FPS — just remove the upscale.
                Change(() => P.ShortSide = 0, true);
            }
            else
            {
                // One click to the platform-ready size at 30 fps.
                Change(() => { P.ShortSide = 720; if (P.Fps > 30) P.Fps = 30; P.Quality = 1; P.Codec = VideoCodec.H264; }, true);
            }
        }, size: 11.5).Tip(Loc.T("Match the output to the real screen detail — sharper picture without upscale blur",
            "طابِق الإخراج مع تفاصيل الشاشة الحقيقية — صورة أحدّ بدون تمويه التكبير"));
        detailButton.VerticalAlignment = VerticalAlignment.Center;
        detailButton.Margin = new Thickness(8, 0, 8, 0);
        var footerFree = Ui.Text("", 11.5, dim: true).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        SettingsPage.UpdateFreeSpace(footerFree, shortForm: true);
        var footerGrid = new Grid();
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.Children.Add(specs.At(0, 0));
        footerGrid.Children.Add(detailButton.At(0, 1));
        footerGrid.Children.Add(footerFree.At(0, 2));
        var footer = Ui.GlassPanel(footerGrid, radius: 14, padding: new Thickness(14, 7, 14, 7), shadow: false);
        footer.Margin = new Thickness(0, 8, 0, 0);

        var previewDock = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        previewDock.Children.Add(footer);
        previewDock.Children.Add(Preview());

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        topRow.Children.Add(previewDock.At(0, 0));
        topRow.Children.Add(ShapeRail().At(0, 2));

        // BOTTOM Row 1: Source picker + 4 compact Aurora toggle pills
        micRow = Ui.CompactTogglePill(Icons.Mic, Loc.T("Mic", "الميكروفون"), S.UseMicrophone,
            v => Change(() => S.UseMicrophone = v, true), meter: true);
        var sysPill = Ui.CompactTogglePill(Icons.Volume, Loc.T("PC sound", "صوت الجهاز"), S.UseSystem, v => Change(() => S.UseSystem = v, true));
        var camPill = Ui.CompactTogglePill(Icons.Camera, Loc.T("Camera", "الكاميرا"), S.UseWebcam, v => Change(() => S.UseWebcam = v, true));
        var zoomPill = Ui.CompactTogglePill(Icons.ZoomIn, Loc.T("Zoom clicks", "تكبير النقرات"), P.AutoZoom, v => Change(() => P.AutoZoom = v, true));

        var row1 = new Grid();
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.28, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.18, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.00, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.90, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.08, GridUnitType.Star) });
        row1.Children.Add(SourceButton().At(0, 0));
        row1.Children.Add(micRow.At(0, 2));
        row1.Children.Add(sysPill.At(0, 4));
        row1.Children.Add(camPill.At(0, 6));
        row1.Children.Add(zoomPill.At(0, 8));

        // BOTTOM Row 2: Always-visible sliders + More options + Vivid crimson Start button
        var leadSlider = CompactSlider(Loc.T("Room ahead of mouse", "المسافة أمام الفأرة"), 5, 40, P.EdgeMargin * 100,
            v => $"{v:0}%", v => Change(() => P.EdgeMargin = v / 100), step: 5);
        // Larger seconds = calmer frame, so the label says calmness, not speed.
        var panSlider = CompactSlider(Loc.T("Frame calmness", "هدوء حركة الإطار"),
            FollowCore.CameraRig.MinPanSeconds, FollowCore.CameraRig.MaxPanSeconds, P.FramePanSeconds,
            v => $"{v:0.00}s", v => Change(() => P.FramePanSeconds = Math.Round(v, 2)), step: 0.01,
            tip: Loc.T("Seconds the frame takes to follow the mouse — larger is calmer and keeps text sharper (0.22s was the old fast behaviour)",
                       "الزمن الذي يستغرقه الإطار في تتبع الفأرة — الأكبر أهدى ويحافظ على حدة النص (0.22 ثانية كان السلوك السريع القديم)"));
        var zoomSlider = CompactSlider(Loc.T("Zoom duration", "مدة التكبير"), 0.5, 6, P.ZoomSeconds,
            Seconds, v => Change(() => P.ZoomSeconds = v), step: 0.5,
            tip: Loc.T("Zoom stays this long after the last click", "يبقى التكبير هذه المدة بعد آخر نقرة"));

        var moreIcon = Icons.Svg(Icons.Sliders, 14, p.AuroraTextBrush);
        moreIcon.VerticalAlignment = VerticalAlignment.Center;
        var moreChevron = Icons.Svg(more ? Icons.ChevronUp : Icons.ChevronDown, 13, p.AuroraMutedBrush);
        moreChevron.VerticalAlignment = VerticalAlignment.Center;
        var moreGrid = new Grid();
        moreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        moreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        moreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var moreText = new TextBlock
        {
            Text = more ? Loc.T("Fewer options", "خيارات أقل") : Loc.T("More options", "خيارات أكثر"),
            FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = p.AuroraTextBrush,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(7, 0, 6, 0)
        };
        moreGrid.Children.Add(moreIcon.At(0, 0));
        moreGrid.Children.Add(moreText.At(0, 1));
        moreGrid.Children.Add(moreChevron.At(0, 2));
        var moreBtn = Ui.GlassPill(moreGrid, radius: 12, padding: new Thickness(8, 0, 8, 0), sheen: true)
            .With(b => b.Height = 48)
            .Tip(more ? Loc.T("Fewer options", "خيارات أقل") : Loc.T("More options", "خيارات أكثر"))
            .Clickable(more ? Loc.T("Fewer options", "خيارات أقل") : Loc.T("More options", "خيارات أكثر"),
                () => { if (!more) scrollToMore = true; Change(() => S.MoreOptionsOpen = !more, true); });

        var hk = S.Hotkeys[Command.Record];
        var chip = hk.IsSet ? new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 2, 6, 2),
            Background = Ui.Frozen(0, 0, 0, 64), BorderThickness = new Thickness(1), BorderBrush = Ui.Frozen(255, 255, 255, 56),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = hk.ToString().Replace(" + ", " "), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FlowDirection = FlowDirection.LeftToRight }
        } : null;
        var recordStyle = (Style)System.Windows.Markup.XamlReader.Parse("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
              <Setter Property="OverridesDefaultStyle" Value="True"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
                <Grid>
                  <Border x:Name="bg" CornerRadius="12" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" Padding="{TemplateBinding Padding}">
                    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                  </Border>
                  <Border x:Name="hover" CornerRadius="12" Background="#1FFFFFFF" IsHitTestVisible="False" Visibility="Collapsed"/>
                  <Border x:Name="focus" CornerRadius="14" BorderThickness="2" BorderBrush="#93C5FD" Margin="-2" IsHitTestVisible="False" Visibility="Collapsed"/>
                </Grid>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="hover" Property="Visibility" Value="Visible"/></Trigger>
                  <Trigger Property="IsPressed" Value="True"><Setter TargetName="bg" Property="Opacity" Value="0.88"/></Trigger>
                  <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="focus" Property="Visibility" Value="Visible"/></Trigger>
                  <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.42"/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate></Setter.Value></Setter>
            </Style>
            """);
        recordButton = new Button
        {
            Style = recordStyle, Height = 48, Padding = new Thickness(14, 0, 14, 0),
            Background = new LinearGradientBrush(p.RecordRed, p.RecordStrong, 45), BorderBrush = p.RecordStrongBrush, Foreground = Brushes.White,
            Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Stretch,
            Effect = new DropShadowEffect { Color = p.RecordStrong, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.40 },
            Content = Ui.Line(9,
                new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = Loc.T("Start recording", "ابدأ التسجيل"), FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                chip)
        };
        System.Windows.Automation.AutomationProperties.SetName(recordButton, Loc.T("Start recording", "ابدأ التسجيل"));
        recordButton.Click += (_, _) => { StopMeter(); _ = Session.Record(); };

        var row2 = new Grid();
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.00, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.00, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.90, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        row2.Children.Add(leadSlider.At(0, 0));
        row2.Children.Add(panSlider.At(0, 2));
        row2.Children.Add(zoomSlider.At(0, 4));
        row2.Children.Add(moreBtn.At(0, 6));
        row2.Children.Add(recordButton.At(0, 8));

        // Source mode, always visible and equally prominent: the mouse-follow
        // frame exactly as before, or a fixed custom region of the screen.
        var sourceMode = Ui.Choices([(Loc.T("Follow mouse", "تتبع الماوس"), false),
            (Loc.T("Custom region", "منطقة مخصصة من الشاشة"), true)], RegionActive,
            v => { if (v) PickRegion(); else Change(() => S.UseCustomRegion = false, true); }, 16);
        sourceMode.HorizontalAlignment = HorizontalAlignment.Left;
        sourceMode.VerticalAlignment = VerticalAlignment.Center;
        var selectRegion = Ui.SvgButton(Icons.Rect, Loc.T("Select region", "تحديد المنطقة"), PickRegion, size: 12.5);
        selectRegion.VerticalAlignment = VerticalAlignment.Center;
        var regionLabel = Ui.Text(RegionActive
            ? Loc.T($"{S.LastRegion!.W}×{S.LastRegion.H} · fixed, 1:1 at Native", $"\u2066{S.LastRegion!.W}×{S.LastRegion.H}\u2069 · ثابتة، 1:1 مع الأصلية")
            : Loc.T("The frame follows your mouse, as always", "الإطار يتبع الفأرة كالمعتاد"), 11.5, dim: true);
        regionLabel.VerticalAlignment = VerticalAlignment.Center;
        var row0 = Ui.Line(10, sourceMode, selectRegion, regionLabel);

        var controlDock = Ui.GlassPanel(Ui.Stack(8, row0, row1, row2), radius: 22, padding: new Thickness(12, 10, 12, 10), shadow: true);

        UIElement root;
        if (!more)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.Children.Add(topRow.At(0));
            grid.Children.Add(controlDock.At(2));
            root = grid;
        }
        else
        {
            topRow.Height = 360;
            var moreGridPanel = MoreOptionsGrid();
            var moreStack = Ui.Stack(12, topRow, controlDock, moreGridPanel);
            moreStack.Margin = new Thickness(0, 0, 8, 8);
            var pageScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 0, -4, 0),
                Content = moreStack
            };
            if (scrollToMore)
            {
                scrollToMore = false;
                pageScroll.Loaded += (_, _) => pageScroll.Dispatcher.InvokeAsync(() =>
                {
                    if (!pageScroll.IsLoaded) return;
                    var pt = controlDock.TranslatePoint(new Point(0, 0), moreStack);
                    pageScroll.ScrollToVerticalOffset(Math.Max(0, pt.Y - 8));
                }, DispatcherPriority.Loaded);
            }
            root = pageScroll;
        }

        updating = false;
        Sync();
        StartMeter();
        return root;
    }

    public void SavePreset()
    {
        var name = Prompt.Ask(window, Loc.T("Name of the preset", "اسم الإعداد"), P.Name);
        if (name == null) return;
        Change(() => { P.Name = name; S.Presets.RemoveAll(p => p.Name == name); S.Presets.Add(P.Clone()); window.RebuildPresets(); }, true);
    }
}

sealed class Prompt : Window
{
    private readonly TextBox box = new() { MinWidth = 320, Padding = new Thickness(10, 7, 10, 7) }; private bool ok;
    private Prompt(Window owner, string question, string value)
    {
        Owner = owner; Title = "Follow Recorder"; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
        Ui.Prepare(this); ShowInTaskbar = false;
        var p = Theme.Current;
        box.Text = value; box.Background = p.BgInputBrush; box.Foreground = p.TextPrimaryBrush; box.BorderBrush = p.BorderHighlightBrush;
        void Accept() { if (string.IsNullOrWhiteSpace(box.Text)) return; ok = true; Close(); }
        var body = Ui.Stack(14, Ui.Text(question, 14.5, bold: true), box, Ui.Line(8, Ui.Button(null, Loc.T("OK", "موافق"), Accept, true), Ui.Button(null, Loc.T("Cancel", "إلغاء"), Close))).With(x => x.Margin = new Thickness(22));
        Content = WindowChromeHelper.WrapChrome(this, body, Ui.Text("Follow Recorder", 12, dim: true), null, false, Close);
        Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        KeyDown += (_, e) => { if (e.Key == Key.Enter) Accept(); if (e.Key == Key.Escape) Close(); };
    }
    public static string? Ask(Window owner, string question, string value = "") { var p = new Prompt(owner, question, value); p.ShowDialog(); return p.ok ? p.box.Text.Trim() : null; }
}
