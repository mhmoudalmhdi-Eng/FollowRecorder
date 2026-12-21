using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FollowCore;

namespace FollowRecorder.UI;

/// <summary>
/// Pick a fixed custom region on one monitor: drag to draw it, drag inside to
/// move it, drag a handle to resize it, or tap a preset size. This is an
/// additional source choice next to mouse-follow, never a replacement for it.
/// The window covers the monitor in real pixels (whatever its scaling), is
/// excluded from capture where Windows supports it, and all coordinates it
/// returns are monitor pixels relative to the monitor's top-left corner.
/// </summary>
sealed class RegionPicker : Window
{
    private enum Drag { None, Create, Move, Resize }

    private readonly System.Drawing.Rectangle monitor;
    private readonly Canvas canvas = new();
    private readonly Border[] dim = new Border[4];
    private readonly Border frame = new();
    private readonly Border[] handles = new Border[8];
    private readonly Border sizeLabel = new();
    private readonly TextBlock sizeText = new();
    private readonly Border toolbar = new();

    private CustomRegion region;
    private CustomRegion? result;
    private bool aspectLock;
    private double lockAspect = 9.0 / 16.0; // height / width, as CustomRegion.WithSize expects
    private Drag drag = Drag.None;
    private int dragHandle = -1;
    private Point dragStart;          // monitor pixels
    private CustomRegion dragRegion = new();

    private RegionPicker(Window? owner, System.Drawing.Rectangle monitor, CustomRegion? initial)
    {
        this.monitor = monitor;
        if (owner is { IsVisible: true }) Owner = owner;
        Title = Loc.T("Select region", "تحديد المنطقة");
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false;
        Cursor = Cursors.Cross;
        Ui.Prepare(this);
        FlowDirection = FlowDirection.LeftToRight; // canvas coordinates stay physical; Arabic text still renders correctly
        region = initial?.Normalized(monitor.Width, monitor.Height)
            ?? CustomRegion.Centered(1280, 720, monitor.Width, monitor.Height);
        lockAspect = (double)region.H / region.W;

        var p = Theme.Current;
        canvas.Background = p.BrushOf(p.MiniBarBg, 0.01); // near-invisible, but receives every click
        for (int i = 0; i < dim.Length; i++)
        {
            dim[i] = new Border { Background = p.BrushOf(p.MiniBarBg, 0.55), IsHitTestVisible = false };
            canvas.Children.Add(dim[i]);
        }
        frame.BorderBrush = p.AccentBrush; frame.BorderThickness = new Thickness(2);
        frame.Background = p.BrushOf(p.Accent, 0.06); frame.IsHitTestVisible = false;
        canvas.Children.Add(frame);
        for (int i = 0; i < handles.Length; i++)
        {
            handles[i] = new Border
            {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(3),
                Background = p.BgElevatedBrush, BorderBrush = p.AccentBrush, BorderThickness = new Thickness(2),
                IsHitTestVisible = false
            };
            canvas.Children.Add(handles[i]);
        }
        sizeText.FontSize = 13; sizeText.FontWeight = FontWeights.Bold;
        sizeText.Foreground = p.MiniBarTextBrush; sizeText.FlowDirection = FlowDirection.LeftToRight;
        sizeLabel.Background = p.BrushOf(p.MiniBarBg, 0.92); sizeLabel.CornerRadius = new CornerRadius(8);
        sizeLabel.Padding = new Thickness(9, 3, 9, 3); sizeLabel.Child = sizeText; sizeLabel.IsHitTestVisible = false;
        canvas.Children.Add(sizeLabel);
        BuildToolbar(p);
        canvas.Children.Add(toolbar);
        Content = canvas;

        canvas.MouseLeftButtonDown += OnDown;
        canvas.MouseMove += OnMove;
        canvas.MouseLeftButtonUp += OnUp;
        canvas.LostMouseCapture += (_, _) => drag = Drag.None;
        PreviewKeyDown += OnKey;
        SizeChanged += (_, _) => Layout();
        Ui.PlacePixels(this, monitor);
        Loaded += (_, _) =>
        {
            Ui.PlacePixels(this, monitor);
            Ui.HideFromCapture(this); // best effort: the picker itself stays out of any capture
            Layout(); Activate(); Focus();
        };
        Layout();
    }

