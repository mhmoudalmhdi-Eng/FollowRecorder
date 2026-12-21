using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using FollowRecorder.Engine;
using Path = System.Windows.Shapes.Path;

namespace FollowRecorder.UI;

/// <summary>
/// 2.7 floating recording capsule: compact horizontal pill at the bottom-center
/// right above the taskbar, freely draggable anywhere (including over the taskbar)
/// with saved position, excluded from capture, never stealing focus, auto-hiding
/// into a tiny micro timer pill while idle and expanding immediately on hover.
/// When drawing is opened, DrawBar docks directly above this capsule as one unit.
/// </summary>
sealed class MiniBar : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(75) };
    private readonly Recorder recorder;
    private readonly RecorderOptions options;
    private readonly System.Drawing.Rectangle monitorBounds;
    private readonly TextBlock time, detail, miniTime;
    private readonly Border statusDot, miniDot, host;
    private readonly Border? micLiveDot, miniMicDot;
    private readonly StackPanel expandedRow, collapsedRow;
    private readonly Button pauseBtn, drawBtn, autoHideBtn, moreBtn;
    private readonly Button? micBtn;
    private readonly Path pauseIcon;
    private readonly Path? micIcon;
    private readonly ContextMenu menu;
    private readonly Func<bool>? frameOn;
    private readonly string? appName;
    private readonly string pauseKey, drawKey;
    private readonly Brush normalBg, hoverBg;
    private readonly DateTime openedUtc = DateTime.UtcNow;
    private DateTime lastActiveUtc = DateTime.UtcNow;
    private bool collapsed;
    private bool dragging;

    private readonly List<(Button Btn, Func<Brush> Idle, Func<Brush> Hover)> circles = new();
    private Button? hovered;

    public event Action? PositionChanged;
    public bool IsDrawingActive { get; private set; }

    public MiniBar(Recorder recorder, RecorderOptions options, Action<Command> run, Action onRestart, Func<bool>? frameOn)
    {
        this.recorder = recorder;
        this.options = options;
        this.frameOn = frameOn;
        monitorBounds = options.Monitor;
        appName = options.App?.Name;

        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight; Title = "Follow Recorder";
        Ui.Prepare(this);
        FlowDirection = FlowDirection.LeftToRight;

        var p = Theme.Current;
        var keys = Settings.Now.Hotkeys;
        string K(Command c) => keys.TryGetValue(c, out var h) && h.IsSet ? $"  ({h})" : "";
        string G(Command c) => keys.TryGetValue(c, out var h) && h.IsSet ? h.ToString() : "";
        pauseKey = K(Command.Pause);
        drawKey = K(Command.Draw);

        normalBg = Ui.Frozen(255, 255, 255, 16);
        hoverBg = Ui.Frozen(255, 255, 255, 40);
        var circleBorder = Ui.Frozen(255, 255, 255, 26);

        var circleStyle = (Style)System.Windows.Markup.XamlReader.Parse("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
              <Setter Property="OverridesDefaultStyle" Value="True"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
                <Border CornerRadius="15" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}">
                  <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                </Border>
              </ControlTemplate></Setter.Value></Setter>
            </Style>
            """);

        Button Circle(UIElement child, Action onClick, string tip, Func<Brush> rest, Func<Brush> hover)
        {
            var b = new Button
            {
                Width = 30, Height = 30, Style = circleStyle,
                Cursor = Cursors.Hand, Focusable = false, IsTabStop = false,
                Background = rest(), BorderThickness = new Thickness(1), BorderBrush = circleBorder,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Content = child
            }.Tip(tip);
            b.Click += (_, e) => { e.Handled = true; lastActiveUtc = DateTime.UtcNow; onClick(); };
            b.MouseEnter += (_, _) => { hovered = b; lastActiveUtc = DateTime.UtcNow; RefreshButtons(); };
            b.MouseLeave += (_, _) => { if (hovered == b) hovered = null; RefreshButtons(); };
            circles.Add((b, rest, hover));
            return b;
        }

        // Subtle 6-dot drag grip
        var grip = new UniformGrid
        {
            Rows = 3, Columns = 2, Width = 8, Height = 12,
            Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.SizeAll, ToolTip = Loc.T("Drag to move anywhere", "اسحب لتحريك الشريط لأي مكان")
        };
        for (int i = 0; i < 6; i++)
            grip.Children.Add(new Ellipse { Width = 2.5, Height = 2.5, Fill = Ui.Frozen(255, 255, 255, 95) });

        // 1) Compact red Stop & Save circle
        var stopSquare = new Border
        {
            Width = 10, Height = 10, CornerRadius = new CornerRadius(2.5),
            Background = p.MiniBarTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var stopBtn = Circle(stopSquare, () => run(Command.Record),
            Loc.T("Stop and save", "إنهاء وحفظ") + K(Command.Record),
            () => p.RecordStrongBrush, () => p.RecordRedBrush);
        stopBtn.Effect = new DropShadowEffect { Color = p.RecordStrong, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.55 };

        // 2) Live dot + tabular timer + optional compact status badge
        statusDot = new Border
        {
            Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = p.RecordRedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        time = new TextBlock
        {
            FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = p.MiniBarTextBrush,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
        detail = new TextBlock
        {
            FontSize = 11, Foreground = p.MiniBarMutedBrush, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0), Visibility = Visibility.Collapsed
        };
        var clock = Ui.Line(5, statusDot, time, detail);
        clock.VerticalAlignment = VerticalAlignment.Center;
        clock.Margin = new Thickness(2, 0, 2, 0);

        // 3) Pause / resume
        pauseIcon = Icons.Svg(Icons.Pause, 13, p.MiniBarTextBrush, 2.0);
        pauseBtn = Circle(pauseIcon, () => run(Command.Pause),
            Loc.T("Pause", "إيقاف مؤقت") + pauseKey,
            () => recorder.Paused ? p.BrushOf(p.Warning, 0.28) : normalBg,
            () => recorder.Paused ? p.BrushOf(p.Warning, 0.42) : hoverBg);

        // 4) Mic mute (only when mic is enabled)
        UIElement? micArea = null;
        if (options.UseMicrophone)
        {
            micIcon = Icons.Svg(Icons.Mic, 13.5, p.MiniBarTextBrush, 1.9);
            micBtn = Circle(micIcon, () => recorder.MicMuted = !recorder.MicMuted,
                Loc.T("Mute microphone", "كتم الميكروفون"),
                () => recorder.MicMuted ? p.BrushOf(p.Warning, 0.28) : normalBg,
                () => recorder.MicMuted ? p.BrushOf(p.Warning, 0.42) : hoverBg);
            micLiveDot = new Border
            {
                Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = p.SuccessBrush,
                BorderThickness = new Thickness(1.5), BorderBrush = p.MiniBarBgBrush,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false
            };
            var micGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            micGrid.Children.Add(micBtn);
            micGrid.Children.Add(micLiveDot);
            micArea = micGrid;
        }

        // 5) Draw & Text drawer toggle
        drawBtn = Circle(Icons.Svg(Icons.Pen, 13, p.MiniBarTextBrush, 1.9),
            () => run(Command.Draw),
            Loc.T("Draw & text tools", "أدوات الرسم والكتابة") + drawKey,
            () => IsDrawingActive ? p.AccentStrongBrush : normalBg,
            () => IsDrawingActive ? p.AccentBrush : hoverBg);

        // 6) Auto-hide toggle button
        autoHideBtn = Circle(Icons.Svg(Icons.Pin, 13, p.MiniBarTextBrush, 1.9),
            () =>
            {
                Settings.Now.MiniBarAutoHide = !Settings.Now.MiniBarAutoHide;
                Settings.Now.Save();
                if (!Settings.Now.MiniBarAutoHide) SetCollapsed(false);
                UpdateAutoHideTip();
                RefreshButtons();
            },
            "",
            () => Settings.Now.MiniBarAutoHide ? p.BrushOf(p.Accent, 0.28) : normalBg,
            () => Settings.Now.MiniBarAutoHide ? p.BrushOf(p.Accent, 0.44) : hoverBg);
        UpdateAutoHideTip();

        // 7) "More" upward menu
        menu = new ContextMenu
        {
            Placement = PlacementMode.Top,
            FlowDirection = Loc.Flow,
            FontFamily = Ui.BodyFont,
            FontSize = 13.5
        };
        AutomationProperties.SetName(menu, Loc.T("More options", "خيارات إضافية"));

        MenuItem Item(string header, Command? cmd, Action click, string? icon = null, bool checkable = false)
        {
            var item = new MenuItem { Header = header, IsCheckable = checkable, FontFamily = Ui.BodyFont, FontSize = 13.5 };
            if (cmd is Command c) item.InputGestureText = G(c);
            if (icon != null) item.Icon = Icons.SvgView(icon, 16, p.TextPrimaryBrush);
            AutomationProperties.SetName(item, header);
            item.Click += (_, _) => { lastActiveUtc = DateTime.UtcNow; click(); };
            return item;
        }

        var zoomItem = Item(Loc.T("Zoom", "تقريب"), Command.Zoom, () => run(Command.Zoom), Icons.ZoomIn, checkable: true);
        menu.Items.Add(zoomItem);

        MenuItem? frameItem = null;
        if (frameOn != null)
        {
            frameItem = Item(Loc.T("Show / hide the frame", "إظهار / إخفاء الإطار"), Command.Frame,
                () => run(Command.Frame), Icons.Eye, checkable: true);
            menu.Items.Add(frameItem);
        }

        menu.Items.Add(Item(Loc.T("Screenshot", "لقطة شاشة"), Command.Screenshot, () =>
        {
            menu.IsOpen = false;
            var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            delay.Tick += (_, _) => { delay.Stop(); run(Command.Screenshot); };
            delay.Start();
        }, Icons.Camera));

        if (options.Mode == RecordMode.Project)
            menu.Items.Add(Item(Loc.T("Add timeline bookmark", "إضافة علامة مرجعية"), Command.Bookmark,
                () => run(Command.Bookmark), Icons.Bookmark));

        menu.Items.Add(new Separator());
        var autoHideMenu = Item(Loc.T("Auto-hide bar when idle", "إخفاء الشريط تلقائيًا عند الخمول"), null, () =>
        {
            Settings.Now.MiniBarAutoHide = !Settings.Now.MiniBarAutoHide;
            Settings.Now.Save();
            if (!Settings.Now.MiniBarAutoHide) SetCollapsed(false);
            UpdateAutoHideTip();
            RefreshButtons();
        }, Icons.Pin, checkable: true);
        menu.Items.Add(autoHideMenu);

        menu.Items.Add(Item(Loc.T("Reset position above taskbar", "إعادة للموضع الافتراضي فوق شريط المهام"), null,
            ResetPosition, Icons.Restart));

        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Loc.T("Restart recording", "إعادة التسجيل"), null, () =>
        {
            menu.IsOpen = false;
            if (Ui.Ask(null, Loc.T("Discard this take and restart recording immediately?", "هل تريد حذف اللقطة الحالية وإعادة بدء التسجيل فورًا؟")))
                onRestart();
        }, Icons.Restart));

        menu.Opened += (_, _) =>
        {
            lastActiveUtc = DateTime.UtcNow;
            zoomItem.IsChecked = recorder.Zoom;
            if (frameItem != null) frameItem.IsChecked = this.frameOn?.Invoke() == true;
            autoHideMenu.IsChecked = Settings.Now.MiniBarAutoHide;
            RefreshButtons();
        };
        menu.Closed += (_, _) => { lastActiveUtc = DateTime.UtcNow; RefreshButtons(); };

        var dots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight
        };
        for (int i = 0; i < 3; i++)
            dots.Children.Add(new Ellipse
            {
                Width = 3.5, Height = 3.5, Fill = p.MiniBarTextBrush,
                Margin = new Thickness(1.25, 0, 1.25, 0), VerticalAlignment = VerticalAlignment.Center
            });
        moreBtn = Circle(dots, () => menu.IsOpen = !menu.IsOpen,
            Loc.T("More options", "خيارات إضافية"),
            () => menu.IsOpen ? hoverBg : normalBg, () => hoverBg);
        menu.PlacementTarget = moreBtn;

        Border Divider() => new()
        {
            Width = 1, Height = 18, Background = Ui.Frozen(255, 255, 255, 36),
            Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center
        };

        expandedRow = Ui.Line(5, grip, stopBtn, clock, Divider(), pauseBtn, micArea, drawBtn, autoHideBtn, moreBtn);
        expandedRow.VerticalAlignment = VerticalAlignment.Center;

        // Ultra-micro collapsed pill (when auto-hidden)
        miniDot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = p.RecordRedBrush, VerticalAlignment = VerticalAlignment.Center };
        miniTime = new TextBlock
        {
            FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = p.MiniBarTextBrush,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(miniTime, FontNumeralAlignment.Tabular);
        if (options.UseMicrophone)
            miniMicDot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = p.SuccessBrush, VerticalAlignment = VerticalAlignment.Center };
        var chevronUp = Icons.Svg(Icons.ChevronUp, 11, p.MiniBarMutedBrush, 2.0);
        collapsedRow = Ui.Line(6, miniDot, miniTime, miniMicDot, chevronUp);
        collapsedRow.VerticalAlignment = VerticalAlignment.Center;
        collapsedRow.Margin = new Thickness(2, 0, 2, 0);
        collapsedRow.Visibility = Visibility.Collapsed;

        var body = new Grid { Children = { expandedRow, collapsedRow } };
        host = new Border
        {
            CornerRadius = new CornerRadius(22),
            Background = p.MiniBarBgBrush,
            BorderBrush = Ui.Frozen(255, 255, 255, 40),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(8),
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 4, Opacity = 0.45 },
            Child = body
        };
        host.MouseEnter += (_, _) =>
        {
            lastActiveUtc = DateTime.UtcNow;
            if (collapsed) SetCollapsed(false);
        };
        host.MouseLeftButtonDown += (_, _) =>
        {
            if (collapsed)
            {
                SetCollapsed(false);
                lastActiveUtc = DateTime.UtcNow;
                return;
            }
            dragging = true;
            try { DragMove(); }
            catch { }
            finally
            {
                dragging = false;
                lastActiveUtc = DateTime.UtcNow;
                ClampAndSavePosition();
                PositionChanged?.Invoke();
            }
        };
        Content = host;

        timer.Tick += (_, _) => Update();
        Loaded += (_, _) => timer.Start();
        Closed += (_, _) => timer.Stop();
        LocationChanged += (_, _) => PositionChanged?.Invoke();
        Update();
        Ui.NeverActivate(this);
        Ui.HideFromCapture(this);

        Show(); UpdateLayout();
        PlaceDefaultOrSaved();
    }

    public void SetDrawingActive(bool active)
    {
        IsDrawingActive = active;
        lastActiveUtc = DateTime.UtcNow;
        if (active) SetCollapsed(false);
        RefreshButtons();
    }

    public void KeepAbove() => Ui.KeepTopmost(this);

    public System.Drawing.Rectangle ScreenBoundsPixels()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return new System.Drawing.Rectangle(
            (int)Math.Round(Left * dpi.DpiScaleX),
            (int)Math.Round(Top * dpi.DpiScaleY),
            Math.Max(1, (int)Math.Round(ActualWidth * dpi.DpiScaleX)),
            Math.Max(1, (int)Math.Round(ActualHeight * dpi.DpiScaleY)));
    }

    private void PlaceDefaultOrSaved()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int barW = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        int barH = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        var m = monitorBounds;
        int x, y;
        if (Settings.Now.MiniBarX is double rx && Settings.Now.MiniBarY is double ry)
        {
            x = (int)Math.Round(m.X + rx * Math.Max(0, m.Width - barW));
            y = (int)Math.Round(m.Y + ry * Math.Max(0, m.Height - barH));
        }
        else
        {
            var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.Bounds == m) ?? System.Windows.Forms.Screen.PrimaryScreen!;
            var work = screen.WorkingArea;
            x = work.X + (work.Width - barW) / 2;
            y = work.Bottom - barH - 2;
        }
        x = Math.Clamp(x, m.X, Math.Max(m.X, m.Right - barW));
        y = Math.Clamp(y, m.Y, Math.Max(m.Y, m.Bottom - barH));
        Ui.PlacePixels(this, new System.Drawing.Rectangle(x, y, 0, 0), size: false);
    }

    private void ResetPosition()
    {
        Settings.Now.MiniBarX = null;
        Settings.Now.MiniBarY = null;
        Settings.Now.Save();
        SetCollapsed(false);
        PlaceDefaultOrSaved();
        PositionChanged?.Invoke();
    }

    private void ClampAndSavePosition()
    {
        if (!IsLoaded) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var m = monitorBounds;
        double minL = m.X / dpi.DpiScaleX, maxL = Math.Max(minL, (m.Right / dpi.DpiScaleX) - ActualWidth);
        double minT = m.Y / dpi.DpiScaleY, maxT = Math.Max(minT, (m.Bottom / dpi.DpiScaleY) - ActualHeight);
        Left = Math.Clamp(Left, minL, maxL);
        Top = Math.Clamp(Top, minT, maxT);
        double spanX = Math.Max(1, maxL - minL), spanY = Math.Max(1, maxT - minT);
        Settings.Now.MiniBarX = Math.Clamp((Left - minL) / spanX, 0, 1);
        Settings.Now.MiniBarY = Math.Clamp((Top - minT) / spanY, 0, 1);
        Settings.Now.Save();
    }

    private void SetCollapsed(bool collapse)
    {
        if (collapsed == collapse) return;
        double oldW = ActualWidth, oldH = ActualHeight;
        collapsed = collapse;
        expandedRow.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        collapsedRow.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        host.Padding = collapsed ? new Thickness(8, 3, 8, 3) : new Thickness(8, 5, 8, 5);
        host.CornerRadius = new CornerRadius(collapsed ? 14 : 22);
        if (!IsLoaded) return;
        UpdateLayout();
        if (oldW > 0 && oldH > 0)
        {
            var m = monitorBounds;
            var dpi = VisualTreeHelper.GetDpi(this);
            double minL = m.X / dpi.DpiScaleX, maxL = Math.Max(minL, (m.Right / dpi.DpiScaleX) - ActualWidth);
            double minT = m.Y / dpi.DpiScaleY, maxT = Math.Max(minT, (m.Bottom / dpi.DpiScaleY) - ActualHeight);
            Left = Math.Clamp(Left + (oldW - ActualWidth) / 2.0, minL, maxL);
            Top = Math.Clamp(Top + (oldH - ActualHeight), minT, maxT);
        }
    }

    private bool IsCursorNearBar()
    {
        if (!IsLoaded) return false;
        var cp = System.Windows.Forms.Cursor.Position;
        var b = ScreenBoundsPixels();
        b.Inflate(10, 10);
        return b.Contains(cp);
    }

    private void UpdateAutoHideTip() =>
        autoHideBtn.Tip(Settings.Now.MiniBarAutoHide
            ? Loc.T("Auto-hide: On (click to keep bar visible)", "الإخفاء التلقائي: مفعّل (انقر لتثبيت الشريط)")
            : Loc.T("Auto-hide: Off (click to auto-hide when idle)", "الإخفاء التلقائي: معطّل (انقر للتصغير عند الخمول)"));

    public static double Meter(double peak) => Math.Clamp((20 * Math.Log10(Math.Max(peak, 1e-5)) + 54) / 54, 0, 1);

    private void RefreshButtons()
    {
        foreach (var (btn, rest, hover) in circles)
            btn.Background = ReferenceEquals(btn, hovered) ? hover() : rest();
    }

    private void Update()
    {
        var p = Theme.Current;
        string elapsed = Ui.Time(recorder.Elapsed);
        time.Text = elapsed;
        miniTime.Text = elapsed;

        pauseIcon.Data = Geometry.Parse(recorder.Paused ? Icons.Play : Icons.Pause);
        pauseIcon.Stroke = recorder.Paused ? p.WarningBrush : p.MiniBarTextBrush;
        string pauseTip = (recorder.Paused ? Loc.T("Resume", "استئناف") : Loc.T("Pause", "إيقاف مؤقت")) + pauseKey;
        if (!Equals(pauseBtn.ToolTip, pauseTip)) pauseBtn.Tip(pauseTip);

        if (micBtn != null && micIcon != null)
        {
            bool muted = recorder.MicMuted;
            micIcon.Data = Geometry.Parse(muted ? Icons.MicOff : Icons.Mic);
            micIcon.Stroke = muted ? p.WarningBrush : p.MiniBarTextBrush;
            if (micLiveDot != null) micLiveDot.Visibility = muted ? Visibility.Collapsed : Visibility.Visible;
            if (miniMicDot != null) miniMicDot.Visibility = muted ? Visibility.Collapsed : Visibility.Visible;
            string micTip = muted ? Loc.T("Unmute microphone", "تشغيل الميكروفون") : Loc.T("Mute microphone", "كتم الميكروفون");
            if (!Equals(micBtn.ToolTip, micTip)) micBtn.Tip(micTip);
        }

        var dotBrush = recorder.Paused ? p.WarningBrush : p.RecordRedBrush;
        statusDot.Background = dotBrush;
        miniDot.Background = dotBrush;

        int frames = recorder.Dropped; string app = appName ?? "";
        string? alert = recorder.Paused ? Loc.T("Paused", "متوقف مؤقتًا")
            : recorder.WaitingForApp ? Loc.T($"Waiting for {app}", $"بانتظار {app}")
            : recorder.AppAway ? Loc.T($"{app} hidden", $"{app} مخفي")
            : frames > 30 ? Loc.T($"{frames} skipped", $"متخطّى: {frames}")
            : recorder.MicMuted ? Loc.T("Mic muted", "مكتوم")
            : null;
        if (alert != null)
        {
            detail.Text = alert;
            if (detail.Visibility != Visibility.Visible) detail.Visibility = Visibility.Visible;
        }
        else if (detail.Visibility != Visibility.Collapsed)
        {
            detail.Visibility = Visibility.Collapsed;
        }

        // Auto-hide state transitions
        bool cursorNear = !dragging && (IsMouseOver || IsCursorNearBar() || menu.IsOpen || IsDrawingActive);
        if (cursorNear)
        {
            lastActiveUtc = DateTime.UtcNow;
            if (collapsed) SetCollapsed(false);
        }
        else if (Settings.Now.MiniBarAutoHide
            && !collapsed
            && !dragging
            && (DateTime.UtcNow - openedUtc).TotalSeconds >= 2.2
            && (DateTime.UtcNow - lastActiveUtc).TotalSeconds >= 1.1)
        {
            SetCollapsed(true);
        }

        RefreshButtons();
    }
}
