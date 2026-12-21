using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using FollowRecorder.Engine;
using ShapePath = System.Windows.Shapes.Path;

namespace FollowRecorder.UI;

/// <summary>
/// 3.0 Aurora Glass shell: frosted glass sidebar (expandable 288px ↔ 68px pill)
/// with an attached pure-white inner utility rail, a sliding liquid white active
/// tab with concave fillets, Ctrl+K quick search, quick presets with colored dots,
/// and a circular StorageRing card. Logical layout mirrors cleanly under RTL/LTR.
/// </summary>
sealed class MainWindow : Window
{
    public Session Session { get; }
    public Hotkeys Hotkeys { get; } = new();
    private readonly ContentControl host = new() { Focusable = false };
    private readonly Border contentFrame;
    private readonly List<NavTab> tabs = [];
    private readonly List<MiniTab> miniTabs = [];
    private readonly Border notice = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 12, 12, 12), Margin = new Thickness(18, 10, 18, 0), BorderThickness = new Thickness(1) };
    private readonly RecordPage record;
    private readonly LibraryPage library;
    private readonly ScreenshotsPage screenshots;
    private readonly TextBlock libraryCountBadge;
    private readonly Border libraryBadge;
    private readonly TextBlock miniLibraryCountBadge;
    private readonly Border miniLibraryBadge;
    private readonly Border sidebar;
    private readonly Grid sidebarExpanded;
    private readonly DockPanel sidebarCollapsed;
    private readonly ShapePath liquidPath;
    private readonly TranslateTransform pillMove = new();
    private readonly List<(Profile Preset, Border Row, TextBlock Name)> presetRows = [];
    private readonly StackPanel presetStack = new();
    private readonly TextBox searchBox;
    private readonly TextBlock storageVal;
    private readonly TextBlock storageSub;
    private readonly (Grid Control, Action<double, string> Update) storageRing;
    private readonly TextBlock railActiveLabel;
    private bool rebuilding;
    private int page;
    private bool slim;

    private sealed class NavTab
    {
        public required int Index { get; init; }
        public required int Order { get; init; }
        public required Border Card { get; init; }
        public required ShapePath Icon { get; init; }
        public required TextBlock Label { get; init; }
    }

    private sealed class MiniTab
    {
        public required int Index { get; init; }
        public required Border Button { get; init; }
        public required ShapePath Icon { get; init; }
    }

    private TextBlock AuroraText(string text, double size, bool bold = false, bool muted = false) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        Foreground = muted ? Theme.Current.AuroraMutedBrush : Theme.Current.AuroraTextBrush,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };

    private void PaintTab(NavTab tab)
    {
        var p = Theme.Current;
        bool active = tab.Index == page;
        Ui.SetGlassPillSheen(tab.Card, !active);
        if (active)
        {
            tab.Card.Background = Brushes.Transparent;
            tab.Card.BorderBrush = Brushes.Transparent;
        }
        else
        {
            tab.Card.Background = p.AuroraPillBrush;
            tab.Card.BorderBrush = p.AuroraPillBorderBrush;
        }
        tab.Icon.Stroke = active ? p.AuroraRailFgBrush : p.AuroraTextBrush;
        tab.Label.Foreground = active ? p.AuroraRailFgBrush : p.AuroraTextBrush;
        tab.Label.FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold;
    }

    private void PaintMiniTab(MiniTab mt)
    {
        var p = Theme.Current;
        bool active = mt.Index == page;
        Ui.SetGlassPillSheen(mt.Button, !active);
        if (active)
        {
            mt.Button.Background = Brushes.White;
            mt.Button.BorderBrush = p.IsDark ? Brushes.White : p.BorderHighlightBrush;
            mt.Icon.Stroke = p.AuroraRailFgBrush;
        }
        else
        {
            mt.Button.Background = p.AuroraPillBrush;
            mt.Button.BorderBrush = p.AuroraPillBorderBrush;
            mt.Icon.Stroke = p.AuroraTextBrush;
        }
    }

    private void MovePill(bool animate = true)
    {
        var tab = tabs.FirstOrDefault(t => t.Index == page);
        if (tab == null) return;
        double y = tab.Order * 46;
        if (!animate || !IsLoaded)
        {
            pillMove.BeginAnimation(TranslateTransform.YProperty, null);
            pillMove.Y = y;
            return;
        }
        var anim = new DoubleAnimation(y, TimeSpan.FromMilliseconds(260))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        pillMove.BeginAnimation(TranslateTransform.YProperty, anim);
    }

    private static PathGeometry BuildLiquidTabGeometry(double navWidth, double height = 40, double scoop = 14, double gap = 10)
    {
        double r = height / 2.0;
        double joinX = navWidth + gap;
        double overlapX = joinX + 8;
        var fig = new PathFigure { StartPoint = new Point(overlapX, -scoop), IsClosed = true, IsFilled = true };
        fig.Segments.Add(new LineSegment(new Point(joinX, -scoop), true));
        fig.Segments.Add(new ArcSegment(new Point(joinX - scoop, 0), new Size(scoop, scoop), 0, false, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(new Point(r, 0), true));
        fig.Segments.Add(new ArcSegment(new Point(r, height), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true));
        fig.Segments.Add(new LineSegment(new Point(joinX - scoop, height), true));
        fig.Segments.Add(new ArcSegment(new Point(joinX, height + scoop), new Size(scoop, scoop), 0, false, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(new Point(overlapX, height + scoop), true));
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        geo.Freeze();
        return geo;
    }

    public MainWindow()
    {
        Title = "Follow Recorder";
        Width = 1260; Height = 780; MinWidth = 1060; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.Prepare(this);
        var p = Theme.Current;
        slim = Settings.Now.SidebarCollapsed;
        Session = new Session(this);
        record = new RecordPage(this);
        library = new LibraryPage(this);
        screenshots = new ScreenshotsPage(this);

        // ---- expanded brand header ----
        var brandLogoInner = new Grid
        {
            Children =
            {
                Icons.Svg(Icons.Frame, 17, Brushes.White, 2.0),
                new Border
                {
                    Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5),
                    Background = p.RecordRedBrush,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
        var logoBg = new RadialGradientBrush(Color.FromArgb(0x73, 0x60, 0xA5, 0xFA), Color.FromArgb(0xA6, 0x1E, 0x3A, 0x8A))
        { Center = new Point(0.3, 0.3), GradientOrigin = new Point(0.3, 0.3) };
        logoBg.Freeze();
        var brandLogo = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(18),
            Background = logoBg, BorderBrush = p.AuroraPillBorderBrush, BorderThickness = new Thickness(1),
            Child = brandLogoInner, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Follow Recorder"
        };
        System.Windows.Automation.AutomationProperties.SetName(brandLogo, "Follow Recorder");

        var brandText = Ui.Stack(0,
            AuroraText("Follow Recorder", 13.5, bold: true),
            AuroraText(Loc.T("Tutorial studio", "استوديو الشروحات"), 10.5, muted: true));
        brandText.VerticalAlignment = VerticalAlignment.Center;
        brandText.Margin = new Thickness(9, 0, 6, 0);

        var collapseBtn = Ui.GlassPill(
            Icons.Svg(Loc.Arabic ? Icons.ChevronRight : Icons.ChevronLeft, 13, p.AuroraTextBrush, 2.0),
            radius: 14, sheen: true)
            .With(b => { b.Width = 28; b.Height = 28; b.VerticalAlignment = VerticalAlignment.Center; })
            .Tip(Loc.T("Collapse sidebar", "طي القائمة"))
            .Clickable(Loc.T("Collapse sidebar", "طي القائمة"), () => SetSidebarCollapsed(true));

        var brandGrid = new Grid();
        brandGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        brandGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        brandGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        brandGrid.Children.Add(brandLogo.At(0, 0));
        brandGrid.Children.Add(brandText.At(0, 1));
        brandGrid.Children.Add(collapseBtn.At(0, 2));

        // ---- quick search pill (Ctrl+K) ----
        searchBox = new TextBox
        {
            Style = Ui.TransparentTextBoxStyle,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = p.AuroraTextBrush, CaretBrush = p.AuroraTextBrush,
            FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center,
            FlowDirection = Loc.Flow
        };
        System.Windows.Automation.AutomationProperties.SetName(searchBox, Loc.T("Search recordings…", "ابحث في التسجيلات…"));
        var searchHint = AuroraText(Loc.T("Search recordings…", "ابحث في التسجيلات…"), 11.5, muted: true);
        searchHint.IsHitTestVisible = false;
        searchBox.TextChanged += (_, _) => searchHint.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; RunSearch(searchBox.Text.Trim()); } };
        var searchInner = new Grid { Margin = new Thickness(7, 0, 7, 0), Children = { searchHint, searchBox } };
        var searchIcon = Icons.Svg(Icons.Search, 13, p.AuroraMutedBrush).With(i => i.VerticalAlignment = VerticalAlignment.Center);
        var keycap = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 1, 5, 2),
            Background = p.IsDark ? Ui.Frozen(255, 255, 255, 26) : Ui.Frozen(15, 23, 42, 16),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "Ctrl K", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = p.AuroraMutedBrush, FlowDirection = FlowDirection.LeftToRight }
        };
        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.Children.Add(searchIcon.At(0, 0));
        searchGrid.Children.Add(searchInner.At(0, 1));
        searchGrid.Children.Add(keycap.At(0, 2));
        var searchPill = Ui.GlassPill(searchGrid, radius: 18, padding: new Thickness(11, 0, 9, 0), sheen: true)
            .With(b => { b.Height = 36; b.Cursor = Cursors.IBeam; });
        searchPill.MouseLeftButtonUp += (_, _) => searchBox.Focus();

        // ---- primary nav with sliding liquid white tab ----
        libraryCountBadge = new TextBlock
        {
            Text = "", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = p.AuroraAmberTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight
        };
        libraryBadge = new Border
        {
            MinWidth = 20, Height = 20, CornerRadius = new CornerRadius(10),
            Padding = new Thickness(5, 0, 5, 0),
            Background = p.AuroraAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            Child = libraryCountBadge
        };

        Border NavButton(int order, int index, string svg, string name, bool badge = false)
        {
            var icon = Icons.Svg(svg, 16, p.AuroraTextBrush);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var label = AuroraText(name, 12.5, bold: true);
            label.Margin = new Thickness(9, 0, 6, 0);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(icon.At(0, 0));
            grid.Children.Add(label.At(0, 1));
            if (badge) grid.Children.Add(libraryBadge.At(0, 2));

            var card = Ui.GlassPill(grid, radius: 20, padding: new Thickness(13, 0, 11, 0), sheen: true)
                .With(b => b.Height = 40)
                .Tip(name)
                .Clickable(name, () => Go(index));
            tabs.Add(new NavTab { Index = index, Order = order, Card = card, Icon = icon, Label = label });
            return card;
        }

        var navStack = Ui.Stack(6,
            NavButton(0, 0, Icons.RecordCircle, Loc.T("New recording", "تسجيل جديد")),
            NavButton(1, 1, Icons.Library, Loc.T("Library", "المكتبة"), badge: true),
            NavButton(2, 3, Icons.Camera, Loc.T("Screenshots", "لقطات الشاشة")),
            NavButton(3, 2, Icons.Settings, Loc.T("Settings", "الإعدادات")));

        liquidPath = new ShapePath
        {
            Fill = Brushes.White,
            IsHitTestVisible = false,
            RenderTransform = pillMove,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 14, ShadowDepth = 2, Opacity = p.IsDark ? 0.25 : 0.10 }
        };
        var pillCanvas = new Canvas { IsHitTestVisible = false, ClipToBounds = false };
        Canvas.SetLeft(liquidPath, 0);
        Canvas.SetTop(liquidPath, 0);
        pillCanvas.Children.Add(liquidPath);

        var navHost = new Grid { ClipToBounds = false, Children = { pillCanvas, navStack } };
        navHost.SizeChanged += (_, _) =>
        {
            if (navHost.ActualWidth > 40)
                liquidPath.Data = BuildLiquidTabGeometry(navHost.ActualWidth, height: 40, scoop: 14, gap: 10);
        };

        // ---- quick presets header + list ----
        var addPresetMini = Ui.GlassPill(
            Icons.Svg(Icons.Plus, 10, p.AuroraTextBrush, 2.0),
            radius: 9, sheen: false)
            .With(b => { b.Width = 18; b.Height = 18; })
            .Tip(Loc.T("Save current settings as preset", "حفظ الإعدادات الحالية كقالب"))
            .Clickable(Loc.T("Save current settings as preset", "حفظ الإعدادات الحالية كقالب"), () => { Go(0); record.SavePreset(); });
        var presetsHead = new Grid { Margin = new Thickness(6, 2, 4, 0) };
        presetsHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        presetsHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        presetsHead.Children.Add(AuroraText(Loc.T("QUICK PRESETS", "قوالب سريعة"), 10, bold: true, muted: true).At(0, 0));
        presetsHead.Children.Add(addPresetMini.At(0, 1));

        RebuildPresets();
        var presetsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = presetStack
        };

        // ---- storage ring card (replaces old bar/Go Pro) ----
        storageRing = Ui.StorageRing(36, 3.0);
        storageRing.Update(0.28, "—");
        storageVal = AuroraText(Loc.T("Checking…", "جارٍ الفحص…"), 11.5, bold: true);
        storageSub = AuroraText($"v{App.Version}", 9.5, muted: true).With(t => t.FlowDirection = FlowDirection.LeftToRight);
        var storageInfo = Ui.Stack(1, storageVal, storageSub)
            .With(s => { s.VerticalAlignment = VerticalAlignment.Center; s.Margin = new Thickness(6, 0, 6, 0); });
        var folderQuickBtn = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(9, 5, 9, 5),
            Background = p.GoldButtonBrush, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = Loc.T("Folder", "المجلد"), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = p.GoldTextBrush }
        }.Tip(Loc.T("Open recordings folder", "افتح مجلد التسجيلات"))
         .Clickable(Loc.T("Open recordings folder", "افتح مجلد التسجيلات"), () =>
         {
             try { Directory.CreateDirectory(Settings.Now.Folder); } catch { }
             Shell.Open(Settings.Now.Folder);
         });

        var storageGrid = new Grid();
        storageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        storageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        storageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        storageGrid.Children.Add(storageRing.Control.At(0, 0));
        storageGrid.Children.Add(storageInfo.At(0, 1));
        storageGrid.Children.Add(folderQuickBtn.At(0, 2));
        var storageCard = Ui.GlassPill(storageGrid, radius: 18, padding: new Thickness(9, 8, 9, 8), sheen: false);

        var navColDock = new DockPanel { ClipToBounds = false };
        DockPanel.SetDock(storageCard, Dock.Bottom);
        navColDock.Children.Add(storageCard);
        // 4.0: the old quality presets left the sidebar; output presets live in "More options".
        presetsHead.Visibility = Visibility.Collapsed; presetsScroll.Visibility = Visibility.Collapsed;
        var sideTop = Ui.Stack(11, brandGrid, searchPill, navHost, presetsHead);
        sideTop.ClipToBounds = false;
        DockPanel.SetDock(sideTop, Dock.Top);
        navColDock.Children.Add(sideTop);
        presetsScroll.Margin = new Thickness(0, 6, 0, 10);
        navColDock.Children.Add(presetsScroll);
        Panel.SetZIndex(navColDock, 1);

        // ---- pure white attached inner vertical utility rail ----
        Border RailCircleBtn(string svg, string tip, Action click)
        {
            var icon = Icons.Svg(svg, 14, Ui.Frozen(0x33, 0x41, 0x55), 1.8);
            var b = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(16),
                Background = p.AuroraRailBtnBrush, Child = icon
            }.Tip(tip).Clickable(tip, click);
            b.MouseEnter += (_, _) => b.Background = p.AuroraRailBtnHoverBrush;
            b.MouseLeave += (_, _) => b.Background = p.AuroraRailBtnBrush;
            return b;
        }

        var railRecBtn = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(11),
            Background = p.AccentStrongBrush,
            Effect = new DropShadowEffect { Color = p.AccentStrong, BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 },
            Child = new Border
            {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(6),
                Background = p.RecordRedBrush, BorderBrush = Brushes.White, BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        }.Tip(Loc.T("Start recording now", "ابدأ التسجيل فورًا"))
         .Clickable(Loc.T("Start recording now", "ابدأ التسجيل فورًا"), () => { if (!Session.Busy) { record.Leave(); _ = Session.Record(); } });

        var railActions = Ui.Stack(10,
            railRecBtn,
            RailCircleBtn(Icons.Plus, Loc.T("Import video", "استيراد فيديو"), () => { Go(1); library.Import(); }),
            RailCircleBtn(Icons.Camera, Loc.T("Quick screenshot", "لقطة سريعة"), () => Session.Run(Command.Screenshot)),
            RailCircleBtn(Icons.Folder, Loc.T("Open recordings folder", "فتح مجلد التسجيلات"), () =>
            {
                try { Directory.CreateDirectory(Settings.Now.Folder); } catch { }
                Shell.Open(Settings.Now.Folder);
            }));
        railActions.HorizontalAlignment = HorizontalAlignment.Center;

        railActiveLabel = new TextBlock
        {
            Text = "R\u2009E\u2009C\u2009O\u2009R\u2009D",
            FontSize = 9.5, FontWeight = FontWeights.Bold,
            Foreground = Ui.Frozen(0x94, 0xA3, 0xB8),
            FlowDirection = FlowDirection.LeftToRight,
            LayoutTransform = new RotateTransform(-90),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 6, 0, 2)
        };

        var railDock = new DockPanel();
        DockPanel.SetDock(railActions, Dock.Top);
        railDock.Children.Add(railActions);
        railDock.Children.Add(railActiveLabel);

        var whiteRail = new Border
        {
            Width = 52, CornerRadius = new CornerRadius(20), Padding = new Thickness(0, 10, 0, 10),
            Background = p.AuroraRailBgBrush,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 2, Opacity = p.IsDark ? 0.28 : 0.12 },
            Child = railDock
        };
        Panel.SetZIndex(whiteRail, 0);

        sidebarExpanded = new Grid { ClipToBounds = false, Visibility = slim ? Visibility.Collapsed : Visibility.Visible };
        sidebarExpanded.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sidebarExpanded.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        sidebarExpanded.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        sidebarExpanded.Children.Add(navColDock.At(0, 0));
        sidebarExpanded.Children.Add(whiteRail.At(0, 2));

        // ---- collapsed slim pill view ----
        var miniLogo = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20),
            Background = logoBg, BorderBrush = p.AuroraPillBorderBrush, BorderThickness = new Thickness(1),
            Child = new Grid
            {
                Children =
                {
                    Icons.Svg(Icons.Frame, 17, Brushes.White, 2.0),
                    new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), Background = p.RecordRedBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        }.Tip(Loc.T("Expand sidebar", "توسيع القائمة"))
         .Clickable(Loc.T("Expand sidebar", "توسيع القائمة"), () => SetSidebarCollapsed(false));

        var miniSearch = Ui.GlassPill(Icons.Svg(Icons.Search, 15, p.AuroraTextBrush), radius: 18, sheen: true)
            .With(b => { b.Width = 36; b.Height = 36; })
            .Tip(Loc.T("Search", "بحث"))
            .Clickable(Loc.T("Search", "بحث"), () => { SetSidebarCollapsed(false); searchBox.Focus(); });

        miniLibraryCountBadge = new TextBlock
        {
            Text = "", FontSize = 8.5, FontWeight = FontWeights.Bold, Foreground = p.AuroraAmberTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight
        };
        miniLibraryBadge = new Border
        {
            MinWidth = 15, Height = 15, CornerRadius = new CornerRadius(7.5),
            Padding = new Thickness(3, 0, 3, 0),
            Background = p.AuroraAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -3, -3, 0),
            IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            Child = miniLibraryCountBadge
        };

        UIElement MiniNavButton(int index, string svg, string name, bool badge = false)
        {
            var icon = Icons.Svg(svg, 16, p.AuroraTextBrush);
            var btn = Ui.GlassPill(icon, radius: 20, sheen: true)
                .With(b => { b.Width = 40; b.Height = 40; })
                .Tip(name)
                .Clickable(name, () => Go(index));
            miniTabs.Add(new MiniTab { Index = index, Button = btn, Icon = icon });
            if (!badge) return btn;
            return new Grid { Width = 40, Height = 40, Children = { btn, miniLibraryBadge } };
        }

        Border MiniDivider() => new() { Width = 24, Height = 1, Background = p.BrushOf(p.IsDark ? Colors.White : Colors.Black, 0.16), Margin = new Thickness(0, 2, 0, 2) };

        var dotColors = new[] { Color.FromRgb(0xFB, 0xBF, 0x24), Color.FromRgb(0x34, 0xD3, 0x99), Color.FromRgb(0xF4, 0x72, 0xB6) };
        var miniDots = Ui.Stack(7);
        var builtIns = Profile.BuiltIn();
        for (int i = 0; i < Math.Min(3, builtIns.Count); i++)
        {
            var pr = builtIns[i];
            string lbl = pr.Name switch { "Reels" => Loc.T("Quick Reels", "ريلز"), "YouTube" => Loc.T("YouTube", "يوتيوب"), _ => pr.Name };
            miniDots.Children.Add(new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
                Background = p.BrushOf(dotColors[i]),
                HorizontalAlignment = HorizontalAlignment.Center
            }.Tip(lbl).Clickable(lbl, () => { Settings.Now.Current = pr.Clone(); Settings.Now.Save(); Go(0); }));
        }

        var miniTop = Ui.Stack(8,
            miniLogo,
            miniSearch,
            MiniDivider(),
            MiniNavButton(0, Icons.RecordCircle, Loc.T("New recording", "تسجيل جديد")),
            MiniNavButton(1, Icons.Library, Loc.T("Library", "المكتبة"), badge: true),
            MiniNavButton(3, Icons.Camera, Loc.T("Screenshots", "لقطات الشاشة")),
            MiniNavButton(2, Icons.Settings, Loc.T("Settings", "الإعدادات")),
            MiniDivider(),
            miniDots);
        miniTop.HorizontalAlignment = HorizontalAlignment.Center;

        var miniExpand = Ui.GlassPill(
            Icons.Svg(Loc.Arabic ? Icons.ChevronLeft : Icons.ChevronRight, 14, p.AuroraAmberBrush, 2.2),
            radius: 18, sheen: true)
            .With(b => { b.Width = 36; b.Height = 36; b.HorizontalAlignment = HorizontalAlignment.Center; })
            .Tip(Loc.T("Expand sidebar", "توسيع القائمة"))
            .Clickable(Loc.T("Expand sidebar", "توسيع القائمة"), () => SetSidebarCollapsed(false));

        sidebarCollapsed = new DockPanel { Visibility = slim ? Visibility.Visible : Visibility.Collapsed };
        DockPanel.SetDock(miniExpand, Dock.Bottom);
        sidebarCollapsed.Children.Add(miniExpand);
        sidebarCollapsed.Children.Add(miniTop);

        sidebar = Ui.GlassPanel(
            new Grid { ClipToBounds = false, Children = { sidebarExpanded, sidebarCollapsed } },
            radius: slim ? 34 : 28,
            padding: new Thickness(10),
            shadow: true);
        sidebar.ClipToBounds = false;
        sidebar.Width = slim ? 68 : 288;

        // ---- workspace area ----
        var right = new DockPanel();
        DockPanel.SetDock(notice, Dock.Bottom);
        right.Children.Add(notice);
        right.Children.Add(host);

        contentFrame = new Border
        {
            Margin = new Thickness(12, 0, 0, 0),
            CornerRadius = new CornerRadius(24),
            Child = right
        };

        var mainBody = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(sidebar, Dock.Left);
        mainBody.Children.Add(sidebar);
        mainBody.Children.Add(contentFrame);

        var titleRight = Ui.Line(8,
            new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(5),
                Background = p.AccentStrongBrush, VerticalAlignment = VerticalAlignment.Center,
                Child = Icons.Svg(Icons.Frame, 11, Brushes.White, 2.0)
            },
            new TextBlock
            {
                Text = $"Follow Recorder {App.Version}", FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = p.AuroraTextBrush, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center
            });

        Content = WindowChromeHelper.WrapChrome(this, mainBody, titleRight, null, true, Close, aurora: true);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && !HotkeyBox.Listening)
            {
                e.Handled = true;
                if (slim) SetSidebarCollapsed(false);
                searchBox.Focus();
                searchBox.SelectAll();
            }
        };

        Go(0);
        PaintPresetRows();

        Hotkeys.Pressed += c => { if (!HotkeyBox.Listening) Session.Run(c); };
        RegisterKeys();
        Session.Saved += OnSaved;
        Session.Changed += () => { if (Session.Busy) Exporter.Go.Reset(); else Exporter.Go.Set(); }; // a recording has the machine to itself
        Session.Failed += m => Notice(m, Ui.Red);
        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) OpenPath(files[0]); };
        Closing += (_, e) =>
        {
            if (rebuilding) return;
            if (Session.Busy) { e.Cancel = true; Session.Stop(); return; }
            foreach (var w in Application.Current.Windows.OfType<EditorWindow>().ToList()) { w.Close(); if (w.IsVisible) { e.Cancel = true; return; } }
        };
        Closed += (_, _) => { record.Leave(); Session.Close(); Hotkeys.Dispose(); Settings.Now.Save(); };
        Loaded += (_, _) =>
        {
            CheckInterrupted();
            RefreshSidebarStats();
            if (!slim && navHost.ActualWidth > 40)
                liquidPath.Data = BuildLiquidTabGeometry(navHost.ActualWidth, height: 40, scoop: 14, gap: 10);
            MovePill(animate: false);
        };
    }

    /// <summary>Collapse the Aurora sidebar to its narrow pill, or expand it back.</summary>
    internal void SetSidebarCollapsed(bool collapsed)
    {
        if (slim == collapsed) return;
        slim = collapsed;
        Settings.Now.SidebarCollapsed = slim;
        Settings.Now.Save();
        sidebarExpanded.Visibility = slim ? Visibility.Collapsed : Visibility.Visible;
        sidebarCollapsed.Visibility = slim ? Visibility.Visible : Visibility.Collapsed;
        sidebar.CornerRadius = new CornerRadius(slim ? 34 : 28);
        double targetW = slim ? 68 : 288;
        if (!IsLoaded)
        {
            sidebar.BeginAnimation(WidthProperty, null);
            sidebar.Width = targetW;
        }
        else
        {
            var anim = new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(260))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            sidebar.BeginAnimation(WidthProperty, anim);
        }
        if (!slim) Dispatcher.InvokeAsync(() => MovePill(animate: false));
    }

    public void RebuildPresets()
    {
        var p = Theme.Current;
        presetStack.Children.Clear();
        presetRows.Clear();
        Color[] dotColors =
        [
            Color.FromRgb(0xFB, 0xBF, 0x24), // Reels amber
            Color.FromRgb(0x34, 0xD3, 0x99), // YouTube emerald
            Color.FromRgb(0xF4, 0x72, 0xB6), // Detailed pink
            Color.FromRgb(0x81, 0x8C, 0xF8)  // Custom indigo
        ];
        int pi = 0;
        foreach (var preset in Profile.BuiltIn().Concat(Settings.Now.Presets))
        {
            var captured = preset;
            string display = preset.Name switch
            {
                "Reels" => Loc.T("Quick Reels", "ريلز سريع"),
                "YouTube" => Loc.T("YouTube 16:9", "يوتيوب سلس"),
                _ => preset.Name
            };
            string tag = preset.ShortSide == 0 ? "1:1" : preset.ShortSide >= 1440 ? "2K" : $"{preset.Fps}f";
            var dot = new Border
            {
                Width = 8, Height = 8, CornerRadius = new CornerRadius(4),
                Background = p.BrushOf(dotColors[pi % dotColors.Length]),
                VerticalAlignment = VerticalAlignment.Center
            };
            var name = AuroraText(display, 11.5);
            name.Margin = new Thickness(7, 0, 6, 0);
            var tagText = new TextBlock
            {
                Text = tag, FontSize = 10, Foreground = p.AuroraMutedBrush,
                FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(dot.At(0, 0));
            grid.Children.Add(name.At(0, 1));
            grid.Children.Add(tagText.At(0, 2));

            var row = Ui.GlassPill(grid, radius: 11, padding: new Thickness(9, 0, 9, 0), sheen: true)
                .With(b => { b.Height = 32; if (presetStack.Children.Count > 0) b.Margin = new Thickness(0, 4, 0, 0); })
                .Tip(display)
                .Clickable(display, () =>
                {
                    Settings.Now.Current = captured.Clone();
                    Settings.Now.Save();
                    Go(0);
                });
            presetStack.Children.Add(row);
            presetRows.Add((preset, row, name));
            pi++;
        }
        PaintPresetRows();
    }

    private void RunSearch(string query)
    {
        if (query.Length == 0) return;
        foreach (var tab in tabs)
            if (tab.Label.Text.Contains(query, StringComparison.OrdinalIgnoreCase)) { Go(tab.Index); return; }
        foreach (var (preset, _, name) in presetRows)
            if (name.Text.Contains(query, StringComparison.OrdinalIgnoreCase) || preset.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                Settings.Now.Current = preset.Clone();
                Settings.Now.Save();
                Go(0);
                return;
            }
        Go(1);
        Dispatcher.InvokeAsync(() => library.FocusSearch(query));
    }

    private static bool SameProfile(Profile a, Profile b) =>
        System.Text.Json.JsonSerializer.Serialize(a.Clone("")) == System.Text.Json.JsonSerializer.Serialize(b.Clone(""));

    private void PaintPresetRows()
    {
        var p = Theme.Current;
        foreach (var (preset, row, name) in presetRows)
        {
            bool on = preset.Name == Settings.Now.Current.Name && SameProfile(preset, Settings.Now.Current);
            row.Background = on ? p.BrushOf(p.Accent, p.IsDark ? 0.22 : 0.14) : p.AuroraPillBrush;
            row.BorderBrush = on ? p.BrushOf(p.AccentLight, 0.65) : p.AuroraPillBorderBrush;
            name.FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
        }
    }

    /// <summary>Library count badge and real free space on the recordings drive.</summary>
    public void RefreshSidebarStats()
    {
        string folder = Settings.Now.Folder;
        _ = Task.Run(() =>
        {
            int count = 0;
            try
            {
                var dir = new DirectoryInfo(folder);
                if (dir.Exists)
                {
                    var projects = dir.EnumerateDirectories("*" + FollowCore.RecordingProject.Extension).Select(d => Path.GetFileNameWithoutExtension(d.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    count += projects.Count;
                    string[] working = [".recording.mp4", ".partial.mp4", ".exporting.mp4"];
                    // 4.0: a project's own MP4 is shown on the project's card, so it is not counted again.
                    count += dir.EnumerateFiles("*.mp4").Count(f => !working.Any(w => f.Name.EndsWith(w, StringComparison.OrdinalIgnoreCase)) && !projects.Contains(Path.GetFileNameWithoutExtension(f.Name)));
                }
            }
            catch { }

            string val = Loc.T("Free space N/A", "المساحة غير معروفة");
            string sub = $"v{App.Version}";
            double usedFraction = 0;
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(folder))!;
                var drive = new DriveInfo(root);
                long free = drive.AvailableFreeSpace, total = drive.TotalSize;
                usedFraction = total > 0 ? 1.0 - (double)free / total : 0;
                val = free >= 1_000_000_000
                    ? Loc.T($"{free / 1e9:0} GB free", $"{free / 1e9:0} GB متاح")
                    : Loc.T($"{free / 1e6:0} MB free", $"{free / 1e6:0} MB متاح");
                sub = $"{root} · v{App.Version}";
            }
            catch { }

            Dispatcher.InvokeAsync(() =>
            {
                string badgeText = count > 99 ? "99+" : count.ToString();
                libraryCountBadge.Text = badgeText;
                miniLibraryCountBadge.Text = badgeText;
                var vis = count > 0 ? Visibility.Visible : Visibility.Collapsed;
                libraryBadge.Visibility = vis;
                miniLibraryBadge.Visibility = vis;
                storageVal.Text = val;
                storageSub.Text = sub;
                storageRing.Update(usedFraction, $"{(int)Math.Round(usedFraction * 100)}%");
            });
        });
    }

    public void CloseForRebuild() { rebuilding = true; Close(); }

    public void RegisterKeys()
    {
        Hotkeys.Register(Settings.Now.Hotkeys);
        if (Hotkeys.Refused.Count > 0)
            Notice(Loc.T("These shortcuts are used by another program: ", "هذه الاختصارات مستخدمة في برنامج آخر: ") + "\u2066" + string.Join(Loc.T(", ", "، "), Hotkeys.Refused.Select(c => Settings.Now.Hotkeys[c])) + "\u2069",
                Ui.Amber, (Loc.T("Change", "تغيير"), () => { SettingsPage.Section = 1; Go(2); }));
    }

    public void Go(int index)
    {
        var p = Theme.Current;
        page = index;
        foreach (var tab in tabs) PaintTab(tab);
        foreach (var mt in miniTabs) PaintMiniTab(mt);
        MovePill();
        PaintPresetRows();
        string raw = index switch { 0 => "RECORD", 1 => "LIBRARY", 3 => "SHOTS", _ => "SETTINGS" };
        railActiveLabel.Text = string.Join("\u2009", raw.ToCharArray());

        if (index == 0)
        {
            contentFrame.Background = Brushes.Transparent;
            contentFrame.BorderBrush = Brushes.Transparent;
            contentFrame.BorderThickness = new Thickness(0);
        }
        else
        {
            contentFrame.Background = p.AuroraPanelBrush;
            contentFrame.BorderBrush = p.AuroraPanelBorderBrush;
            contentFrame.BorderThickness = new Thickness(1);
        }

        if (index != 0) record.Leave();
        host.Content = index switch { 0 => record.View(), 1 => library.View(), 3 => screenshots.View(), _ => new SettingsPage(this).View() };
        RefreshSidebarStats();
    }

    /// <summary>A message that stays until it is closed or replaced, with a few actions.</summary>
    public void Notice(string text, Brush color, params (string Text, Action Run)[] actions)
    {
        var p = Theme.Current;
        var close = Ui.SvgButton(Icons.Close, null, () => notice.Visibility = Visibility.Collapsed, size: 10).Tip(Loc.T("Close", "إغلاق"));
        var buttons = Ui.Line(8, [.. actions.Select(a => Ui.Button(null, a.Text, () => { notice.Visibility = Visibility.Collapsed; a.Run(); })), close]);
        var d = new DockPanel(); DockPanel.SetDock(buttons, Dock.Right); d.Children.Add(buttons);
        d.Children.Add(Ui.Line(12, new Border { Width = 5, CornerRadius = new CornerRadius(3), Background = color }, Ui.Text(text).With(t => t.MaxWidth = 520)));
        notice.Child = d;
        notice.Background = p.BgElevatedBrush;
        notice.BorderBrush = p.BorderHighlightBrush;
        notice.Visibility = Visibility.Visible;
    }

    private void OnSaved(RecordingResult r)
    {
        RefreshSidebarStats();
        if (page == 1) Go(1);
        string text = Loc.T("Saved: ", "تم الحفظ: ") + $"\u2066{Path.GetFileNameWithoutExtension(r.Path)}\u2069  ·  \u2066{Ui.Time(r.Duration)}\u2069";
        if (r.Bytes > 0 && r.Duration > 0.2)
            text += $"  ·  \u2066{r.Bytes / 1e6:0.0} MB ({r.Bytes * 8.0 / r.Duration / 1e6:0.1} Mbit/s)\u2069";
        if (r.Dropped > 0)
            text += Loc.T($"  ·  {r.Dropped} skipped", $"  ·  تخطّى {r.Dropped}");
        if (r.Warning != null) text += "\n" + r.Warning;
        var color = r.Warning == null ? Ui.Green : Ui.Amber;
        (string, Action) folder = (Loc.T("Folder", "المجلد"), () => Shell.Reveal(r.Path)), edit = (Loc.T("Edit", "تحرير"), () => OpenPath(r.Path));
        if (r.IsProject && Settings.Now.AutoMp4) _ = MakeMp4(r, r.Warning != null ? r.Warning : null);
        else if (r.IsProject) Notice(text, color, edit, folder);
        else Notice(text, color, (Loc.T("Play", "تشغيل"), () => Shell.Open(r.Path)), edit, folder);
        if (r.IsProject && Settings.Now.OpenEditor) OpenPath(r.Path);
    }

    /// <summary>Automatic MP4s are made one at a time, in the order the recordings finished.</summary>
    private readonly SemaphoreSlim mp4Line = new(1, 1);

    /// <summary>4.0: turn a just-recorded project into its finished MP4 in the background.</summary>
    private async Task MakeMp4(RecordingResult r, string? warning)
    {
        string title = $"\u2066{Path.GetFileNameWithoutExtension(r.Path)}\u2069";
        (string, Action) edit = (Loc.T("Edit", "تحرير"), () => OpenPath(r.Path));
        using var cancel = new CancellationTokenSource();
        (string, Action) stopIt = (Loc.T("Cancel", "إلغاء"), () => cancel.Cancel());
        Notice(Loc.T("Saved. Making the MP4…", "تم الحفظ. جارٍ إخراج MP4…") + "  " + title + (warning != null ? "\n" + warning : ""), Ui.Accent, stopIt, edit);
        await mp4Line.WaitAsync();
        string? made = null;
        try
        {
            var project = await Task.Run(() => FollowCore.RecordingProject.Load(r.Path));
            var c = Settings.Now.Current;
            var options = AutoExport.OptionsFor(project, Path.GetDirectoryName(r.Path.TrimEnd('\\', '/')) ?? Settings.Now.Folder, c.ShortSide, c.Fps, c.Codec, c.Quality);
            var watch = System.Diagnostics.Stopwatch.StartNew(); long shown = 0;
            var progress = new Progress<double>(v =>
            {
                if (cancel.IsCancellationRequested || watch.ElapsedMilliseconds - shown < 400) return; shown = watch.ElapsedMilliseconds;
                string left = v > .03 ? "  ·  " + Loc.T($"{Ui.Time(watch.Elapsed.TotalSeconds * (1 - v) / v)} left", $"المتبقي {Ui.Time(watch.Elapsed.TotalSeconds * (1 - v) / v)}") : "";
                string wait = Session.Busy ? "  ·  " + Loc.T("waiting for the recording to end", "ينتظر انتهاء التسجيل") : "";
                Notice(Loc.T("Making the MP4… ", "جارٍ إخراج MP4… ") + $"\u2066{v * 100:0}%\u2069{left}{wait}  " + title, Ui.Accent, stopIt, edit);
            });
            await Task.Run(() => Exporter.Run(project, project.Edit, options, progress, cancel.Token, Settings.Now.AllowHardwareEncoder), cancel.Token);
            made = options.Path;
            long bytes = new FileInfo(made).Length;
            RefreshSidebarStats(); if (page == 1) Go(1);
            Notice(Loc.T("MP4 ready: ", "الفيديو جاهز: ") + $"\u2066{Path.GetFileName(made)}\u2069  ·  \u2066{Ui.Time(r.Duration)}  ·  {bytes / 1e6:0.0} MB\u2069" + (warning != null ? "\n" + warning : ""),
                warning == null ? Ui.Green : Ui.Amber, (Loc.T("Play", "تشغيل"), () => Shell.Open(made)), edit, (Loc.T("Folder", "المجلد"), () => Shell.Reveal(made)));
        }
        catch (OperationCanceledException)
        {
            Notice(Loc.T("The MP4 was not made. The project is saved; export it from the editor when you like.", "لم يُصنع ملف MP4. المشروع محفوظ؛ صدّره من المحرر متى شئت.") + "  " + title, Ui.Amber, edit, (Loc.T("Folder", "المجلد"), () => Shell.Reveal(r.Path)));
        }
        catch (Exception e)
        {
            AppLog.Write("Automatic MP4 failed: " + e);
            Notice(Loc.T("Could not make the MP4: ", "تعذّر إخراج MP4: ") + e.Message + "\n" + Loc.T("The recording is safe in its project; export it from the editor.", "التسجيل محفوظ في مشروعه؛ صدّره من المحرر."), Ui.Amber, edit, (Loc.T("Folder", "المجلد"), () => Shell.Reveal(r.Path)));
        }
        finally { mp4Line.Release(); }
    }

    private void CheckInterrupted()
    {
        var pending = Recovery.Pending(Settings.Now.Folder); if (pending.Count == 0) return;
        string text = pending.Count == 1
            ? Loc.T("A recording was interrupted before it was saved: ", "يوجد تسجيل انقطع قبل حفظه: ") + $"\u2066{Path.GetFileNameWithoutExtension(pending[0].Target)}\u2069"
            : Loc.T($"{pending.Count} recordings were interrupted before they were saved.", $"عدد التسجيلات التي انقطعت قبل حفظها: {pending.Count}.");
        Notice(text, Ui.Amber, (Loc.T("Recover", "استعادة"), async () =>
        {
            int done = 0; string? error = null; Notice(Loc.T("Recovering…", "جارٍ الاستعادة…"), Ui.Accent);
            foreach (var e in pending)
                try { await Task.Run(() => Recovery.Recover(e)); done++; } catch (Exception x) { error = x.Message; AppLog.Write("Recovery: " + x); }
            Go(1); Notice(Loc.T($"Recovered: {done}", $"تمت استعادة: {done}") + (error == null ? "" : "\n" + error), error == null ? Ui.Green : Ui.Amber);
        }));
    }

    /// <summary>Open a project folder, or any video, in the editor.</summary>
    public async void OpenPath(string path)
    {
        try
        {
            if (File.Exists(path) && Path.GetFileName(path) == FollowCore.RecordingProject.FileName) path = Path.GetDirectoryName(path)!;
            var open = Application.Current.Windows.OfType<EditorWindow>().FirstOrDefault(w => string.Equals(w.ProjectFolder, path, StringComparison.OrdinalIgnoreCase));
            if (open != null) { open.Activate(); return; }
            FollowCore.RecordingProject project;
            if (Directory.Exists(path)) project = await Task.Run(() => FollowCore.RecordingProject.Load(path));
            else if (File.Exists(path))
            {
                Notice(Loc.T("Preparing the video for editing…", "جارٍ تجهيز الفيديو للتحرير…"), Ui.Accent);
                project = await Task.Run(() => Exporter.Import(path, Settings.Now.Folder)); notice.Visibility = Visibility.Collapsed; if (page == 1) Go(1);
            }
            else { Notice(Loc.T("File not found: ", "الملف غير موجود:") + path, Ui.Amber); return; }
            if (!File.Exists(project.PathOf(project.ScreenFile)))
            { Notice(Loc.T("The video of this project is missing: ", "فيديو هذا المشروع غير موجود:") + project.PathOf(project.ScreenFile), Ui.Red); return; }
            new EditorWindow(project).Show();
        }
        catch (Exception e) { AppLog.Write("Open " + path + ": " + e); Notice(Loc.T("Could not open this file. ", "تعذّر فتح الملف. ") + e.Message, Ui.Red); }
    }
}

static class Shell
{
    public static void Open(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) { AppLog.Write("Open: " + e.Message); }
    }
    public static void Reveal(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); }
        catch (Exception e) { AppLog.Write("Reveal: " + e.Message); }
    }
}
