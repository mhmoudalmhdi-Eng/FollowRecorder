using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace FollowRecorder.UI;

/// <summary>Modern WPF Screenshot Studio: annotate with arrows, pens, step numbers, text, privacy blur, plus CleanShot-style studio padding.</summary>
sealed class ScreenshotEditor : Window
{
    private enum Tool { Arrow, Pen, Rect, Step, Text, Blur }
    private readonly Bitmap photo;
    private readonly BitmapSource photoSource;
    private readonly Canvas canvas = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Border frameBorder, stageGrid;
    private readonly TextBox labelBox;
    private readonly TextBlock statusText;
    private readonly StackPanel toolRow = Ui.Line(5), colorRow = Ui.Line(5);
    private readonly Stack<UIElement> redo = [];
    private Tool activeTool = Tool.Arrow;
    private Color ink = Color.FromRgb(0xF4, 0x3F, 0x5E);
    private double thickness = 5;
    private bool studioBackdrop = true, changed;
    private int stepNumber = 1;
    private Point start;
    private UIElement? current;
    public string? SavedPath { get; private set; }

    private static readonly Color[] Palette = [
        Color.FromRgb(0xF4, 0x3F, 0x5E), Color.FromRgb(0xFB, 0xBF, 0x24),
        Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0x3B, 0x82, 0xF6), Colors.White
    ];

    public ScreenshotEditor(Bitmap source)
    {
        photo = new Bitmap(source);
        photoSource = ToWpf(photo);
        Title = Loc.T("Screenshot Studio", "استوديو لقطات الشاشة");
        Width = 1100; Height = 760; MinWidth = 720; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.Prepare(this);

        var p = Theme.Current;
        labelBox = new TextBox
        {
            Width = 160, Padding = new Thickness(8, 5, 8, 5),
            Background = p.BgInputBrush, Foreground = p.TextPrimaryBrush,
            BorderBrush = p.BorderSubtleBrush, BorderThickness = new Thickness(1)
        }.Tip(Loc.T("Text to place on image", "النص المطلوب إضافته للصورة"));
        labelBox.Text = Loc.T("Step", "خطوة");

        statusText = Ui.Text("", 12, dim: true);

        var img = new Image { Source = photoSource, Stretch = Stretch.Uniform };
        canvas.Width = photo.Width; canvas.Height = photo.Height;
        var inner = new Grid { Width = photo.Width, Height = photo.Height, Children = { img, canvas }, FlowDirection = FlowDirection.LeftToRight };
        var vb = new Viewbox { Stretch = Stretch.Uniform, Child = inner };

        frameBorder = new Border
        {
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 28, ShadowDepth = 8, Opacity = 0.5 },
            Child = vb
        };

        stageGrid = new Border
        {
            Padding = new Thickness(32),
            Background = new LinearGradientBrush(Color.FromRgb(30, 27, 75), Color.FromRgb(15, 23, 42), 45),
            Child = frameBorder
        };
        ApplyBackdrop();

        // Top action toolbar
        var bar = new DockPanel { Margin = new Thickness(14, 10, 14, 10) };
        var rightBtns = Ui.Line(8,
            Ui.SvgButton(Icons.Sparkles, Loc.T("Studio frame", "إطار استوديو"), () => { studioBackdrop = !studioBackdrop; ApplyBackdrop(); }, size: 12),
            Ui.SvgButton(Icons.Undo, null, Undo, size: 13).Tip(Loc.T("Undo (Ctrl+Z)", "تراجع")),
            Ui.SvgButton(Icons.Redo, null, Redo, size: 13).Tip(Loc.T("Redo (Ctrl+Y)", "إعادة")),
            Ui.SvgButton(Icons.Copy, Loc.T("Copy", "نسخ"), Copy, size: 12.5),
            Ui.SvgButton(Icons.Export, Loc.T("Save PNG", "حفظ PNG"), Save, primary: true, size: 12.5));
        DockPanel.SetDock(rightBtns, Dock.Left);
        bar.Children.Add(rightBtns);
        bar.Children.Add(Ui.Line(10, toolRow, labelBox, colorRow));

        var barBorder = new Border { Child = bar, Background = p.BgSurfaceBrush, BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = p.BorderSubtleBrush };
        var foot = new Border { Child = statusText.With(t => t.Margin = new Thickness(14, 6, 14, 6)), Background = p.BgSurfaceBrush, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = p.BorderSubtleBrush };

        var root = new DockPanel();
        DockPanel.SetDock(barBorder, Dock.Top); DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(barBorder); root.Children.Add(foot); root.Children.Add(stageGrid);
        Content = WindowChromeHelper.WrapChrome(this, root, Ui.Text(Title, 13, bold: true), null, true, Close);

        canvas.MouseLeftButtonDown += OnDown;
        canvas.MouseMove += OnMove;
        canvas.MouseLeftButtonUp += (_, _) => OnUp();
        canvas.LostMouseCapture += (_, _) => OnUp();
        KeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) Undo();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) Redo();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) Copy();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) Save();
        };
        Closing += (_, e) =>
        {
            if (changed && !Ui.Ask(this, Loc.T("Close without saving latest changes?", "هل تريد الإغلاق دون حفظ آخر التعديلات؟"))) e.Cancel = true;
        };
        Closed += (_, _) => photo.Dispose();

        RefreshTools();
    }

    private void ApplyBackdrop()
    {
        if (studioBackdrop)
        {
            stageGrid.Padding = new Thickness(34);
            stageGrid.Background = new LinearGradientBrush(Color.FromRgb(49, 46, 129), Color.FromRgb(15, 23, 42), 45);
            frameBorder.CornerRadius = new CornerRadius(14);
        }
        else
        {
            stageGrid.Padding = new Thickness(12);
            stageGrid.Background = Theme.Current.BgCanvasBrush;
            frameBorder.CornerRadius = new CornerRadius(4);
        }
    }

    private void RefreshTools()
    {
        var p = Theme.Current;
        toolRow.Children.Clear();
        colorRow.Children.Clear();

        void AddTool(Tool t, string svg, string tip)
        {
            bool on = activeTool == t;
            var b = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand,
                Background = on ? p.AccentBrush : p.BgInputBrush,
                BorderThickness = new Thickness(1), BorderBrush = on ? p.AccentBrush : p.BorderSubtleBrush,
                Child = Icons.Svg(svg, 15, on ? Brushes.White : p.TextPrimaryBrush)
            }.Tip(tip);
            b.MouseLeftButtonUp += (_, _) => { activeTool = t; RefreshTools(); };
            toolRow.Children.Add(b);
        }

        AddTool(Tool.Arrow, Icons.ArrowUpRight, Loc.T("Arrow", "سهم"));
        AddTool(Tool.Pen, Icons.Pen, Loc.T("Pen", "قلم"));
        AddTool(Tool.Rect, Icons.Rect, Loc.T("Rectangle", "مستطيل"));
        AddTool(Tool.Step, Icons.Circle, Loc.T("Step number (1, 2, 3)", "رقم خطوة"));
        AddTool(Tool.Text, Icons.TextT, Loc.T("Text label", "نص"));
        AddTool(Tool.Blur, Icons.BlurDrop, Loc.T("Privacy blur", "تمويه الخصوصية"));

        labelBox.Visibility = activeTool == Tool.Text ? Visibility.Visible : Visibility.Collapsed;

        foreach (var c in Palette)
        {
            bool on = ink == c;
            var dot = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(c),
                BorderThickness = new Thickness(on ? 2.5 : 1),
                BorderBrush = on ? p.AccentBrush : Ui.Frozen(255, 255, 255, 110)
            };
            dot.MouseLeftButtonUp += (_, _) => { ink = c; RefreshTools(); };
            colorRow.Children.Add(dot);
        }
        statusText.Text = Loc.T("Drag or click on the screenshot to annotate. Ctrl+Z to undo.", "اسحب أو انقر على الصورة للرسم والشرح. Ctrl+Z للتراجع.");
    }

    private void Undo()
    {
        if (canvas.Children.Count == 0) return;
        var el = canvas.Children[^1]; canvas.Children.Remove(el);
        if (el is Grid { Tag: "step" } && stepNumber > 1) stepNumber--;
        redo.Push(el); changed = true;
    }

    private void Redo()
    {
        if (redo.TryPop(out var el))
        {
            if (el is Grid { Tag: "step" }) stepNumber++;
            canvas.Children.Add(el); changed = true;
        }
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        start = e.GetPosition(canvas); redo.Clear();
        double k = Math.Max(1, photo.Width / 1200.0);

        if (activeTool == Tool.Step)
        {
            double d = 38 * k;
            var g = new Grid { Width = d, Height = d, Tag = "step" };
            g.Children.Add(new Ellipse { Fill = new SolidColorBrush(ink), Stroke = Brushes.White, StrokeThickness = 2.5 * k });
            g.Children.Add(new TextBlock
            {
                Text = (stepNumber++).ToString(), Foreground = ink == Colors.White ? Brushes.Black : Brushes.White,
                FontSize = 16 * k, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            Canvas.SetLeft(g, start.X - d / 2); Canvas.SetTop(g, start.Y - d / 2);
            canvas.Children.Add(g); changed = true; return;
        }

        if (activeTool == Tool.Text)
        {
            string val = labelBox.Text.Trim(); if (val.Length == 0) return;
            var pill = new Border
            {
                CornerRadius = new CornerRadius(8 * k), Padding = new Thickness(10 * k, 5 * k, 10 * k, 5 * k),
                Background = Ui.Frozen(15, 23, 42, 225), BorderBrush = new SolidColorBrush(ink), BorderThickness = new Thickness(1.5 * k),
                Child = new TextBlock { Text = val, Foreground = new SolidColorBrush(ink), FontSize = 22 * k, FontWeight = FontWeights.Bold }
            };
            Canvas.SetLeft(pill, start.X); Canvas.SetTop(pill, start.Y);
            canvas.Children.Add(pill); changed = true; return;
        }

        var brush = new SolidColorBrush(ink);
        Shape s = activeTool switch
        {
            Tool.Pen => new Polyline { Points = { start, start }, Stroke = brush, StrokeThickness = thickness * k, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round },
            Tool.Arrow => new System.Windows.Shapes.Path { Fill = brush, Stroke = brush, StrokeThickness = thickness * k, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round },
            Tool.Blur => new Rectangle { RadiusX = 6 * k, RadiusY = 6 * k, Fill = Ui.Frozen(18, 24, 38, 235), Stroke = Ui.Frozen(255, 255, 255, 70), StrokeThickness = 1.5 * k },
            _ => new Rectangle { RadiusX = 6 * k, RadiusY = 6 * k, Stroke = brush, StrokeThickness = thickness * k }
        };
        current = s; canvas.Children.Add(s); canvas.CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (current is not Shape s) return;
        var p = e.GetPosition(canvas);
        if (s is Polyline line) { line.Points.Add(p); return; }
        if (s is System.Windows.Shapes.Path path)
        {
            double k = Math.Max(1, photo.Width / 1200.0);
            var v = p - start; if (v.Length < 1) return;
            double head = Math.Min(thickness * 5 * k, v.Length * 0.6); v.Normalize();
            var n = new Vector(-v.Y, v.X); var neck = p - v * head;
            var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(start, false, false); c.LineTo(neck, true, true); c.BeginFigure(p, true, true); c.LineTo(neck + n * head * .5, true, true); c.LineTo(neck - n * head * .5, true, true); }
            path.Data = g; return;
        }
        Canvas.SetLeft(s, Math.Min(p.X, start.X)); Canvas.SetTop(s, Math.Min(p.Y, start.Y));
        s.Width = Math.Abs(p.X - start.X); s.Height = Math.Abs(p.Y - start.Y);
    }

    private void OnUp()
    {
        if (current != null) { current = null; changed = true; }
        if (canvas.IsMouseCaptured) canvas.ReleaseMouseCapture();
    }

    private BitmapSource RenderOutput()
    {
        var target = studioBackdrop ? (FrameworkElement)stageGrid : (FrameworkElement)frameBorder;
        target.Measure(new System.Windows.Size(photo.Width + (studioBackdrop ? 68 : 0), photo.Height + (studioBackdrop ? 68 : 0)));
        target.Arrange(new Rect(0, 0, target.DesiredSize.Width, target.DesiredSize.Height));
        var rtb = new RenderTargetBitmap((int)Math.Max(1, target.ActualWidth), (int)Math.Max(1, target.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(target);
        return rtb;
    }

    private void Copy()
    {
        try { Clipboard.SetImage(RenderOutput()); statusText.Text = Loc.T("Copied to clipboard.", "تم النسخ للحافظة."); changed = false; }
        catch (Exception e) { statusText.Text = e.Message; }
    }

    private void Save()
    {
        string folder = System.IO.Path.Combine(Settings.Now.Folder, "Screenshots");
        Directory.CreateDirectory(folder);
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "PNG|*.png", DefaultExt = "png", InitialDirectory = folder, FileName = $"Screenshot-{DateTime.Now:yyyy-MM-dd-HHmmss}.png" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(RenderOutput()));
            using (var fs = File.Create(d.FileName)) enc.Save(fs);
            SavedPath = d.FileName; changed = false;
            statusText.Text = Loc.T("Saved · ", "تم الحفظ · ") + System.IO.Path.GetFileName(SavedPath);
        }
        catch (Exception e) { statusText.Text = e.Message; }
    }

    private static BitmapSource ToWpf(Bitmap b)
    {
        using var ms = new MemoryStream(); b.Save(ms, ImageFormat.Png); ms.Position = 0;
        var bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit(); bi.Freeze();
        return bi;
    }
}