    /// <summary>
    /// Show the picker over <paramref name="monitor"/> (real screen pixels) and
    /// return the confirmed region in monitor-relative pixels, or null when the
    /// user cancels. <paramref name="initial"/> is the region to start from
    /// (null starts from a centred 1280×720, fitted to the monitor).
    /// </summary>
    public static CustomRegion? Show(Window? owner, System.Drawing.Rectangle monitor, CustomRegion? initial)
    {
        var picker = new RegionPicker(owner, monitor, initial);
        picker.ShowDialog();
        return picker.result;
    }

    private void BuildToolbar(ThemePalette p)
    {
        var presets = new List<UIElement>();
        foreach (var (w, h) in CustomRegion.Presets)
        {
            int pw = w, ph = h;
            presets.Add(Ui.Button(null, $"{pw}×{ph}", () => ApplyPreset(pw, ph), size: 12));
        }
        var lockLabel = Ui.Text(Loc.T("Lock aspect", "تثبيت النسبة"), 12.5);
        lockLabel.Foreground = p.MiniBarTextBrush; lockLabel.VerticalAlignment = VerticalAlignment.Center;
        var lockSwitch = Ui.Switch(false, v =>
        {
            aspectLock = v;
            if (v && region.W > 0) lockAspect = (double)region.H / region.W;
        });
        lockSwitch.VerticalAlignment = VerticalAlignment.Center;
        var row1 = Ui.Line(6, [.. presets, lockSwitch, lockLabel]);

        var hint = Ui.Text(Loc.T("Drag to draw the region, drag inside to move it, drag a handle to resize. Double-click or Enter confirms.",
            "اسحب لرسم المنطقة، واسحب داخلها لنقلها، واسحب مقبضًا لتغيير حجمها. النقر المزدوج أو Enter للتأكيد."), 12);
        hint.Foreground = p.MiniBarMutedBrush; hint.VerticalAlignment = VerticalAlignment.Center;
        var row2 = Ui.Line(8, hint,
            Ui.Button(null, Loc.T("Cancel", "إلغاء"), Close),
            Ui.Button(null, Loc.T("Confirm", "تأكيد"), Confirm, primary: true));

        toolbar.Background = p.BrushOf(p.MiniBarBg, 0.94);
        toolbar.BorderBrush = p.BrushOf(p.Accent, 0.55); toolbar.BorderThickness = new Thickness(1);
        toolbar.CornerRadius = new CornerRadius(14); toolbar.Padding = new Thickness(12, 10, 12, 10);
        toolbar.Child = Ui.Stack(8, row1, row2);
        toolbar.MouseLeftButtonDown += (_, e) => e.Handled = true; // toolbar clicks never start a drag
        toolbar.Cursor = Cursors.Arrow;
    }

    private void ApplyPreset(int w, int h)
    {
        // Keep the current centre; a preset larger than the monitor is scaled
        // down proportionally by Centered, never stretched.
        double cx = region.X + region.W / 2.0, cy = region.Y + region.H / 2.0;
        var sized = CustomRegion.Centered(w, h, monitor.Width, monitor.Height);
        sized.X = (int)Math.Round(cx - sized.W / 2.0);
        sized.Y = (int)Math.Round(cy - sized.H / 2.0);
        region = sized.Normalized(monitor.Width, monitor.Height);
        if (aspectLock) lockAspect = (double)region.H / region.W;
        Layout();
    }

    private void Confirm()
    {
        result = region.Normalized(monitor.Width, monitor.Height);
        Close();
    }

    // ---------- coordinates: WPF units <-> monitor pixels ----------

