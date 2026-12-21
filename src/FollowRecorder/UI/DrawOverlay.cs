using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using FollowCore;

namespace FollowRecorder.UI;

enum DrawTool { Pen, Laser, Highlighter, Arrow, Rectangle, Ellipse, StepNumber, Blur, Text }

/// <summary>How a typed note looks: free text, a callout card with an arrow, a big title, or a numbered step.</summary>
enum TextMode { Free, Callout, Title, Step }

/// <summary>One typed note on the drawing canvas, in any of the four styles.</summary>
sealed class TextNote : Grid
{
    public required TextMode Mode { get; init; }
    public required TextBox Box { get; init; }
    public Border? Card { get; set; }
    public Border? AccentBar { get; set; }
    public Ellipse? Badge { get; set; }
    public TextBlock? BadgeNumber { get; set; }
    public System.Windows.Shapes.Path? Arrow { get; set; }
    public Ellipse? TargetDot { get; set; }
    public Point Target { get; set; }
    public bool IsNew { get; set; } = true;
    public string Original { get; set; } = "";
    public bool TitleAtTop { get; set; }
    public DispatcherTimer? TitleTimer { get; set; }
}

/// <summary>
/// Draw on the screen while recording: Pen, Laser Pointer, Highlighter, Arrow, Rectangle, Ellipse,
/// Step Numbers, Privacy Blur, typed Text (free / callout / title / numbered step), and Freeze.
/// </summary>
sealed class DrawOverlay : Window
{
    private readonly Canvas canvas = new() { Background = Ui.Frozen(0, 0, 0, 1) };
    private readonly Image frozen = new() { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed };
    private readonly System.Drawing.Rectangle monitor;
    private readonly DrawBar bar;
    private readonly Stack<(UIElement[] Elements, bool Added)> undo = [];
    private readonly Stack<(UIElement[] Elements, bool Added)> redo = [];
    private readonly List<(UIElement Element, long CreatedMs)> lasers = [];
    private readonly DispatcherTimer laserTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private Point start;
    private UIElement? current;
    private int stepCounter = 1;
    private TextNote? editing;
    private TextNote? selected;
    private TextNote? dragging;
    private TextNote? draggingTarget;
    private Point dragOffset;
    private Point dragStart;
    private bool dragMoved;

    public DrawTool Tool { get; set; } = DrawTool.Arrow;
    public Color Ink { get; set; } = Color.FromRgb(0xF4, 0x3F, 0x5E);
    public double Thickness { get; set; } = 6;
    public TextMode Mode { get; private set; } = (TextMode)Math.Clamp(Settings.Now.DrawTextMode, 0, 3);
    public double TextSize { get; private set; } = TextNoteLogic.SnapFontSize(Settings.Now.DrawTextSize);
    public double TitleSeconds { get; private set; } = TextNoteLogic.ClampTitleSeconds(Settings.Now.DrawTitleSeconds);
    public bool IsFrozen => frozen.Visibility == Visibility.Visible;
    public bool IsEditingText => editing != null;

    public DrawOverlay(System.Drawing.Rectangle monitor, MiniBar? anchor = null)
    {
        this.monitor = monitor;
        Title = "Follow Recorder drawing";
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false;
        Content = new Grid { Children = { frozen, canvas } };
        Cursor = Cursors.Cross; FlowDirection = FlowDirection.LeftToRight;
        Ui.PlacePixels(this, monitor);
        bar = new DrawBar(this, anchor);
        Loaded += (_, _) =>
        {
            Ui.PlacePixels(this, monitor);
            bar.Owner = this;
            if (anchor != null) { anchor.SetDrawingActive(true); bar.ShowDocked(monitor, anchor); anchor.KeepAbove(); }
            else bar.ShowOn(monitor);
            Activate(); Focus();
            anchor?.KeepAbove();
            laserTimer.Start();
        };
        Activated += (_, _) => anchor?.KeepAbove();
        Closed += (_, _) => { laserTimer.Stop(); foreach (var n in Notes()) n.TitleTimer?.Stop(); anchor?.SetDrawingActive(false); bar.Close(); };

        laserTimer.Tick += (_, _) => UpdateLasers();
        canvas.MouseLeftButtonDown += Begin;
        canvas.MouseMove += (_, e) => Move(e.GetPosition(canvas));
        canvas.MouseLeftButtonUp += (_, _) => End();
        canvas.LostMouseCapture += (_, _) => End();
        PreviewKeyDown += OnKey;
    }

    private double CanvasW => canvas.ActualWidth > 0 ? canvas.ActualWidth : monitor.Width;
    private double CanvasH => canvas.ActualHeight > 0 ? canvas.ActualHeight : monitor.Height;
    private IEnumerable<TextNote> Notes() => canvas.Children.OfType<TextNote>();

    // ---------- settings from the bar ----------