    private double ScaleX => canvas.ActualWidth > 0 ? monitor.Width / canvas.ActualWidth : 1;
    private double ScaleY => canvas.ActualHeight > 0 ? monitor.Height / canvas.ActualHeight : 1;
    private Point ToPixels(Point dip) => new(dip.X * ScaleX, dip.Y * ScaleY);

    private void Place(UIElement e, double xPx, double yPx, double wPx, double hPx)
    {
        Canvas.SetLeft(e, xPx / ScaleX); Canvas.SetTop(e, yPx / ScaleY);
        if (e is FrameworkElement f) { f.Width = Math.Max(0, wPx / ScaleX); f.Height = Math.Max(0, hPx / ScaleY); }
    }

    /// <summary>Handle centres in monitor pixels: NW, N, NE, E, SE, S, SW, W.</summary>
    private Point[] HandlePoints() =>
    [
        new(region.X, region.Y), new(region.X + region.W / 2.0, region.Y), new(region.X + region.W, region.Y),
        new(region.X + region.W, region.Y + region.H / 2.0), new(region.X + region.W, region.Y + region.H),
        new(region.X + region.W / 2.0, region.Y + region.H), new(region.X, region.Y + region.H),
        new(region.X, region.Y + region.H / 2.0)
    ];

    private void Layout()
    {
        if (canvas.ActualWidth < 10 || canvas.ActualHeight < 10) return;
        double x = region.X, y = region.Y, w = region.W, h = region.H;
        Place(dim[0], 0, 0, monitor.Width, y);
        Place(dim[1], 0, y + h, monitor.Width, monitor.Height - y - h);
        Place(dim[2], 0, y, x, h);
        Place(dim[3], x + w, y, monitor.Width - x - w, h);
        Place(frame, x, y, w, h);
        var points = HandlePoints();
        for (int i = 0; i < handles.Length; i++)
            Place(handles[i], points[i].X - 6 * ScaleX, points[i].Y - 6 * ScaleY, 12 * ScaleX, 12 * ScaleY);
        sizeText.Text = $"{CustomRegion.Even(region.W)}×{CustomRegion.Even(region.H)}";
        sizeLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double labelW = sizeLabel.DesiredSize.Width * ScaleX, labelH = sizeLabel.DesiredSize.Height * ScaleY;
        double labelX = Math.Clamp(x + w / 2 - labelW / 2, 4, Math.Max(4, monitor.Width - labelW - 4));
        double labelY = y - labelH - 8 >= 4 ? y - labelH - 8 : Math.Min(y + 8, Math.Max(4, monitor.Height - labelH - 4));
        Place(sizeLabel, labelX, labelY, labelW, labelH);
        toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double barW = Math.Min(toolbar.DesiredSize.Width * ScaleX, monitor.Width - 16);
        Place(toolbar, Math.Max(8, (monitor.Width - barW) / 2), 12 * ScaleY, barW, toolbar.DesiredSize.Height * ScaleY);
    }

    // ---------- dragging ----------

    private int HandleAt(Point px)
    {
        double tol = 11 * Math.Max(ScaleX, ScaleY);
        var points = HandlePoints();
        for (int i = 0; i < points.Length; i++)
            if (Math.Abs(px.X - points[i].X) <= tol && Math.Abs(px.Y - points[i].Y) <= tol) return i;
        return -1;
    }

    private bool Inside(Point px) => px.X >= region.X && px.Y >= region.Y && px.X < region.X + region.W && px.Y < region.Y + region.H;

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var px = ToPixels(e.GetPosition(canvas));
        if (e.ClickCount == 2 && Inside(px)) { Confirm(); return; }
        dragStart = px; dragRegion = region.Clone();
        dragHandle = HandleAt(px);
        drag = dragHandle >= 0 ? Drag.Resize : Inside(px) ? Drag.Move : Drag.Create;
        canvas.CaptureMouse();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var px = ToPixels(e.GetPosition(canvas));
        if (drag == Drag.None)
        {
            int handle = HandleAt(px);
            Cursor = handle >= 0 ? HandleCursor(handle) : Inside(px) ? Cursors.SizeAll : Cursors.Cross;
            return;
        }
        double dx = px.X - dragStart.X, dy = px.Y - dragStart.Y;
        switch (drag)
        {
            case Drag.Move:
                region = new CustomRegion
                {
                    X = (int)Math.Round(Math.Clamp(dragRegion.X + dx, 0, Math.Max(0, monitor.Width - dragRegion.W))),
                    Y = (int)Math.Round(Math.Clamp(dragRegion.Y + dy, 0, Math.Max(0, monitor.Height - dragRegion.H))),
                    W = dragRegion.W, H = dragRegion.H
                };
                break;
            case Drag.Create:
            {
                double w = Math.Abs(dx), h = Math.Abs(dy);
                if (aspectLock) h = w * lockAspect;
                region = new CustomRegion
                {
                    X = (int)Math.Round(dx >= 0 ? dragStart.X : dragStart.X - w),
                    Y = (int)Math.Round(dy >= 0 ? dragStart.Y : dragStart.Y - h),
                    W = CustomRegion.Even(w), H = CustomRegion.Even(h)
                };
                break;
            }
            case Drag.Resize:
                region = Resized(dx, dy);
                break;
        }
        Layout();
    }

    private CustomRegion Resized(double dx, double dy)
    {
        double left = dragRegion.X, top = dragRegion.Y;
        double right = dragRegion.X + dragRegion.W, bottom = dragRegion.Y + dragRegion.H;
        bool west = dragHandle is 0 or 6 or 7, east = dragHandle is 2 or 3 or 4;
        bool north = dragHandle is 0 or 1 or 2, south = dragHandle is 4 or 5 or 6;
        if (west) left = Math.Min(left + dx, right - 16);
        if (east) right = Math.Max(right + dx, left + 16);
        if (north) top = Math.Min(top + dy, bottom - 16);
        if (south) bottom = Math.Max(bottom + dy, top + 16);
        if (!aspectLock)
            return new CustomRegion
            {
                X = (int)Math.Round(left), Y = (int)Math.Round(top),
                W = CustomRegion.Even(right - left), H = CustomRegion.Even(bottom - top)
            }.Normalized(monitor.Width, monitor.Height);
        // Aspect-locked: the width drives (WithSize contract), the opposite
        // corner/edge stays anchored.
        double wantW = east || west ? right - left : (bottom - top) / lockAspect;
        var sized = dragRegion.WithSize(wantW, wantW * lockAspect, monitor.Width, monitor.Height, lockAspect);
        if (west) sized.X = dragRegion.X + dragRegion.W - sized.W;
        if (north) sized.Y = dragRegion.Y + dragRegion.H - sized.H;
        return sized.Normalized(monitor.Width, monitor.Height);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (drag == Drag.None) return;
        // A plain click outside the region is not a new region: keep the old one.
        if (drag == Drag.Create && region.W < 16 && region.H < 16) region = dragRegion;
        else region = region.Normalized(monitor.Width, monitor.Height);
        drag = Drag.None; dragHandle = -1;
        canvas.ReleaseMouseCapture();
        Layout();
        e.Handled = true;
    }

    private static Cursor HandleCursor(int handle) => handle switch
    {
        0 or 4 => Cursors.SizeNWSE,
        2 or 6 => Cursors.SizeNESW,
        1 or 5 => Cursors.SizeNS,
        _ => Cursors.SizeWE
    };

    private void OnKey(object sender, KeyEventArgs e)
    {
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Enter: Confirm(); e.Handled = true; break;
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Left: region.X -= step; break;
            case Key.Right: region.X += step; break;
            case Key.Up: region.Y -= step; break;
            case Key.Down: region.Y += step; break;
            default: return;
        }
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            region = region.Normalized(monitor.Width, monitor.Height);
            Layout(); e.Handled = true;
        }
    }
}