    public void SetMode(TextMode mode)
    {
        Mode = mode; Tool = DrawTool.Text;
        Settings.Now.DrawTextMode = (int)mode; Settings.Now.Save();
        bar.Refresh();
    }

    public void SetTextSize(double size)
    {
        TextSize = TextNoteLogic.SnapFontSize(size);
        Settings.Now.DrawTextSize = TextSize; Settings.Now.Save();
        if ((editing ?? selected) is { } note) { note.Box.FontSize = FontSizeFor(note.Mode); Place(note); UpdateArrow(note); }
        bar.Refresh();
    }

    public void SetTitleSeconds(double seconds)
    {
        TitleSeconds = TextNoteLogic.ClampTitleSeconds(seconds);
        Settings.Now.DrawTitleSeconds = TitleSeconds; Settings.Now.Save();
        bar.Refresh();
    }

    public void ApplyInk(Color ink)
    {
        Ink = ink;
        if ((editing ?? selected) is { } note) Paint(note);
    }

    private double FontSizeFor(TextMode mode) => mode == TextMode.Title ? TextSize * 1.35 : TextSize;

    // ---------- keyboard ----------

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (editing != null)
        {
            // While typing, tool shortcuts must not fire; the text box handles its own keys.
            if (e.Key == Key.Escape) { FinishEdit(cancel: true); e.Handled = true; }
            else if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift) { FinishEdit(); e.Handled = true; }
            return;
        }
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) Undo();
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) Redo();
        else if (e.Key == Key.Delete && selected != null) DeleteNote(selected);
        else if (e.Key == Key.Delete) Clear();
        else if (e.Key == Key.F) Freeze(!IsFrozen);
        else if (e.Key == Key.T) { Tool = DrawTool.Text; bar.Refresh(); }
        else if (e.Key is >= Key.D1 and <= Key.D9) { Tool = (DrawTool)(e.Key - Key.D1); bar.Refresh(); }
    }

    // ---------- undo / redo / clear ----------

    private void PushUndo(bool added, params UIElement[] elements)
    {
        undo.Push((elements, added));
        redo.Clear();
    }

    public void Undo()
    {
        if (editing != null) { FinishEdit(); }
        if (!undo.TryPop(out var entry)) return;
        Apply(entry, undoing: true);
        redo.Push(entry);
        RenumberSteps();
    }

    public void Redo()
    {
        if (!redo.TryPop(out var entry)) return;
        Apply(entry, undoing: false);
        undo.Push(entry);
        RenumberSteps();
    }

    private void Apply((UIElement[] Elements, bool Added) entry, bool undoing)
    {
        bool show = entry.Added != undoing;
        foreach (var el in entry.Elements)
        {
            if (show && !canvas.Children.Contains(el)) canvas.Children.Add(el);
            if (!show) canvas.Children.Remove(el);
            if (el is TextNote note)
            {
                if (!show) { note.TitleTimer?.Stop(); if (selected == note) selected = null; }
                else if (note.Mode == TextMode.Title) StartTitleTimer(note);
            }
        }
    }

    public void Clear()
    {
        if (canvas.Children.Count == 0) return;
        if (editing != null) FinishEdit(cancel: true);
        var all = canvas.Children.Cast<UIElement>().ToArray();
        foreach (var n in Notes()) n.TitleTimer?.Stop();
        canvas.Children.Clear(); lasers.Clear(); selected = null;
        PushUndo(added: false, all);
        RenumberSteps();
    }

    /// <summary>Step badges and step notes share one sequence, renumbered in canvas order so no gap remains.</summary>
    private void RenumberSteps()
    {
        var setters = new List<Action<int>>();
        foreach (var child in canvas.Children)
        {
            if (child is TextNote { Mode: TextMode.Step, BadgeNumber: { } num })
                setters.Add(n => num.Text = n.ToString());
            else if (child is Grid { Tag: "step" } badge && badge.Children.OfType<TextBlock>().FirstOrDefault() is { } label)
                setters.Add(n => label.Text = n.ToString());
        }
        TextNoteLogic.Renumber(setters, (set, n) => set(n));
        stepCounter = setters.Count + 1;
    }

    // ---------- freeze / bar ----------

    /// <summary>Keep a standalone toolbar out of a still picture, and keep the docked recording drawer hidden from video capture.</summary>
    public void ShowBar(bool captured) { if (!bar.IsLoaded || bar.ExcludedFromCapture || !bar.IsVisible) return; if (captured) Ui.ShowInCapture(bar); else Ui.HideFromCapture(bar); }

    public void Freeze(bool on)
    {
        if (!on) { frozen.Visibility = Visibility.Collapsed; frozen.Source = null; bar.Refresh(); return; }
        canvas.Visibility = Visibility.Hidden; ShowBar(false);
        Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(60);
            using var shot = Screenshots.Grab(monitor, cursor: false);
            IntPtr h = shot.GetHbitmap();
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze(); frozen.Source = source;
            }
            finally { DeleteObject(h); }
            frozen.Visibility = Visibility.Visible; canvas.Visibility = Visibility.Visible; ShowBar(true); bar.Refresh();
        });
    }
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    // ---------- drawing shapes ----------

    private void UpdateLasers()
    {
        if (lasers.Count == 0) return;
        long now = Environment.TickCount64;
        for (int i = lasers.Count - 1; i >= 0; i--)
        {
            var (el, created) = lasers[i];
            if (ReferenceEquals(el, current)) continue;
            double age = (now - created) / 1000.0;
            if (age >= 1.15)
            {
                canvas.Children.Remove(el);
                lasers.RemoveAt(i);
            }
            else
            {
                el.Opacity = Math.Clamp(1.0 - age / 1.15, 0, 1);
            }
        }
    }

    private static TextNote? NoteOf(object? source)
    {
        for (var el = source as DependencyObject; el != null; el = VisualTreeHelper.GetParent(el))
            if (el is TextNote note) return note;
        return null;
    }

    private void Begin(object sender, MouseButtonEventArgs e)
    {
        if (NoteOf(e.OriginalSource) != null) return; // the note itself handles the click
        start = e.GetPosition(canvas);

        if (editing != null) { FinishEdit(); return; }
        selected = null;

        if (Tool == DrawTool.Text) { CreateNote(Mode, start); return; }

        if (Tool == DrawTool.StepNumber)
        {
            var badge = CreateStepBadge(stepCounter, start, Ink);
            canvas.Children.Add(badge);
            PushUndo(added: true, badge);
            RenumberSteps();
            return;
        }

        var brush = new SolidColorBrush(Ink);
        Shape s = Tool switch
        {
            DrawTool.Pen => new Polyline { Points = { start, start } },
            DrawTool.Laser => new Polyline
            {
                Points = { start, start },
                Effect = new DropShadowEffect { Color = Color.FromRgb(255, 60, 80), BlurRadius = 16, ShadowDepth = 0, Opacity = 0.9 }
            },
            DrawTool.Highlighter => new Polyline { Points = { start, start }, Opacity = 0.40 },
            DrawTool.Arrow => new System.Windows.Shapes.Path { Fill = brush },
            DrawTool.Rectangle => new Rectangle { RadiusX = 5, RadiusY = 5 },
            DrawTool.Blur => new Rectangle
            {
                RadiusX = 8, RadiusY = 8,
                Fill = Ui.Frozen(18, 24, 36, 232),
                Stroke = Ui.Frozen(255, 255, 255, 60),
                StrokeThickness = 1.5
            },
            _ => new Ellipse()
        };

        if (Tool != DrawTool.Blur)
        {
            s.Stroke = Tool == DrawTool.Laser ? Ui.Frozen(255, 70, 90) : brush;
            s.StrokeThickness = Tool == DrawTool.Highlighter ? Thickness * 4 : Tool == DrawTool.Laser ? 6 : Thickness;
            s.StrokeLineJoin = PenLineJoin.Round;
            s.StrokeStartLineCap = s.StrokeEndLineCap = PenLineCap.Round;
        }
        s.IsHitTestVisible = false;
        current = s;
        canvas.Children.Add(s);
        if (Tool == DrawTool.Laser) lasers.Add((s, Environment.TickCount64));
        canvas.CaptureMouse();
        Move(start);
    }

    private static Grid CreateStepBadge(int num, Point center, Color ink)
    {
        const double d = 34;
        var g = new Grid { Width = d, Height = d, Tag = "step", IsHitTestVisible = false };
        g.Children.Add(new Ellipse
        {
            Fill = new SolidColorBrush(ink),
            Stroke = Brushes.White,
            StrokeThickness = 2.5,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 8, ShadowDepth = 2, Opacity = 0.45 }
        });
        g.Children.Add(new TextBlock
        {
            Text = num.ToString(),
            Foreground = ink == Colors.White || ink.R > 220 && ink.G > 190 ? Ui.Frozen(15, 23, 42) : Brushes.White,
            FontSize = 15, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        Canvas.SetLeft(g, center.X - d / 2);
        Canvas.SetTop(g, center.Y - d / 2);
        return g;
    }

    private void Move(Point p)
    {
        switch (current)
        {
            case null: return;
            case Polyline line: line.Points.Add(p); break;
            case System.Windows.Shapes.Path path: path.Data = Arrow(start, p, Thickness); break;
            case Shape shape:
                if (Keyboard.Modifiers == ModifierKeys.Shift)
                {
                    double d = Math.Max(Math.Abs(p.X - start.X), Math.Abs(p.Y - start.Y));
                    p = new Point(start.X + d * Math.Sign(p.X - start.X), start.Y + d * Math.Sign(p.Y - start.Y));
                }
                Canvas.SetLeft(shape, Math.Min(p.X, start.X));
                Canvas.SetTop(shape, Math.Min(p.Y, start.Y));
                shape.Width = Math.Abs(p.X - start.X);
                shape.Height = Math.Abs(p.Y - start.Y);
                break;
        }
    }

    private static Geometry Arrow(Point a, Point b, double thick)
    {
        var v = b - a; if (v.Length < 1) return Geometry.Empty;
        double head = Math.Min(thick * 5, v.Length * 0.6); v.Normalize(); var n = new Vector(-v.Y, v.X); var neck = b - v * head;
        var g = new StreamGeometry(); using var c = g.Open();
        c.BeginFigure(a, false, false); c.LineTo(neck, true, true);
        c.BeginFigure(b, true, true); c.LineTo(neck + n * head * .5, true, true); c.LineTo(neck - n * head * .5, true, true);
        return g;
    }

    private void End()
    {
        if (current is Shape shape)
        {
            bool tiny = shape is not Polyline && (Mouse.GetPosition(canvas) - start).Length < 4;
            if (tiny) canvas.Children.Remove(shape);
            else PushUndo(added: true, shape);
            for (int i = 0; i < lasers.Count; i++)
                if (ReferenceEquals(lasers[i].Element, shape)) lasers[i] = (shape, Environment.TickCount64);
        }
        current = null;
        if (canvas.IsMouseCaptured) canvas.ReleaseMouseCapture();
    }

    // ---------- typed notes ----------

    private TextBox MakeBox(TextMode mode)
    {
        var box = new TextBox
        {
            FontSize = FontSizeFor(mode),
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Segoe UI"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1.5),
            BorderBrush = Brushes.Transparent,
            Padding = new Thickness(8, 4, 8, 4),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinWidth = 90,
            MaxWidth = mode == TextMode.Title ? 980 : 560,
            CaretBrush = Brushes.White,
            SelectionBrush = Theme.Current.AccentBrush
        };
        box.TextChanged += (_, _) =>
        {
            if (NoteOf(box) is { } note) note.FlowDirection =
                TextNoteLogic.IsRightToLeft(box.Text) || box.Text.Length == 0 && Loc.Arabic
                    ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        };
        return box;
    }

    private void CreateNote(TextMode mode, Point at)
    {
        var box = MakeBox(mode);
        var note = new TextNote { Mode = mode, Box = box, Target = at };
        var inkBrush = new SolidColorBrush(Ink);

        switch (mode)
        {
            case TextMode.Free:
                box.Foreground = inkBrush;
                box.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 7, ShadowDepth = 1.5, Opacity = 0.9 };
                note.Children.Add(box);
                break;
            case TextMode.Callout:
            case TextMode.Title:
            {
                box.Foreground = Brushes.White;
                if (mode == TextMode.Title) box.TextAlignment = TextAlignment.Center;
                var accent = new Border { Width = 6, Background = inkBrush, CornerRadius = new CornerRadius(3) };
                var inner = new DockPanel();
                DockPanel.SetDock(accent, Dock.Left);
                inner.Children.Add(accent);
                inner.Children.Add(box);
                var card = new Border
                {
                    Child = inner,
                    Background = Ui.Frozen(14, 18, 30, 238),
                    BorderBrush = Ui.Frozen(255, 255, 255, 70),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(10, 8, 14, 8),
                    Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 3, Opacity = 0.55 }
                };
                note.Card = card; note.AccentBar = accent;
                note.Children.Add(card);
                if (mode == TextMode.Callout)
                {
                    note.Arrow = new System.Windows.Shapes.Path
                    {
                        Stroke = inkBrush, Fill = inkBrush, StrokeThickness = 4,
                        StrokeStartLineCap = PenLineCap.Round, IsHitTestVisible = false,
                        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 6, ShadowDepth = 1, Opacity = 0.7 }
                    };
                    note.TargetDot = new Ellipse
                    {
                        Width = 18, Height = 18, Fill = inkBrush,
                        Stroke = Brushes.White, StrokeThickness = 2.5, Cursor = Cursors.SizeAll
                    };
                    note.TargetDot.MouseLeftButtonDown += (_, e) => StartTargetDrag(note, e);
                    note.TargetDot.MouseMove += (_, e) => DragTarget(note, e);
                    note.TargetDot.MouseLeftButtonUp += (_, e) => { draggingTarget = null; note.TargetDot.ReleaseMouseCapture(); e.Handled = true; };
                    canvas.Children.Add(note.Arrow);
                    canvas.Children.Add(note.TargetDot);
                }
                break;
            }
            case TextMode.Step:
            {
                box.Foreground = Brushes.White;
                box.MaxWidth = 460;
                var badge = new Ellipse { Width = 42, Height = 42, Fill = inkBrush, Stroke = Brushes.White, StrokeThickness = 2.5 };
                var number = new TextBlock
                {
                    Text = stepCounter.ToString(), Foreground = Brushes.White, FontSize = 19,
                    FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var badgeGrid = new Grid { Width = 42, Height = 42, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
                badgeGrid.Children.Add(badge);
                badgeGrid.Children.Add(number);
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(badgeGrid);
                row.Children.Add(box);
                var card = new Border
                {
                    Child = row,
                    Background = Ui.Frozen(14, 18, 30, 238),
                    BorderBrush = Ui.Frozen(255, 255, 255, 70),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(24),
                    Padding = new Thickness(8, 6, 16, 6),
                    Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 3, Opacity = 0.55 }
                };
                note.Card = card; note.Badge = badge; note.BadgeNumber = number;
                note.Children.Add(card);
                break;
            }
        }

        note.PreviewMouseLeftButtonDown += (_, e) => NoteMouseDown(note, e);
        note.PreviewMouseMove += (_, e) => NoteMouseMove(note, e);
        note.PreviewMouseLeftButtonUp += (_, e) => NoteMouseUp(note, e);

        canvas.Children.Add(note);
        Place(note, at);
        RenumberSteps();
        BeginEdit(note, isNew: true);
    }

    private void Place(TextNote note, Point? at = null)
    {
        note.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = note.DesiredSize.Width, h = note.DesiredSize.Height;
        double x, y;
        switch (note.Mode)
        {
            case TextMode.Title:
                note.Width = Math.Min(920, CanvasW * 0.78);
                x = (CanvasW - note.Width) / 2;
                y = note.TitleAtTop ? 36 : CanvasH - h - 48;
                break;
            case TextMode.Callout:
                x = note.Target.X - w / 2;
                y = note.Target.Y - h - 90;
                if (y < 12) y = note.Target.Y + 70;
                break;
            default:
                x = at?.X ?? Canvas.GetLeft(note);
                y = at?.Y ?? Canvas.GetTop(note);
                if (double.IsNaN(x)) x = 40;
                if (double.IsNaN(y)) y = 40;
                break;
        }
        Canvas.SetLeft(note, Math.Clamp(x, 4, Math.Max(4, CanvasW - w - 4)));
        Canvas.SetTop(note, Math.Clamp(y, 4, Math.Max(4, CanvasH - h - 4)));
        UpdateArrow(note);
    }

    private void Paint(TextNote note)
    {
        var brush = new SolidColorBrush(Ink);
        if (note.Mode == TextMode.Free) note.Box.Foreground = brush;
        if (note.AccentBar != null) note.AccentBar.Background = brush;
        if (note.Badge != null) note.Badge.Fill = brush;
        if (note.Arrow != null) { note.Arrow.Stroke = brush; note.Arrow.Fill = brush; }
        if (note.TargetDot != null) note.TargetDot.Fill = brush;
    }

    private void UpdateArrow(TextNote note)
    {
        if (note.Arrow == null || note.TargetDot == null) return;
        note.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double left = Canvas.GetLeft(note), top = Canvas.GetTop(note);
        if (double.IsNaN(left)) left = 0;
        if (double.IsNaN(top)) top = 0;
        var from = new Point(
            Math.Clamp(note.Target.X, left + 24, left + Math.Max(24, note.DesiredSize.Width - 24)),
            note.Target.Y > top + note.DesiredSize.Height / 2 ? top + note.DesiredSize.Height : top);
        note.Arrow.Data = Arrow(from, note.Target, 4);
        Canvas.SetLeft(note.TargetDot, note.Target.X - 9);
        Canvas.SetTop(note.TargetDot, note.Target.Y - 9);
    }

    private void BeginEdit(TextNote note, bool isNew)
    {
        if (editing != null && editing != note) FinishEdit();
        editing = note;
        selected = note;
        note.IsNew = isNew;
        note.Original = note.Box.Text;
        note.TitleTimer?.Stop();
        note.Opacity = 1;
        note.Box.IsReadOnly = false;
        note.Box.BorderBrush = Theme.Current.AccentBrush;
        if (note.Mode == TextMode.Free) note.Box.Background = Ui.Frozen(0, 0, 0, 110);
        note.Box.Focus();
        note.Box.CaretIndex = note.Box.Text.Length;
        if (!isNew) note.Box.SelectAll();
    }

    private void FinishEdit(bool cancel = false)
    {
        if (editing is not { } note) return;
        editing = null;
        if (cancel) note.Box.Text = note.Original;
        note.Box.Text = note.Box.Text.Trim();
        note.Box.IsReadOnly = true;
        note.Box.BorderBrush = Brushes.Transparent;
        if (note.Mode == TextMode.Free) note.Box.Background = Brushes.Transparent;

        if (note.Box.Text.Length == 0)
        {
            RemoveNote(note, pushUndo: !note.IsNew);
        }
        else
        {
            if (note.IsNew) PushUndo(added: true, NoteElements(note));
            selected = note;
            Place(note);
            if (note.Mode == TextMode.Title) StartTitleTimer(note);
        }
        note.IsNew = false;
        RenumberSteps();
        Focus();
    }

    private UIElement[] NoteElements(TextNote note)
    {
        var els = new List<UIElement>();
        if (note.Arrow != null) els.Add(note.Arrow);
        if (note.TargetDot != null) els.Add(note.TargetDot);
        els.Add(note);
        return [.. els];
    }

    private void RemoveNote(TextNote note, bool pushUndo)
    {
        note.TitleTimer?.Stop();
        var els = NoteElements(note);
        foreach (var el in els) canvas.Children.Remove(el);
        if (pushUndo) PushUndo(added: false, els);
        if (selected == note) selected = null;
        if (editing == note) editing = null;
        RenumberSteps();
    }

    public void DeleteNote(TextNote note)
    {
        if (editing == note) editing = null;
        RemoveNote(note, pushUndo: true);
    }

    private void StartTitleTimer(TextNote note)
    {
        note.TitleTimer?.Stop();
        if (TitleSeconds <= 0) return;
        note.TitleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(TitleSeconds) };
        note.TitleTimer.Tick += (_, _) =>
        {
            note.TitleTimer?.Stop();
            if (editing == note) return;
            RemoveNote(note, pushUndo: false);
        };
        note.TitleTimer.Start();
    }

    // ---------- moving notes ----------

    private void NoteMouseDown(TextNote note, MouseButtonEventArgs e)
    {
        if (editing == note) return; // caret placement inside the editor
        if (editing != null) FinishEdit();
        e.Handled = true;
        selected = note;
        if (e.ClickCount == 2) { BeginEdit(note, isNew: false); return; }
        dragging = note;
        dragMoved = false;
        dragStart = e.GetPosition(canvas);
        dragOffset = new Point(dragStart.X - Canvas.GetLeft(note), dragStart.Y - Canvas.GetTop(note));
        note.CaptureMouse();
    }

    private void NoteMouseMove(TextNote note, MouseEventArgs e)
    {
        if (dragging != note || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(canvas);
        if (!dragMoved && (p - dragStart).Length < 4) return;
        dragMoved = true;
        note.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(note, Math.Clamp(p.X - dragOffset.X, 4, Math.Max(4, CanvasW - note.DesiredSize.Width - 4)));
        Canvas.SetTop(note, Math.Clamp(p.Y - dragOffset.Y, 4, Math.Max(4, CanvasH - note.DesiredSize.Height - 4)));
        UpdateArrow(note);
        e.Handled = true;
    }

    private void NoteMouseUp(TextNote note, MouseButtonEventArgs e)
    {
        if (dragging != note) return;
        dragging = null;
        note.ReleaseMouseCapture();
        e.Handled = true;
        if (note.Mode == TextMode.Title)
        {
            if (!dragMoved) { RemoveNote(note, pushUndo: true); return; } // a plain click dismisses the title
            note.TitleAtTop = Canvas.GetTop(note) + note.DesiredSize.Height / 2 < CanvasH / 2;
            Place(note);
            StartTitleTimer(note);
        }
    }

    private void StartTargetDrag(TextNote note, MouseButtonEventArgs e)
    {
        if (editing != null) FinishEdit();
        draggingTarget = note;
        selected = note;
        note.TargetDot?.CaptureMouse();
        e.Handled = true;
    }

    private void DragTarget(TextNote note, MouseEventArgs e)
    {
        if (draggingTarget != note || e.LeftButton != MouseButtonState.Pressed) return;
        note.Target = e.GetPosition(canvas);
        UpdateArrow(note);
        e.Handled = true;
    }
}

/// <summary>Floating capsule drawer for live screen drawing, laser pointer, step numbers, typed text, and freeze.</summary>
sealed class DrawBar : Window
{
    private readonly DrawOverlay overlay;
    private readonly MiniBar? anchor;
    private System.Drawing.Rectangle dockedMonitor;
    private bool closed;
    private readonly Border subPill = new()
    {
        CornerRadius = new CornerRadius(16),
        Background = Ui.Frozen(16, 21, 32, 244),
        Padding = new Thickness(8, 4, 8, 4),
        BorderBrush = Ui.Frozen(255, 255, 255, 42),
        BorderThickness = new Thickness(1),
        Margin = new Thickness(8, 0, 8, 4),
        HorizontalAlignment = HorizontalAlignment.Center,
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 }
    };
    private readonly Border mainPill = new()
    {
        CornerRadius = new CornerRadius(20),
        Background = Ui.Frozen(16, 21, 32, 244),
        Padding = new Thickness(8, 4, 8, 4),
        BorderBrush = Ui.Frozen(255, 255, 255, 45),
        BorderThickness = new Thickness(1),
        Margin = new Thickness(8, 0, 8, 4),
        HorizontalAlignment = HorizontalAlignment.Center,
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 20, ShadowDepth = 4, Opacity = 0.5 }
    };
    private static readonly Color[] Inks = [Color.FromRgb(0xF4, 0x3F, 0x5E), Color.FromRgb(0xFB, 0xBF, 0x24), Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0x3B, 0x82, 0xF6), Colors.White, Colors.Black];

    public bool ExcludedFromCapture { get; }

    public DrawBar(DrawOverlay overlay, MiniBar? anchor = null)
    {
        this.overlay = overlay;
        this.anchor = anchor;
        ExcludedFromCapture = anchor != null;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; SizeToContent = SizeToContent.WidthAndHeight;
        Content = Ui.Stack(0, subPill, mainPill);
        Ui.Prepare(this);
        Closing += (_, _) => closed = true;
        Closed += (_, _) => closed = true;
        mainPill.MouseLeftButtonDown += (_, _) => { if (anchor == null) try { DragMove(); } catch { } };
        Refresh();
        Ui.NeverActivate(this);
        if (ExcludedFromCapture) Ui.HideFromCapture(this);
    }

    public void ShowDocked(System.Drawing.Rectangle monitor, MiniBar target)
    {
        dockedMonitor = monitor;
        target.PositionChanged += Reposition;
        Closed += (_, _) => target.PositionChanged -= Reposition;
        Show();
        if (ExcludedFromCapture) Ui.HideFromCapture(this);
        Reposition();
    }

    public void ShowOn(System.Drawing.Rectangle monitor)
    {
        dockedMonitor = monitor;
        Show(); UpdateLayout(); var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)(ActualWidth * dpi.DpiScaleX), edge = (int)(12 * dpi.DpiScaleX);
        var mouse = System.Windows.Forms.Cursor.Position;
        int x = monitor.Contains(mouse) ? mouse.X - w / 2 : monitor.X + (monitor.Width - w) / 2;
        Ui.PlacePixels(this, new System.Drawing.Rectangle(Math.Clamp(x, monitor.X + edge, Math.Max(monitor.X + edge, monitor.Right - w - edge)), monitor.Y + (int)(monitor.Height * 0.14), 0, 0), size: false);
    }

    private void Reposition()
    {
        if (closed || anchor == null || !IsLoaded || !IsVisible) return;
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = Math.Max(1, (int)Math.Round(ActualWidth * dpi.DpiScaleX));
        int h = Math.Max(1, (int)Math.Round(ActualHeight * dpi.DpiScaleY));
        var m = dockedMonitor;
        var ar = anchor.ScreenBoundsPixels();
        int edge = (int)Math.Round(6 * dpi.DpiScaleX);
        int gap = (int)Math.Round(4 * dpi.DpiScaleY);
        int x = Math.Clamp(ar.X + (ar.Width - w) / 2, m.X + edge, Math.Max(m.X + edge, m.Right - w - edge));
        int y = ar.Top - h - gap;
        if (y < m.Top + edge) y = Math.Min(m.Bottom - h - edge, ar.Bottom + gap);
        Ui.PlacePixels(this, new System.Drawing.Rectangle(x, y, 0, 0), size: false);
        anchor.KeepAbove();
    }

    public void Refresh()
    {
        if (closed) return;
        Border Tile(UIElement content, bool on, Action click, string tip, double width = 30, double height = 30)
        {
            var b = new Border
            {
                Child = content, Width = width, Height = height, CornerRadius = new CornerRadius(height / 2),
                Background = on ? Theme.Current.AccentStrongBrush : Brushes.Transparent, Cursor = Cursors.Hand
            }.Tip(tip);
            b.MouseLeftButtonDown += (_, e) => { e.Handled = true; click(); if (!closed) Refresh(); };
            return b;
        }

        TextBlock Label(string text, double size = 12.5) => new()
        {
            Text = text, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(7, 0, 7, 0)
        };

        UIElement S(string svg) => Icons.Svg(svg, 14, Brushes.White, 1.9);

        var tools = new (DrawTool Tool, UIElement Icon, string Tip)[]
        {
            (DrawTool.Pen, S(Icons.Pen), Loc.T("Pen (1)", "قلم (1)")),
            (DrawTool.Laser, S(Icons.Laser), Loc.T("Laser pointer (2)", "مؤشر ليزر (2)")),
            (DrawTool.Highlighter, S(Icons.Highlighter), Loc.T("Highlighter (3)", "تظليل (3)")),
            (DrawTool.Arrow, S(Icons.ArrowUpRight), Loc.T("Arrow (4)", "سهم (4)")),
            (DrawTool.Rectangle, S(Icons.Rect), Loc.T("Rectangle (5)", "مستطيل (5)")),
            (DrawTool.Ellipse, S(Icons.Circle), Loc.T("Ellipse (6)", "دائرة (6)")),
            (DrawTool.StepNumber, Label("1", 13.5), Loc.T("Step number (7)", "رقم خطوة (7)")),
            (DrawTool.Blur, S(Icons.BlurDrop), Loc.T("Privacy blur (8)", "تمويه الخصوصية (8)")),
            (DrawTool.Text, S(Icons.TextT), Loc.T("Typed text (9 or T)", "نص مكتوب (9 أو T)"))
        };

        var line = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight };
        foreach (var (tool, icon, tip) in tools)
            line.Children.Add(Tile(icon, overlay.Tool == tool, () => overlay.Tool = tool, tip));
        line.Children.Add(Gap());
        line.Children.Add(Tile(S(Icons.Freeze), overlay.IsFrozen, () => overlay.Freeze(!overlay.IsFrozen), Loc.T("Freeze the picture (F)", "تثبيت الصورة (F)")));
        line.Children.Add(Tile(S(Icons.Undo), false, overlay.Undo, Loc.T("Undo (Ctrl+Z)", "تراجع (Ctrl+Z)")));
        line.Children.Add(Tile(S(Icons.Trash), false, overlay.Clear, Loc.T("Clear all (Delete)", "مسح الكل (Delete)")));
        line.Children.Add(Tile(S(Icons.Close), false, overlay.Close, Loc.T("Finish drawing (Esc)", "إنهاء الرسم (Esc)")));
        mainPill.Child = line;

        var sub = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (overlay.Tool == DrawTool.Text)
        {
            sub.FlowDirection = Loc.Flow;
            var styles = new (TextMode Mode, string En, string Ar, string TipEn, string TipAr)[]
            {
                (TextMode.Free, "Free", "حر", "Click anywhere and type", "انقر أي مكان واكتب"),
                (TextMode.Callout, "Callout", "بطاقة", "Card with an arrow to the point you click", "بطاقة بسهم للنقطة التي تنقرها"),
                (TextMode.Title, "Title", "عنوان", "Big title that fades away on its own", "عنوان كبير يختفي وحده"),
                (TextMode.Step, "Step", "خطوة", "Numbered step with text", "رقم خطوة مع نص")
            };
            foreach (var (mode, en, ar, tipEn, tipAr) in styles)
                sub.Children.Add(Tile(Label(Loc.T(en, ar), 12), overlay.Mode == mode, () => overlay.SetMode(mode), Loc.T(tipEn, tipAr), width: double.NaN, height: 26));
            sub.Children.Add(Gap());
            foreach (var (size, label) in new[] { (26.0, "S"), (38.0, "M"), (52.0, "L") })
                sub.Children.Add(Tile(Label(label, 12), overlay.TextSize == size, () => overlay.SetTextSize(size), Loc.T("Text size", "حجم النص"), width: 26, height: 26));
            if (overlay.Mode == TextMode.Title)
            {
                sub.Children.Add(Gap());
                foreach (var (seconds, label) in new[] { (3.0, "3s"), (4.0, "4s"), (6.0, "6s"), (0.0, "∞") })
                    sub.Children.Add(Tile(Label(label, 12), overlay.TitleSeconds == seconds, () => overlay.SetTitleSeconds(seconds),
                        Loc.T("How long the title stays (∞ = until clicked)", "مدة بقاء العنوان (∞ = حتى تنقره)"), width: 32, height: 26));
            }
            sub.Children.Add(Gap());
            foreach (var ink in Inks)
                sub.Children.Add(Tile(new Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(ink), Stroke = Brushes.White, StrokeThickness = overlay.Ink == ink ? 2.4 : 0.8 }, false, () => overlay.ApplyInk(ink), Loc.T("Colour", "اللون"), width: 24, height: 26));
        }
        else
        {
            sub.FlowDirection = FlowDirection.LeftToRight;
            foreach (var ink in Inks)
                sub.Children.Add(Tile(new Ellipse { Width = 15, Height = 15, Fill = new SolidColorBrush(ink), Stroke = Brushes.White, StrokeThickness = overlay.Ink == ink ? 2.4 : 0.8 }, false, () => overlay.ApplyInk(ink), Loc.T("Colour", "اللون"), width: 26, height: 26));
            sub.Children.Add(Gap());
            foreach (double t in new[] { 4.0, 7.0, 12.0 })
                sub.Children.Add(Tile(new Ellipse { Width = t + 4, Height = t + 4, Fill = Brushes.White }, overlay.Thickness == t, () => overlay.Thickness = t, Loc.T("Thickness", "السُمك"), width: 26, height: 26));
        }
        subPill.Child = sub;
        Reposition();
    }

    private static FrameworkElement Gap() => new Border { Width = 1, Margin = new Thickness(5, 4, 5, 4), Background = Ui.Frozen(255, 255, 255, 42) };
}
