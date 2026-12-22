using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FollowCore;
using FollowRecorder.Engine;
using Path = System.Windows.Shapes.Path;

namespace FollowRecorder.UI;

/// <summary>
/// Pro Studio Video Editor. Every edit goes through Do(), is undoable, live-previewed on GPU, and auto-saved.
/// </summary>
sealed class EditorWindow : Window
{
    private readonly RecordingProject project;
    private readonly PreviewPlayer player;
    private readonly Timeline line;
    private EditState Edit => project.Edit;
    private readonly Stack<EditState> undo = new(), redo = new();
    private string lastKey = ""; private long lastEdit;
    private readonly DispatcherTimer save = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Image picture = new() { Stretch = Stretch.Fill, FlowDirection = FlowDirection.LeftToRight };
    private readonly Canvas overlay = new() { FlowDirection = FlowDirection.LeftToRight, Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Grid stage = new() { FlowDirection = FlowDirection.LeftToRight };
    private readonly ContentControl panel = new() { Focusable = false };
    private readonly TextBlock clock = Ui.Text("", 13.5), status = Ui.Text("", 12, dim: true), summary = Ui.Text("", 12, dim: true), savedPillText;
    private readonly Button play, undoButton, redoButton, speedButton;
    private readonly Path playIcon;
    private readonly List<(int Index, Border Card, Path Icon, TextBlock Label)> railTabs = [];
    private Border? topAspectChoices;
    private int tab;
    private bool wholeScreen, showSafe = true, building;
    private float[] levels = [];
    private double minPause = 0.7, zoomStrength = Settings.Now.Current.ZoomFactor, zoomSeconds = Settings.Now.Current.ZoomSeconds;
    private CancellationTokenSource? job;
    private double freezeSeconds = 3;
    private string? hiddenIntroFile, hiddenOutroFile;
    // Voiceover capture: microphone -> voiceover-N.wav while the preview plays.
    private AudioInput? voMic; private RecordingClock? voClock; private WavWriter? voWav; private Thread? voThread;
    private volatile bool voRecording; private string voFile = ""; private double voStartMain;
    public string ProjectFolder => project.Folder;

    private enum StageDrag { None, ZoomFocus, WebcamMove, WebcamResize, BlurMove, BlurResize, CaptionY, AnnotationMove, AnnotationHandle }
    private StageDrag stageDrag;
    private int dragBlurIndex = -1;
    private int dragAnnIndex = -1, dragAnnHandle = -1;
    private double dragAnnX, dragAnnY, dragAnnX2, dragAnnY2;
    private Point stageDragStart;
    private double dragOrigX, dragOrigY, dragOrigW, dragOrigH;

    public EditorWindow(RecordingProject project)
    {
        this.project = project;
        if (Edit.Segments.Count == 0) Edit.Segments = [new Segment(0, project.Duration)];
        Title = project.Name + " — Follow Recorder"; Width = 1340; Height = 880; MinWidth = 1040; MinHeight = 660;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Ui.Prepare(this);
        var p = Theme.Current;

        player = new PreviewPlayer(project, Edit);
        line = new Timeline { Duration = project.Duration, Clicks = project.Events.Clicks, Bookmarks = project.Events.Bookmarks };

        // 4.1 look (4.0.1): the same glass cards on the aurora backdrop as the first screen. Only the frame
        // around the tools changed; every tool, shortcut and panel works as before.

        // ---- top bar: the video shape, then undo / redo / picture and Export ----
        undoButton = Ui.SvgButton(Icons.Undo, null, () => Step(undo, redo)).Tip(Loc.T("Undo (Ctrl+Z)", "تراجع (Ctrl+Z)"));
        redoButton = Ui.SvgButton(Icons.Redo, null, () => Step(redo, undo)).Tip(Loc.T("Redo (Ctrl+Y)", "إعادة (Ctrl+Y)"));
        var thumbBtn = Ui.SvgButton(Icons.Image, null, SaveThumbnail, size: 12.5).Tip(Loc.T("Save the current picture as PNG", "حفظ الصورة الحالية PNG"));
        var exportBtn = Ui.SvgButton(Icons.Export, Loc.T("Export", "تصدير"), Export, primary: true, size: 13.5)
            .Tip(Loc.T("Export MP4 — one or several shapes at once", "تصدير MP4 — شكل واحد أو عدة أشكال دفعة واحدة"));
        exportBtn.MinWidth = 118;

        savedPillText = new TextBlock { Text = Loc.T("Auto-saved", "محفوظ تلقائيًا"), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = p.SuccessBrush };
        var savedPill = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 3, 8, 3), Background = p.BrushOf(p.Success, 0.16), Child = savedPillText, VerticalAlignment = VerticalAlignment.Center };

        var titleRight = Ui.Line(10,
            new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(7), Background = p.RecordRedBrush, Child = Icons.Svg(Icons.Frame, 13, Brushes.White, 2.2) },
            Ui.Text("‎" + project.Name, 14.5, bold: true).With(t => { t.MaxWidth = 320; t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; }),
            savedPill);

        var shapes = new[] { (9, 16), (16, 9), (1, 1), (4, 5), (3, 4), (4, 3), (21, 9) }.ToList();
        if (!shapes.Contains((Edit.AspectW, Edit.AspectH))) shapes.Add((Edit.AspectW, Edit.AspectH));
        topAspectChoices = Ui.Choices(shapes.Select(a => ($"‎{a.Item1}:{a.Item2}", a)), (Edit.AspectW, Edit.AspectH), v => Do(s => (s.AspectW, s.AspectH) = v, "", true), 10);
        topAspectChoices.ToolTip = Loc.T("Shape of the preview. You can export several shapes at once.", "شكل المعاينة. يمكنك تصدير أكثر من شكل دفعة واحدة.");
        topAspectChoices.VerticalAlignment = VerticalAlignment.Center;

        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.Children.Add(Caption(Loc.T("Shape", "شكل الفيديو")).At(0, 0));
        topGrid.Children.Add(topAspectChoices.At(0, 1));
        topGrid.Children.Add(Ui.Line(8, undoButton, redoButton, thumbBtn, new Border { Width = 1, Height = 24, Background = p.BorderHighlightBrush, Margin = new Thickness(4, 0, 4, 0) }, exportBtn)
            .With(x => x.VerticalAlignment = VerticalAlignment.Center).At(0, 3));
        var topBar = Ui.GlassPanel(topGrid, radius: 18, padding: new Thickness(14, 8, 10, 8), shadow: false);

        // ---- side panel: the tabs on the outer edge, their cards beside them, in one glass card ----
        var rail = new StackPanel { Width = 70, Margin = new Thickness(0, 8, 0, 8) };
        var railItems = new (int Id, string Svg, string Label)[]
        {
            (0, Icons.Frame, Loc.T("Frame", "الإطار")),
            (1, Icons.ZoomIn, Loc.T("Zoom", "التكبير")),
            (2, Icons.Scissors, Loc.T("Cuts", "القص")),
            (3, Icons.Captions, Loc.T("Captions", "الترجمة")),
            (4, Icons.Palette, Loc.T("Look", "المظهر")),
            (5, Icons.Volume, Loc.T("Sound", "الصوت")),
            (6, Icons.Highlighter, Loc.T("Notes", "تعليقات")),
            (7, Icons.Video, Loc.T("Intro", "المقدمة"))
        };
        foreach (var (id, svg, lbl) in railItems)
        {
            var ic = Icons.Svg(svg, 16, p.AuroraMutedBrush);
            var tx = Ui.Text(lbl, 10.5, dim: true).With(t => { t.TextAlignment = TextAlignment.Center; t.Margin = new Thickness(0, 3, 0, 0); });
            var b = new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(3, 6, 3, 5), Margin = new Thickness(7, 0, 7, 2),
                BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, Cursor = Cursors.Hand, Focusable = true,
                Child = Ui.Stack(0, ic, tx)
            };
            b.MouseLeftButtonUp += (_, _) => { tab = id; Build(); };
            b.MouseEnter += (_, _) => { if (tab != id) b.Background = p.BrushOf(p.IsDark ? Colors.White : p.Accent, 0.08); };
            b.MouseLeave += (_, _) => { if (tab != id) b.Background = Brushes.Transparent; };
            railTabs.Add((id, b, ic, tx));
            rail.Children.Add(b);
        }
        var sideDock = new DockPanel();
        var railScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = rail }; // short windows: the tabs scroll
        var railBorder = new Border { Child = railScroll, BorderThickness = new Thickness(1, 0, 0, 0), BorderBrush = p.AuroraPillBorderBrush };
        DockPanel.SetDock(railBorder, Dock.Right);
        sideDock.Children.Add(railBorder);
        sideDock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel, Padding = new Thickness(12, 12, 12, 14) });
        var sidePanel = Ui.GlassPanel(sideDock, radius: 20, shadow: false);
        sidePanel.Width = 430;

        // ---- preview: the picture in a glass card, and under it one line saying what you get ----
        stage.Margin = new Thickness(14);
        stage.Children.Add(picture); stage.Children.Add(overlay);
        picture.HorizontalAlignment = overlay.HorizontalAlignment = HorizontalAlignment.Center;
        picture.VerticalAlignment = overlay.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        stage.SizeChanged += (_, _) => Layout_();
        overlay.MouseLeftButtonDown += StageDown;
        overlay.MouseMove += StageMove;
        overlay.MouseLeftButtonUp += (_, _) =>
        {
            if (stageDrag == StageDrag.AnnotationHandle && dragAnnIndex >= 0 && dragAnnIndex < Edit.Annotations.Count &&
                Edit.Annotations[dragAnnIndex].Kind is AnnotationKind.Rectangle or AnnotationKind.Spotlight or AnnotationKind.Callout)
            {
                int i = dragAnnIndex;
                Do(x => { if (i < x.Annotations.Count) x.Annotations[i].Normalize(); }, "annhandle" + i + dragAnnHandle);
            }
            stageDrag = StageDrag.None; dragAnnIndex = -1; overlay.ReleaseMouseCapture();
        };
        var stageCard = new Border
        {
            CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1),
            Background = p.IsDark ? Ui.Frozen(0x05, 0x08, 0x10, 0xC8) : Ui.Frozen(0x0F, 0x17, 0x2A, 0x14), BorderBrush = p.AuroraPanelBorderBrush,
            Child = stage
        };

        var safeToggle = Ui.CompactTogglePill(Icons.Frame, Loc.T("Safe area", "المنطقة الآمنة"), showSafe, v => { showSafe = v; Overlay(); })
            .Tip(Loc.T("Where Reels puts its buttons and text", "حيث تضع الريلز أزرارها ونصوصها"));
        var wholeToggle = Ui.CompactTogglePill(Icons.Monitor, Loc.T("Whole screen", "الشاشة كاملة"), wholeScreen, v => { wholeScreen = v; UpdateView(); })
            .Tip(Loc.T("Show the whole recording around the frame", "عرض التسجيل كله حول الإطار"));
        foreach (var t in new[] { safeToggle, wholeToggle }) { t.Height = 32; t.Width = 150; t.Margin = new Thickness(8, 0, 0, 0); }
        var outIcon = Icons.Svg(Icons.Video, 14, p.IsDark ? p.AccentLightBrush : p.AccentStrongBrush);
        outIcon.VerticalAlignment = VerticalAlignment.Center;
        summary.VerticalAlignment = VerticalAlignment.Center; summary.TextTrimming = TextTrimming.CharacterEllipsis; summary.TextWrapping = TextWrapping.NoWrap;
        var outGrid = new Grid();
        outGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outGrid.Children.Add(outIcon.At(0, 0));
        outGrid.Children.Add(summary.With(t => t.Margin = new Thickness(8, 0, 12, 0)).At(0, 1));
        outGrid.Children.Add(safeToggle.At(0, 2));
        outGrid.Children.Add(wholeToggle.At(0, 3));
        var footer = Ui.GlassPanel(outGrid, radius: 14, padding: new Thickness(14, 6, 8, 6), shadow: false);
        footer.Margin = new Thickness(0, 8, 0, 0);
        var stageColumn = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        stageColumn.Children.Add(footer);
        stageColumn.Children.Add(stageCard);

        // ---- bottom: play, the editing tools in one group, then the timeline, in one glass card ----
        playIcon = Icons.Svg(Icons.Play, 18, Brushes.White);
        play = new Button
        {
            Style = RoundStyle(), Width = 48, Height = 48, Padding = new Thickness(0),
            Background = new RadialGradientBrush(p.AccentLight, p.Accent), BorderBrush = p.BrushOf(Colors.White, 0.30),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = p.Accent, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.45 },
            Cursor = Cursors.Hand, Content = playIcon, VerticalAlignment = VerticalAlignment.Center
        }.Tip(Loc.T("Play / pause (Space)", "تشغيل / إيقاف (Space)"));
        System.Windows.Automation.AutomationProperties.SetName(play, Loc.T("Play", "تشغيل"));
        play.Click += (_, _) => Toggle();

        clock.FlowDirection = FlowDirection.LeftToRight; clock.MinWidth = 150; clock.FontSize = 15; clock.FontWeight = FontWeights.SemiBold;
        clock.VerticalAlignment = VerticalAlignment.Center;
        speedButton = Ui.Button(null, "1.0x", () =>
        {
            player.PlaybackSpeed = player.PlaybackSpeed switch { < 1.2 => 1.5, < 1.8 => 2.0, _ => 1.0 };
            speedButton!.Content = $"{player.PlaybackSpeed:0.0}x";
            if (player.Playing) { player.Pause(); player.Play(); }
        }, size: 12).Tip(Loc.T("Preview speed", "سرعة المعاينة"));

        var tools = Ui.Line(6,
            Ui.SvgButton(Icons.Scissors, Loc.T("Split", "تقسيم"), Split, size: 12.5).Tip(Loc.T("Split at the playhead (S)", "تقسيم عند الخط الأحمر (S)")),
            Ui.SvgButton(Icons.Speed, Loc.T("2x speed", "تسريع 2x"), ToggleSelectedSpeed, size: 12.5).Tip(Loc.T("Speed up the selected part", "تسريع الجزء المختار")),
            Ui.SvgButton(Icons.BlurDrop, Loc.T("Blur", "تمويه"), AddBlurAtPlayhead, size: 12.5).Tip(Loc.T("Hide a part of the picture from here", "إخفاء جزء من الصورة من هنا")),
            Ui.SvgButton(Icons.Trash, Loc.T("Delete", "حذف"), DeleteSelected, size: 12.5).Tip(Loc.T("Delete the selected part (Delete)", "حذف الجزء المختار (Delete)")));
        var toolsPill = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 5, 6, 5), BorderThickness = new Thickness(1),
            Background = p.AuroraPillBrush, BorderBrush = p.AuroraPillBorderBrush, VerticalAlignment = VerticalAlignment.Center,
            Child = Ui.Line(10, Caption(Loc.T("Edit", "تعديل")), tools)
        };
        var zoomers = Ui.Line(6,
            Ui.SvgButton(Icons.ZoomOut, null, () => line.ZoomBy(.7), size: 13).Tip(Loc.T("Zoom the timeline out", "تصغير الشريط الزمني")),
            Ui.SvgButton(Icons.ZoomIn, null, () => line.ZoomBy(1.4), size: 13).Tip(Loc.T("Zoom the timeline in (Ctrl + wheel)", "تكبير الشريط الزمني (Ctrl + العجلة)")));
        zoomers.VerticalAlignment = VerticalAlignment.Center;
        status.VerticalAlignment = VerticalAlignment.Center; status.TextTrimming = TextTrimming.CharacterEllipsis; status.Margin = new Thickness(12, 0, 12, 0);

        var transport = new Grid { Margin = new Thickness(4, 0, 4, 10) };
        transport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        transport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        transport.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        transport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        transport.Children.Add(Ui.Line(10, play, clock, speedButton).With(x => x.VerticalAlignment = VerticalAlignment.Center).At(0, 0));
        transport.Children.Add(toolsPill.With(t => t.Margin = new Thickness(8, 0, 0, 0)).At(0, 1));
        transport.Children.Add(status.At(0, 2));
        transport.Children.Add(zoomers.At(0, 3));

        var lineHolder = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = line };
        lineHolder.SizeChanged += (_, e) => lineHolder.Clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
        var bottomStack = new DockPanel();
        DockPanel.SetDock(transport, Dock.Top);
        bottomStack.Children.Add(transport);
        bottomStack.Children.Add(lineHolder);
        var bottom = Ui.GlassPanel(bottomStack, radius: 20, padding: new Thickness(12, 10, 12, 12), shadow: false);

        // ---- page ----
        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        middle.Children.Add(stageColumn.At(0, 0));
        middle.Children.Add(sidePanel.At(0, 2));

        var root = new Grid { Margin = new Thickness(12, 10, 12, 12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(topBar.At(0));
        root.Children.Add(middle.At(2));
        root.Children.Add(bottom.At(4));

        Content = WindowChromeHelper.WrapChrome(this, root, titleRight, null, true, Close, aurora: true);

        player.Frame += () =>
        {
            if (!ReferenceEquals(picture.Source, player.Bitmap)) picture.Source = player.Bitmap;
            line.MoveHead(player.Time, player.Playing); Overlay(); Clock();
            if (voRecording && !player.Playing && player.OutputTime >= player.TotalDuration - 0.05) StopVoiceover();
        };
        player.Failed += m => status.Text = Loc.T("Preview stopped: ", "توقفت المعاينة:") + m;
        line.Seek += t => player.Seek(t);
        line.Change += (change, key) => Do(change, key);
        line.AddZoom += AddZoom;
        line.EditCaption += i => { tab = 3; Build(); FocusCaption(i); };
        line.SelectionChanged += () => { UpdateView(); if (tab is 1 or 2 or 4 or 6) Build(); };
        line.DragEnded += () => { if (tab is 2 or 5 or 6) Build(); };
        save.Tick += (_, _) => { save.Stop(); Store(); };
        PreviewKeyDown += Keys_;
        Closing += (_, e) => { if (job == null) return; if (Ui.Ask(this, Loc.T("Captions are still being made. Close anyway?", "ما زال إنشاء الترجمة جاريًا. هل تريد الإغلاق على أي حال؟"))) job.Cancel(); else e.Cancel = true; };
        Closed += (_, _) => { job?.Cancel(); if (voRecording) StopVoiceover(addTrack: false); save.Stop(); Store(); player.Dispose(); };
        Loaded += (_, _) => { line.Show(Edit); Build(); UpdateView(); Summary(); LoadWave(); };
    }

    // ---- changes ---------------------------------------------------------------------------------------------

    private void Do(Action<EditState> change, string key = "", bool rebuild = false)
    {
        if (building) return; long now = Environment.TickCount64;
        if (key == "" || key != lastKey || now - lastEdit > 1500) { undo.Push(Edit.Clone()); redo.Clear(); }
        (lastKey, lastEdit) = (key, now);
        change(Edit); Changed(rebuild);
    }

    private void Step(Stack<EditState> from, Stack<EditState> to)
    {
        if (!from.TryPop(out var state)) return;
        to.Push(Edit.Clone()); project.Edit = state; lastKey = ""; Changed(true);
    }

    private void Changed(bool rebuild)
    {
        player.Apply(Edit); line.Show(Edit); UpdateView();
        if (topAspectChoices?.Tag is Action<(int, int)> paint) paint((Edit.AspectW, Edit.AspectH));
        if (rebuild) Build();
        save.Stop(); save.Start(); Clock(); Summary();
    }

    /// <summary>The line under the preview: what the export will be (shape, length, zooms, captions, cuts).</summary>
    private void Summary()
    {
        var parts = new List<string>
        {
            Loc.T($"MP4 {Edit.AspectW}:{Edit.AspectH}", $"فيديو MP4 بشكل \u2066{Edit.AspectW}:{Edit.AspectH}\u2069"),
            Loc.T($"{Ui.Time(OutputTimeline.Total(Edit, MainEdits))} long", $"المدة \u2066{Ui.Time(OutputTimeline.Total(Edit, MainEdits))}\u2069")
        };
        int cuts = Math.Max(0, Edit.Segments.Count - 1);
        if (cuts > 0) parts.Add(Loc.T($"{cuts} cut(s)", $"{cuts} قص"));
        if (Edit.Zooms.Count > 0) parts.Add(Loc.T($"{Edit.Zooms.Count} zoom(s)", $"{Edit.Zooms.Count} تكبير"));
        if (Edit.Captions.Count > 0) parts.Add(Loc.T("captions", "ترجمة"));
        if (Edit.Annotations.Count > 0) parts.Add(Loc.T($"{Edit.Annotations.Count} note(s)", $"{Edit.Annotations.Count} تعليق"));
        bool master = FollowCore.ScreenMaster.IsMaster(project.PathOf(project.ScreenFile));
        summary.Text = Loc.T("Export: ", "عند التصدير: ") + string.Join(" · ", parts) + (master ? Loc.T(" — from the lossless recording", " — من التسجيل بلا فقد") : "");
    }

    /// <summary>A small caption beside a group of controls, as on the first screen.</summary>
    private static TextBlock Caption(string text) => Ui.Text(text, 11.5, dim: true, bold: true).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 10, 0); });

    /// <summary>A round button (play), the same shape as the first screen's Record button.</summary>
    private static Style RoundStyle() => (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Setter Property="OverridesDefaultStyle" Value="True"/>
          <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
            <Grid>
              <Ellipse x:Name="bg" Fill="{TemplateBinding Background}" Stroke="{TemplateBinding BorderBrush}" StrokeThickness="1.5"/>
              <Ellipse x:Name="hover" Fill="#22FFFFFF" IsHitTestVisible="False" Visibility="Collapsed"/>
              <Ellipse x:Name="focus" Stroke="#93C5FD" StrokeThickness="2" Margin="-4" IsHitTestVisible="False" Visibility="Collapsed"/>
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="hover" Property="Visibility" Value="Visible"/></Trigger>
              <Trigger Property="IsPressed" Value="True"><Setter TargetName="bg" Property="Opacity" Value="0.88"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="focus" Property="Visibility" Value="Visible"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);

    private void Store()
    {
        try
        {
            project.Save();
            savedPillText.Text = Loc.T("Auto-saved", "محفوظ تلقائيًا");
        }
        catch (Exception e) { AppLog.Write("Saving project: " + e.Message); status.Text = Loc.T("Could not save: ", "تعذّر الحفظ: ") + e.Message; }
    }

    private void Clock()
    {
        clock.Text = $"{Ui.Time(player.OutputTime, true)} / {Ui.Time(OutputTimeline.Total(Edit, MainEdits), true)}";
        playIcon.Data = Geometry.Parse(player.Playing ? Icons.Pause : Icons.Play);
        undoButton.IsEnabled = undo.Count > 0;
        redoButton.IsEnabled = redo.Count > 0;
    }

    /// <summary>Cuts + freezes: the main part of the output timeline.</summary>
    private EditList MainEdits => new(Edit.Segments, Edit.Freezes);
    /// <summary>Length of the main part (intro/outro excluded), in seconds.</summary>
    private double MainDuration => MainEdits.Duration;
    /// <summary>Playhead position inside the main part, in output-main seconds.</summary>
    private double MainNow => Math.Clamp(player.OutputTime - OutputTimeline.IntroDuration(Edit), 0, MainDuration);

    private void Toggle()
    {
        if (voRecording) { StopVoiceover(); return; } // pausing mid-voiceover would lose sync
        if (player.Playing) player.Pause(); else player.Play();
        Clock();
    }
    private void Split() => Do(s => s.Segments = [.. new EditList(s.Segments).Split(player.Time).Segments], "", true);

    private void ToggleSelectedSpeed()
    {
        var i = line.Selected;
        if (i.Kind != TrackKind.Segment) { status.Text = Loc.T("Select a video segment on the timeline first.", "اختر مقطع فيديو من الشريط الزمني أولًا."); return; }
        double cur = Edit.Segments[i.Index].EffectiveSpeed;
        double next = Math.Abs(cur - 1.0) < 0.1 ? 2.0 : 1.0;
        Do(s => s.Segments = [.. new EditList(s.Segments).SetSpeed(i.Index, next).Segments], "", true);
    }

    private void AddBlurAtPlayhead()
    {
        double a = Math.Max(0, Math.Min(player.Time, project.Duration - 0.5));
        double b = Math.Min(project.Duration, a + 3.0);
        Do(s =>
        {
            s.Blurs.Add(new BlurRegion { Start = a, End = b, X = 0.35, Y = 0.35, W = 0.30, H = 0.14 });
            s.Blurs = [.. s.Blurs.OrderBy(x => x.Start)];
        }, "", true);
        int idx = Edit.Blurs.FindIndex(x => Math.Abs(x.Start - a) < 1e-4);
        if (idx >= 0) line.SelectItem(new TrackItem(TrackKind.Blur, idx));
        tab = 2; Build();
    }

    private void AddFreeze()
    {
        double at = Math.Clamp(player.Time, 0, Math.Max(0, project.Duration - 0.05));
        var item = new FreezeRegion { SourceTime = at, DurationSeconds = freezeSeconds };
        Do(x => { x.Freezes.Add(item); x.Freezes = [.. x.Freezes.OrderBy(f => f.SourceTime)]; }, "", true);
        int index = Edit.Freezes.IndexOf(item);
        if (index >= 0) line.SelectItem(new TrackItem(TrackKind.Freeze, index));
        status.Text = Loc.T($"Frame frozen for {freezeSeconds:0.#}s.", $"تم تجميد الإطار لمدة {freezeSeconds:0.#} ثانية.");
        Build();
    }

    private void DeleteSelected()
    {
        var i = line.Selected;
        switch (i.Kind)
        {
            case TrackKind.Segment:
                if (Edit.Segments.Count == 1) status.Text = Loc.T("Split first, then delete the part you do not want.", "قسّم أولًا، ثم احذف الجزء الذي لا تريده.");
                else { line.SelectItem(TrackItem.None); Do(s => s.Segments = [.. new EditList(s.Segments).RemoveAt(i.Index).Segments], "", true); }
                break;
            case TrackKind.Zoom: line.SelectItem(TrackItem.None); Do(s => s.Zooms.RemoveAt(i.Index), "", true); break;
            case TrackKind.Caption: line.SelectItem(TrackItem.None); Do(s => s.Captions.RemoveAt(i.Index), "", true); break;
            case TrackKind.Blur: line.SelectItem(TrackItem.None); Do(s => s.Blurs.RemoveAt(i.Index), "", true); break;
            case TrackKind.Annotation: line.SelectItem(TrackItem.None); DeleteAnnotation(i.Index); break;
            case TrackKind.Freeze: line.SelectItem(TrackItem.None); Do(s => { if (i.Index < s.Freezes.Count) s.Freezes.RemoveAt(i.Index); }, "", true); break;
            case TrackKind.AudioPoint: line.SelectItem(TrackItem.None); Do(s => { if (i.Index < s.AudioPoints.Count) s.AudioPoints.RemoveAt(i.Index); }, "", true); break;
            default: status.Text = Loc.T("Click a part of the timeline first.", "انقر أولًا على جزء من الشريط الزمني."); break;
        }
    }

    private void AddZoom(double t)
    {
        double a = Math.Max(0, Math.Min(t, project.Duration - .6)), b = Math.Min(project.Duration, a + 3);
        foreach (var z in Edit.Zooms.Where(z => z.Start > a)) b = Math.Min(b, z.Start);
        if (b - a < .4 || Edit.Zooms.Any(z => a >= z.Start && a < z.End)) { status.Text = Loc.T("There is already a zoom here.", "يوجد تكبير هنا بالفعل."); return; }
        tab = 1;
        Do(s => { s.Zooms.Add(new ZoomRegion { Start = a, End = b, Factor = zoomStrength }); s.Zooms = [.. s.Zooms.OrderBy(z => z.Start)]; });
        line.SelectItem(new TrackItem(TrackKind.Zoom, Edit.Zooms.FindIndex(z => z.Start == a))); Build();
    }

    private void Keys_(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (Keyboard.FocusedElement is TextBox && !(ctrl && e.Key == Key.S)) return;
        double frame = 1.0 / project.Fps; e.Handled = true;
        switch (e.Key)
        {
            case Key.Space: Toggle(); break;
            case Key.S when !ctrl: Split(); break;
            case Key.S: Store(); status.Text = Loc.T("Saved.", "تم الحفظ."); break;
            case Key.Delete or Key.Back: DeleteSelected(); break;
            case Key.Z when ctrl && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): Step(redo, undo); break;
            case Key.Z when ctrl: Step(undo, redo); break;
            case Key.Y when ctrl: Step(redo, undo); break;
            case Key.Left: player.Seek(player.Time - (Keyboard.Modifiers == ModifierKeys.Shift ? 1 : frame)); break;
            case Key.Right: player.Seek(player.Time + (Keyboard.Modifiers == ModifierKeys.Shift ? 1 : frame * 1.01)); break;
            case Key.Home: player.Seek(0); break;
            case Key.End: player.Seek(project.Duration); break;
            default: e.Handled = false; break;
        }
    }

    private void SaveThumbnail()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "PNG|*.png", FileName = $"{project.Name}-thumbnail.png", InitialDirectory = Settings.Now.Folder };
        if (d.ShowDialog(this) != true) return;
        try
        {
            Exporter.SaveSnapshot(project, Edit.Clone(), player.Time, d.FileName);
            status.Text = Loc.T("Thumbnail saved.", "تم حفظ الصورة المصغّرة.");
            Shell.Reveal(d.FileName);
        }
        catch (Exception e) { status.Text = e.Message; }
    }

    private void Export() { player.Pause(); Store(); new ExportDialog(this, project, Edit.Clone()).ShowDialog(); }

    private async void LoadWave()
    {
        string? file = project.MicFile ?? project.SystemFile; if (file == null || !File.Exists(project.PathOf(file))) return;
        try
        {
            (line.Peaks, levels) = await Task.Run(() =>
            {
                using var w = new WavTrack(project.PathOf(file)); const int block = 480; int n = (int)(w.Frames / block); var peak = new float[n]; var rms = new float[n]; var data = new float[block * 100 * w.Channels];
                for (int i = 0; i < n; i += 100)
                {
                    w.Read((long)i * block, data);
                    for (int b = 0; b < 100 && i + b < n; b++) { double sum = 0; float top = 0; for (int k = b * block * w.Channels; k < (b + 1) * block * w.Channels; k++) { float v = Math.Abs(data[k]); sum += v * v; top = Math.Max(top, v); } peak[i + b] = top; rms[i + b] = (float)Math.Sqrt(sum / (block * w.Channels)); }
                }
                return (peak, rms);
            });
            line.InvalidateVisual(); if (tab == 2) Build();
        }
        catch (Exception e) { AppLog.Write("Waveform: " + e.Message); }
    }

    // ---- picture & direct manipulation -----------------------------------------------------------------------

    private ZoomRegion? SelectedZoom => line.Selected is { Kind: TrackKind.Zoom } i && i.Index < Edit.Zooms.Count ? Edit.Zooms[i.Index] : null;
    private BlurRegion? SelectedBlur => line.Selected is { Kind: TrackKind.Blur } i && i.Index < Edit.Blurs.Count ? Edit.Blurs[i.Index] : null;
    private AnnotationItem? SelectedAnnotation => line.Selected is { Kind: TrackKind.Annotation } i && i.Index < Edit.Annotations.Count ? Edit.Annotations[i.Index] : null;
    private bool AnnotationActive(AnnotationItem a) { double t = MainNow; return t >= a.Start && t < a.End; }
    private bool Framing => SelectedZoom?.FocusX != null && !player.Playing;

    private void UpdateView() => Layout_();

    private void Layout_()
    {
        double w = stage.ActualWidth, h = stage.ActualHeight; if (w < 20 || h < 20) return;
        bool whole = wholeScreen || Framing;
        double aspect = whole ? project.Width / (double)project.Height : Edit.Aspect.Value;
        double pw = Math.Min(w, h * aspect), ph = pw / aspect;
        picture.Width = overlay.Width = pw; picture.Height = overlay.Height = ph;
        var dpi = VisualTreeHelper.GetDpi(this);
        player.SetView((int)(pw * dpi.DpiScaleX), (int)(ph * dpi.DpiScaleY), whole);
        Overlay();
    }

    private Rect WebcamOverlayRect()
    {
        double w = overlay.Width, h = overlay.Height;
        var box = Compositor.WebcamBox(new System.Drawing.Size((int)Math.Max(1, w), (int)Math.Max(1, h)), Edit.Webcam);
        return new Rect(box.X, box.Y, box.Width, box.Height);
    }

    private void Overlay()
    {
        bool whole = wholeScreen || Framing;
        overlay.Cursor = Framing ? Cursors.SizeAll : Cursors.Arrow;
        double w = overlay.Width, h = overlay.Height;
        overlay.Children.Clear();
        if (double.IsNaN(w) || w <= 0 || h <= 0) return;

        void Box(Rect r, Brush stroke, bool dashed)
        {
            var b = new Rectangle { Width = Math.Max(0, r.Width), Height = Math.Max(0, r.Height), Stroke = stroke, StrokeThickness = dashed ? 1.5 : 2.5, IsHitTestVisible = false, RadiusX = 4, RadiusY = 4 };
            if (dashed) b.StrokeDashArray = [5, 4];
            Canvas.SetLeft(b, r.X); Canvas.SetTop(b, r.Y);
            overlay.Children.Add(b);
        }

        if (whole)
        {
            double k = w / project.Width; var c = Framing ? FixedCrop() : player.Crop;
            var r = new Rect(c.X * k, c.Y * k, c.W * k, c.H * k);
            overlay.Children.Add(new System.Windows.Shapes.Path { Fill = Ui.Frozen(0, 0, 0, 120), IsHitTestVisible = false, Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(r)) });
            Box(r, Ui.Accent, false);
            return;
        }

        if (showSafe && Edit.AspectW < Edit.AspectH)
        {
            var s = FrameOverlay.SafeArea(new System.Drawing.RectangleF(0, 0, (float)w, (float)h));
            Box(new Rect(s.X, s.Y, s.Width, s.Height), Ui.Amber, true);
        }

        if (!player.Playing)
        {
            // Interactive Webcam handle box
            if (project.WebcamFile != null && Edit.Webcam.Visible)
            {
                var wr = WebcamOverlayRect();
                Box(wr, Ui.Frozen(59, 130, 246, 200), true);
                var handle = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Ui.Accent, BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5), IsHitTestVisible = false };
                Canvas.SetLeft(handle, wr.Right - 5); Canvas.SetTop(handle, wr.Bottom - 5);
                overlay.Children.Add(handle);
            }

            // Interactive Blur box
            if (SelectedBlur is { } bl)
            {
                var br = new Rect(bl.X * w, bl.Y * h, bl.W * w, bl.H * h);
                Box(br, Ui.Amber, false);
                var handle = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Ui.Amber, BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5), IsHitTestVisible = false };
                Canvas.SetLeft(handle, br.Right - 5); Canvas.SetTop(handle, br.Bottom - 5);
                overlay.Children.Add(handle);
            }

            // Selected annotation: outline plus drag handles (endpoints / corners / centre).
            if (SelectedAnnotation is { } ann && AnnotationActive(ann))
            {
                var gold = Theme.Current.GoldBrush;
                if (ann.Kind == AnnotationKind.Arrow)
                    overlay.Children.Add(new Line { X1 = ann.X * w, Y1 = ann.Y * h, X2 = ann.X2 * w, Y2 = ann.Y2 * h, Stroke = gold, StrokeThickness = 2, StrokeDashArray = [5, 4], IsHitTestVisible = false });
                else if (ann.Kind == AnnotationKind.StepBadge)
                {
                    double r = Math.Max(16, Math.Min(w, h) * ann.FontSize * 0.9);
                    var ring = new Ellipse { Width = r * 2, Height = r * 2, Stroke = gold, StrokeThickness = 2, StrokeDashArray = [5, 4], IsHitTestVisible = false };
                    Canvas.SetLeft(ring, ann.X * w - r); Canvas.SetTop(ring, ann.Y * h - r);
                    overlay.Children.Add(ring);
                }
                else
                    Box(new Rect(Math.Min(ann.X, ann.X2) * w, Math.Min(ann.Y, ann.Y2) * h,
                        Math.Abs(ann.X2 - ann.X) * w, Math.Abs(ann.Y2 - ann.Y) * h), gold, true);
                foreach (var (hx, hy) in AnnotationHandles(ann))
                {
                    var handle = new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(5.5), Background = gold, BorderBrush = Theme.Current.TextPrimaryBrush, BorderThickness = new Thickness(1.5), IsHitTestVisible = false };
                    Canvas.SetLeft(handle, hx * w - 5.5); Canvas.SetTop(handle, hy * h - 5.5);
                    overlay.Children.Add(handle);
                }
            }
        }
    }

    /// <summary>Drag handles of an annotation in relative 0..1 coordinates.</summary>
    private static (double X, double Y)[] AnnotationHandles(AnnotationItem a) => a.Kind switch
    {
        AnnotationKind.Arrow => [(a.X, a.Y), (a.X2, a.Y2)],
        AnnotationKind.StepBadge => [(a.X, a.Y)],
        _ => [(a.X, a.Y), (a.X2, a.Y), (a.X, a.Y2), (a.X2, a.Y2)]
    };

    /// <summary>True when a relative point is on the annotation body (for direct dragging).</summary>
    private bool AnnotationHit(AnnotationItem a, double rx, double ry)
    {
        double w = Math.Max(1, overlay.Width), h = Math.Max(1, overlay.Height);
        switch (a.Kind)
        {
            case AnnotationKind.Arrow:
            {
                double x1 = a.X * w, y1 = a.Y * h, x2 = a.X2 * w, y2 = a.Y2 * h, px = rx * w, py = ry * h;
                double dx = x2 - x1, dy = y2 - y1, len2 = dx * dx + dy * dy;
                double k = len2 <= 0 ? 0 : Math.Clamp(((px - x1) * dx + (py - y1) * dy) / len2, 0, 1);
                double ex = px - (x1 + dx * k), ey = py - (y1 + dy * k);
                return ex * ex + ey * ey <= 12 * 12;
            }
            case AnnotationKind.StepBadge:
            {
                double ex = (rx - a.X) * w, ey = (ry - a.Y) * h, r = Math.Max(22, Math.Min(w, h) * a.FontSize);
                return ex * ex + ey * ey <= r * r;
            }
            default:
                return rx >= Math.Min(a.X, a.X2) && rx <= Math.Max(a.X, a.X2) &&
                       ry >= Math.Min(a.Y, a.Y2) && ry <= Math.Max(a.Y, a.Y2);
        }
    }

    private RectD FixedCrop()
    {
        var z = SelectedZoom!; double cw = Math.Min(project.Width, project.Height * Edit.Aspect.Value) * Edit.FrameScale / z.Factor, ch = cw / Edit.Aspect.Value;
        return new RectD(Math.Clamp(z.FocusX!.Value - cw / 2, 0, project.Width - cw), Math.Clamp(z.FocusY!.Value - ch / 2, 0, project.Height - ch), cw, ch);
    }

    private void StageDown(object s, MouseButtonEventArgs e)
    {
        line.Focus();
        var pt = e.GetPosition(overlay);
        stageDragStart = pt;

        if (Framing) { stageDrag = StageDrag.ZoomFocus; overlay.CaptureMouse(); StageMove(s, e); return; }

        if (!player.Playing && !wholeScreen)
        {
            double ow = Math.Max(1, overlay.Width), oh = Math.Max(1, overlay.Height);
            double rx = pt.X / ow, ry = pt.Y / oh;
            // Handles of the selected annotation win over everything else.
            if (SelectedAnnotation is { } sel && AnnotationActive(sel))
            {
                var handles = AnnotationHandles(sel);
                for (int hi = 0; hi < handles.Length; hi++)
                    if (Math.Abs(pt.X - handles[hi].X * ow) < 14 && Math.Abs(pt.Y - handles[hi].Y * oh) < 14)
                    {
                        stageDrag = StageDrag.AnnotationHandle; dragAnnIndex = line.Selected.Index; dragAnnHandle = hi;
                        (dragAnnX, dragAnnY, dragAnnX2, dragAnnY2) = (sel.X, sel.Y, sel.X2, sel.Y2);
                        overlay.CaptureMouse(); return;
                    }
            }
            // Body of any annotation on screen: select it and drag it.
            for (int ai = Edit.Annotations.Count - 1; ai >= 0; ai--)
            {
                var a = Edit.Annotations[ai];
                if (!AnnotationActive(a) || !AnnotationHit(a, rx, ry)) continue;
                line.SelectItem(new TrackItem(TrackKind.Annotation, ai));
                stageDrag = StageDrag.AnnotationMove; dragAnnIndex = ai; dragAnnHandle = -1;
                (dragAnnX, dragAnnY, dragAnnX2, dragAnnY2) = (a.X, a.Y, a.X2, a.Y2);
                overlay.CaptureMouse(); return;
            }

            if (SelectedBlur is { } bl)
            {
                double w = overlay.Width, h = overlay.Height;
                var br = new Rect(bl.X * w, bl.Y * h, bl.W * w, bl.H * h);
                if (Math.Abs(pt.X - br.Right) < 14 && Math.Abs(pt.Y - br.Bottom) < 14)
                {
                    stageDrag = StageDrag.BlurResize; dragBlurIndex = line.Selected.Index;
                    (dragOrigX, dragOrigY, dragOrigW, dragOrigH) = (bl.X, bl.Y, bl.W, bl.H);
                    overlay.CaptureMouse(); return;
                }
                if (br.Contains(pt))
                {
                    stageDrag = StageDrag.BlurMove; dragBlurIndex = line.Selected.Index;
                    (dragOrigX, dragOrigY, dragOrigW, dragOrigH) = (bl.X, bl.Y, bl.W, bl.H);
                    overlay.CaptureMouse(); return;
                }
            }

            if (project.WebcamFile != null && Edit.Webcam.Visible)
            {
                var wr = WebcamOverlayRect();
                if (Math.Abs(pt.X - wr.Right) < 14 && Math.Abs(pt.Y - wr.Bottom) < 14)
                {
                    stageDrag = StageDrag.WebcamResize; dragOrigW = Edit.Webcam.Size;
                    overlay.CaptureMouse(); return;
                }
                if (wr.Contains(pt))
                {
                    stageDrag = StageDrag.WebcamMove; dragOrigX = Edit.Webcam.X; dragOrigY = Edit.Webcam.Y;
                    overlay.CaptureMouse(); return;
                }
            }
        }

        if (e.ClickCount == 1) Toggle();
    }

    private void StageMove(object s, MouseEventArgs e)
    {
        var p = e.GetPosition(overlay);
        if (stageDrag == StageDrag.None) return;

        if (stageDrag == StageDrag.ZoomFocus && Framing)
        {
            double k = project.Width / overlay.Width; int i = line.Selected.Index;
            Do(x => (x.Zooms[i].FocusX, x.Zooms[i].FocusY) = (Math.Clamp(p.X * k, 0, project.Width), Math.Clamp(p.Y * k, 0, project.Height)), "focus" + i);
            return;
        }

        double w = Math.Max(1, overlay.Width), h = Math.Max(1, overlay.Height);
        double dx = (p.X - stageDragStart.X) / w, dy = (p.Y - stageDragStart.Y) / h;

        if (stageDrag == StageDrag.AnnotationMove && dragAnnIndex >= 0 && dragAnnIndex < Edit.Annotations.Count)
        {
            int i = dragAnnIndex;
            // Keep the whole shape inside the picture; one undo step for the whole drag.
            double loX = Math.Min(dragAnnX, dragAnnX2), hiX = Math.Max(dragAnnX, dragAnnX2);
            double loY = Math.Min(dragAnnY, dragAnnY2), hiY = Math.Max(dragAnnY, dragAnnY2);
            double mx = Math.Clamp(dx, -loX, 1 - hiX), my = Math.Clamp(dy, -loY, 1 - hiY);
            Do(x => { if (i < x.Annotations.Count) { var a = x.Annotations[i]; a.X = dragAnnX + mx; a.Y = dragAnnY + my; a.X2 = dragAnnX2 + mx; a.Y2 = dragAnnY2 + my; } }, "annpos" + i);
            return;
        }
        if (stageDrag == StageDrag.AnnotationHandle && dragAnnIndex >= 0 && dragAnnIndex < Edit.Annotations.Count)
        {
            int i = dragAnnIndex, handle = dragAnnHandle;
            double nx = Math.Clamp(p.X / w, 0, 1), ny = Math.Clamp(p.Y / h, 0, 1);
            Do(x =>
            {
                if (i >= x.Annotations.Count) return;
                var a = x.Annotations[i];
                switch (a.Kind)
                {
                    case AnnotationKind.Arrow:
                        if (handle == 0) (a.X, a.Y) = (nx, ny); else (a.X2, a.Y2) = (nx, ny);
                        break;
                    case AnnotationKind.StepBadge:
                        (a.X, a.Y, a.X2, a.Y2) = (nx, ny, nx, ny);
                        break;
                    default:
                        if (handle is 0 or 2) a.X = nx; else a.X2 = nx;
                        if (handle is 0 or 1) a.Y = ny; else a.Y2 = ny;
                        break;
                }
            }, "annhandle" + i + handle);
            return;
        }

        if (stageDrag == StageDrag.WebcamMove)
        {
            Do(x => { x.Webcam.X = Math.Clamp(dragOrigX + dx, 0, 1); x.Webcam.Y = Math.Clamp(dragOrigY + dy, 0, 1); }, "wpos");
        }
        else if (stageDrag == StageDrag.WebcamResize)
        {
            Do(x => x.Webcam.Size = Math.Clamp(dragOrigW + Math.Max(dx, dy), 0.12, 0.60), "wsize");
        }
        else if (stageDrag == StageDrag.BlurMove && dragBlurIndex >= 0 && dragBlurIndex < Edit.Blurs.Count)
        {
            Do(x => { x.Blurs[dragBlurIndex].X = Math.Clamp(dragOrigX + dx, 0, 1 - dragOrigW); x.Blurs[dragBlurIndex].Y = Math.Clamp(dragOrigY + dy, 0, 1 - dragOrigH); }, "bpos" + dragBlurIndex);
        }
        else if (stageDrag == StageDrag.BlurResize && dragBlurIndex >= 0 && dragBlurIndex < Edit.Blurs.Count)
        {
            Do(x => { x.Blurs[dragBlurIndex].W = Math.Clamp(dragOrigW + dx, 0.05, 1 - x.Blurs[dragBlurIndex].X); x.Blurs[dragBlurIndex].H = Math.Clamp(dragOrigH + dy, 0.05, 1 - x.Blurs[dragBlurIndex].Y); }, "bsize" + dragBlurIndex);
        }
    }

    // ---- side panel ------------------------------------------------------------------------------------------

    private void Build()
    {
        building = true;
        var p = Theme.Current;
        foreach (var (idx, card, icon, lbl) in railTabs)
        {
            bool on = idx == tab;
            card.Background = on ? p.BrushOf(p.Accent, p.IsDark ? 0.24 : 0.14) : Brushes.Transparent;
            card.BorderBrush = on ? p.BrushOf(p.AccentLight, 0.65) : Brushes.Transparent;
            icon.Stroke = on ? (p.IsDark ? p.AccentLightBrush : p.AccentStrongBrush) : p.AuroraMutedBrush;
            lbl.Foreground = on ? p.AuroraTextBrush : p.AuroraMutedBrush;
            lbl.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        panel.Content = tab switch { 0 => FramePanel(), 1 => ZoomPanel(), 2 => CutPanel(), 3 => CaptionPanel(), 4 => LookPanel(), 6 => AnnotationPanel(), 7 => IntroOutroPanel(), _ => SoundPanel() };
        building = false;
    }

    private static TextBlock Note(string t) => Ui.Text(t, 12, dim: true);

    private UIElement FramePanel()
    {
        // 4.0.1: the shape is in the top bar and the preview switches under the preview.
        return Ui.Stack(14,
            Ui.Card(Loc.T("Camera", "حركة الإطار"),
                Ui.Row(Loc.T("Frame size", "حجم الإطار"), Ui.Slider(20, 100, Edit.FrameScale * 100, v => $"{v:0}%", v => Do(s => s.FrameScale = v / 100, "scale"), 110)),
                project.Events.Cursor.Count == 0 ? null : Ui.Row(Loc.T("Follow the mouse", "تتبع الفأرة"), Ui.Switch(Edit.Follow, v => Do(s => s.Follow = v))),
                project.Events.Cursor.Count == 0 ? null : Ui.Row(Loc.T("Frame calmness", "هدوء حركة الإطار"), Ui.Slider(CameraRig.MinPanSeconds, CameraRig.MaxPanSeconds, Edit.FramePanSeconds > 0 ? CameraRig.ClampPanSeconds(Edit.FramePanSeconds) : 0.22, v => $"{v:0.00}s", v => Do(s => s.FramePanSeconds = Math.Round(v, 2), "pan"), 110, 0.01)),
                project.Events.Cursor.Count == 0 ? null : Ui.Row(Loc.T("Smoothness", "نعومة الحركة"), Ui.Slider(0.5, 2.0, Math.Clamp(Edit.Smoothness, 0.5, 2.0), v => $"{v:0.0}", v => Do(s => s.Smoothness = v, "smooth"), 110)),
                project.Events.Cursor.Count == 0 ? null : Ui.Row(Loc.T("Room ahead", "المسافة أمام الفأرة"), Ui.Slider(5, 40, Edit.EdgeMargin * 100, v => $"{v:0}%", v => Do(s => s.EdgeMargin = v / 100, "margin"), 110, 5)),
                Ui.Row(Loc.T("Lock 1:1 pixels while panning", "تثبيت البكسل 1:1 أثناء التحريك"), Ui.Switch(Edit.CrispPan, v => Do(s => s.CrispPan = v)))));
    }

    private UIElement ZoomPanel()
    {
        var z = SelectedZoom; int i = line.Selected.Index;
        return Ui.Stack(14,
            z != null ? Ui.Card(Loc.T("Selected zoom", "التكبير المختار"),
                    Ui.Row(Loc.T("Strength", "القوة"), Ui.Slider(1.1, 4, z.Factor, v => $"×{v:0.0}", v => Do(s => s.Zooms[i].Factor = v, "factor" + i), 110)),
                    Ui.Choices([(Loc.T("Follows mouse", "يتبع الفأرة"), false), (Loc.T("Fixed place", "مكان ثابت"), true)], z.FocusX != null, v => { var c = player.Crop; Do(s => (s.Zooms[i].FocusX, s.Zooms[i].FocusY) = v ? ((double?)c.CenterX, (double?)c.CenterY) : (null, null), "", true); }),
                    z.FocusX != null ? Note(Loc.T("Drag on the picture to choose what is shown.", "اسحب على الصورة لاختيار الجزء الظاهر.")) : null,
                    Ui.SvgButton(Icons.Trash, Loc.T("Delete zoom", "حذف التكبير"), DeleteSelected))
                : Ui.Card(null, Note(Edit.Zooms.Count == 0 ? Loc.T("No zooms yet.", "لا يوجد تكبير بعد.") : Loc.T("Click a purple zoom on the timeline to edit it.", "انقر على تكبير بنفسجي في الشريط الزمني لتعديله."))),
            Ui.Card(Loc.T("Add Zoom", "إضافة تكبير"),
                Ui.SvgButton(Icons.ZoomIn, Loc.T("Zoom at playhead", "تكبير عند الخط الأحمر"), () => AddZoom(player.Time)),
                project.Events.Clicks.Count == 0 ? null : Ui.Stack(10,
                    Ui.Row(Loc.T("Auto strength", "قوة التكبير"), Ui.Slider(1.2, 3, zoomStrength, v => $"×{v:0.0}", v => zoomStrength = v, 110)),
                    Ui.Row(Loc.T("Duration", "المدة"), Ui.Slider(0.5, 6, zoomSeconds, RecordPage.Seconds, v => zoomSeconds = v, 110, 0.5)),
                    Ui.SvgButton(Icons.Sparkles, Loc.T($"Auto-zoom clicks ({project.Events.Clicks.Count})", $"تكبير عند كل النقرات ({project.Events.Clicks.Count})"), () => { line.SelectItem(TrackItem.None); Do(s => s.Zooms = AutoZoom.FromClicks(project.Events.Clicks, project.Duration, zoomStrength, zoomSeconds), "", true); }, primary: true)),
                Edit.Zooms.Count == 0 ? null : Ui.SvgButton(Icons.Trash, Loc.T("Remove all zooms", "حذف كل التكبيرات"), () => { line.SelectItem(TrackItem.None); Do(s => s.Zooms = [], "", true); })));
    }

    private UIElement CutPanel()
    {
        double now = new EditList(Edit.Segments).Duration; var found = Ui.Text("", 12.5, dim: true); var pauses = new List<(double Start, double End)>();
        var remove = Ui.SvgButton(Icons.Scissors, Loc.T("Remove pauses", "حذف فترات الصمت"), () => Do(s => { var l = new EditList(s.Segments); foreach (var (a, b) in pauses) l = l.RemoveRange(a, b); s.Segments = [.. l.Segments]; }, "", true), true);
        void Count()
        {
            pauses = Silence.Find(levels, 0.01, minPause);
            var l = new EditList(Edit.Segments); foreach (var (a, b) in pauses) l = l.RemoveRange(a, b);
            double total = now - l.Duration; remove.IsEnabled = total > 0.05;
            found.Text = levels.Length == 0 ? Loc.T("No sound track.", "لا يوجد صوت.")
                : total > 0.05 ? Loc.T($"Will save {Ui.Time(total, true)} of {Ui.Time(now, true)}", $"سيوفّر {Ui.Time(total, true)} من {Ui.Time(now, true)}")
                : Loc.T("No pauses of this length.", "لا توجد فترات صمت بهذا الطول.");
        }
        var length = Ui.Slider(0.3, 3, minPause, v => Loc.T($"{v:0.0} s", $"{v:0.0} ث"), v => { minPause = v; Count(); }, 110); Count();

        UIElement? speedCard = null;
        if (line.Selected.Kind == TrackKind.Segment && line.Selected.Index < Edit.Segments.Count)
        {
            int si = line.Selected.Index;
            double curSpeed = Edit.Segments[si].EffectiveSpeed;
            speedCard = Ui.Card(Loc.T("Selected Segment Speed", "سرعة المقطع المختار"),
                Ui.Choices([("0.5x", 0.5), ("1x", 1.0), ("1.5x", 1.5), ("2x", 2.0), ("3x", 3.0), ("4x", 4.0)],
                    curSpeed, sp => Do(s => s.Segments = [.. new EditList(s.Segments).SetSpeed(si, sp).Segments], "", true), 8));
        }

        UIElement? blurCard = SelectedBlur is { } bl
            ? Ui.Card(Loc.T("Selected Privacy Blur", "التمويه المختار"),
                Note(Loc.T("Drag or resize the amber rectangle directly on the preview.", "اسحب المستطيل الأصفر أو غيّر حجمه مباشرة على المعاينة.")),
                Ui.SvgButton(Icons.Trash, Loc.T("Delete blur", "حذف التمويه"), DeleteSelected))
            : null;

        var freezeList = Ui.Stack(6);
        for (int n = 0; n < Edit.Freezes.Count; n++)
        {
            int i = n; var f = Edit.Freezes[i];
            bool on = line.Selected == new TrackItem(TrackKind.Freeze, i);
            var row = new DockPanel();
            var trash = Ui.SvgButton(Icons.Trash, null, () =>
            {
                if (line.Selected == new TrackItem(TrackKind.Freeze, i)) line.SelectItem(TrackItem.None);
                Do(x => { if (i < x.Freezes.Count) x.Freezes.RemoveAt(i); }, "", true);
            }, size: 11.5).Tip(Loc.T("Delete freeze", "حذف التجميد"));
            DockPanel.SetDock(trash, Dock.Right);
            row.Children.Add(trash);
            row.Children.Add(Ui.Text($"❄ {Ui.Time(f.SourceTime, true)}  +{f.EffectiveDuration:0.#}s", 12.5));
            var card = new Border
            {
                Child = row, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 6, 6),
                Background = on ? Theme.Current.BrushOf(Theme.Current.WaveCyan, 0.25) : Theme.Current.BgInputBrush,
                BorderThickness = new Thickness(1),
                BorderBrush = on ? Theme.Current.WaveCyanBrush : Theme.Current.BorderSubtleBrush,
                Cursor = Cursors.Hand
            };
            card.MouseLeftButtonDown += (_, _) => { line.SelectItem(new TrackItem(TrackKind.Freeze, i)); player.Seek(f.SourceTime); Build(); };
            freezeList.Children.Add(card);
        }
        int freezeIndex = line.Selected is { Kind: TrackKind.Freeze } fs && fs.Index < Edit.Freezes.Count ? fs.Index : -1;
        var freezeCard = Ui.Card(Loc.T("Freeze frame", "تجميد الإطار"),
            Note(Loc.T("The picture holds still while the sound keeps going, like pausing on one frame to explain it.",
                       "تتوقف الصورة بينما يستمر الصوت، كأنك أوقفت الفيديو على إطار واحد لشرحه.")),
            Ui.Row(Loc.T("Hold for", "مدة التثبيت"),
                Ui.Slider(1, 15, freezeSeconds, v => Loc.T($"{v:0.#} s", $"{v:0.#} ث"), v => freezeSeconds = v, 110, 0.5)),
            Ui.SvgButton(Icons.Freeze, Loc.T("Freeze frame here", "تجميد الإطار هنا"), AddFreeze, primary: true),
            Edit.Freezes.Count == 0 ? null : freezeList,
            freezeIndex < 0 ? null : Ui.Row(Loc.T("Selected freeze", "التجميد المختار"),
                Ui.Slider(1, 15, Math.Clamp(Edit.Freezes[freezeIndex].DurationSeconds, 1, 15),
                    v => Loc.T($"{v:0.#} s", $"{v:0.#} ث"),
                    v => Do(x => { if (freezeIndex < x.Freezes.Count) x.Freezes[freezeIndex].DurationSeconds = v; }, "freeze" + freezeIndex), 110, 0.5)));

        return Ui.Stack(14,
            speedCard,
            blurCard,
            freezeCard,
            Ui.Card(Loc.T("Silence Removal", "حذف الصمت التلقائي"), Ui.Row(Loc.T("Pauses longer than", "أطول من"), length), found, remove),
            Ui.Card(Loc.T("Manual Cut & Blur", "القص والتمويه اليدوي"),
                Note(Loc.T("Press S to split, Delete to remove, or drag segment edges.", "اضغط S للتقسيم، وDelete للحذف، أو اسحب أطراف المقاطع.")),
                Ui.Line(8, Ui.SvgButton(Icons.Scissors, Loc.T("Split", "تقسيم"), Split), Ui.SvgButton(Icons.BlurDrop, Loc.T("Add Blur", "إضافة تمويه"), AddBlurAtPlayhead), Ui.SvgButton(Icons.Trash, Loc.T("Delete", "حذف"), DeleteSelected))),
            Ui.Card(Loc.T("Duration", "المدة"),
                Ui.Row(Loc.T("Original", "التسجيل الأصلي"), Ui.Text(Ui.Time(project.Duration, true))),
                Ui.Row(Loc.T("Output", "بعد التعديلات"), Ui.Text(Ui.Time(OutputTimeline.Total(Edit, MainEdits), true), bold: true)),
                Note(Loc.T("Output length includes the intro, freeze frames and the outro.",
                           "مدة الناتج تشمل المقدمة والإطارات المجمّدة والخاتمة.")),
                Edit.Segments.Count == 1 && now > project.Duration - .05 ? null : Ui.SvgButton(Icons.Restart, Loc.T("Restore all cuts", "استعادة كل ما قُصّ"), () => Do(s => s.Segments = [new Segment(0, project.Duration)], "", true))));
    }


    // ---- annotations -----------------------------------------------------------------------------------------

    private static string KindLabel(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Arrow => Loc.T("Arrow", "سهم"),
        AnnotationKind.Rectangle => Loc.T("Rectangle", "مستطيل"),
        AnnotationKind.Spotlight => Loc.T("Spotlight", "تسليط ضوء"),
        AnnotationKind.Callout => Loc.T("Callout", "فقاعة نص"),
        _ => Loc.T("Step badge", "شارة خطوة")
    };

    private void AddAnnotation(AnnotationKind kind)
    {
        double main = MainDuration, start = Math.Min(MainNow, Math.Max(0, main - 0.3));
        var item = new AnnotationItem
        {
            Kind = kind, Start = start, End = Math.Min(Math.Max(main, start + 0.5), start + 3),
            Color = "#FFD93B", Thickness = 6, FillOpacity = 0.25, CornerRadius = 12, FontSize = 0.045, Text = ""
        };
        switch (kind)
        {
            case AnnotationKind.Arrow: (item.X, item.Y, item.X2, item.Y2) = (0.30, 0.72, 0.56, 0.44); break;
            case AnnotationKind.Rectangle: (item.X, item.Y, item.X2, item.Y2) = (0.25, 0.25, 0.75, 0.65); break;
            case AnnotationKind.Spotlight: (item.X, item.Y, item.X2, item.Y2) = (0.30, 0.30, 0.70, 0.70); break;
            case AnnotationKind.Callout:
                (item.X, item.Y, item.X2, item.Y2) = (0.20, 0.64, 0.80, 0.90);
                item.Text = Loc.T("Write here", "اكتب هنا"); item.Fill = true;
                break;
            case AnnotationKind.StepBadge:
                (item.X, item.Y, item.X2, item.Y2) = (0.50, 0.50, 0.50, 0.50);
                item.StepNumber = Edit.Annotations.Count(a => a.Kind == AnnotationKind.StepBadge) + 1;
                break;
        }
        Do(x => { x.Annotations.Add(item); x.Annotations = [.. x.Annotations.OrderBy(a => a.Start)]; }, "", true);
        int index = Edit.Annotations.IndexOf(item);
        if (index >= 0) line.SelectItem(new TrackItem(TrackKind.Annotation, index));
        player.SeekOutput(OutputTimeline.IntroDuration(Edit) + start + 0.01);
        Build();
    }

    private void DeleteAnnotation(int index)
    {
        if (index < 0 || index >= Edit.Annotations.Count) return;
        if (line.Selected == new TrackItem(TrackKind.Annotation, index)) line.SelectItem(TrackItem.None);
        Do(x =>
        {
            if (index >= x.Annotations.Count) return;
            x.Annotations.RemoveAt(index);
            // Step badges stay 1..n with no gap after a deletion.
            var badges = x.Annotations.Where(a => a.Kind == AnnotationKind.StepBadge).ToList();
            TextNoteLogic.Renumber(badges, (badge, n) => badge.StepNumber = n);
        }, "", true);
    }

    private TextBox NumBox(double value, double min, double max, Action<double> commit)
    {
        var box = new TextBox
        {
            Text = value.ToString("0.0", CultureInfo.InvariantCulture), Width = 66,
            Padding = new Thickness(8, 5, 8, 5), FlowDirection = FlowDirection.LeftToRight,
            Background = Theme.Current.BgInputBrush, Foreground = Theme.Current.TextPrimaryBrush,
            BorderBrush = Theme.Current.BorderSubtleBrush
        };
        void Commit()
        {
            string text = box.Text.Trim().Replace(',', '.');
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                double clamped = Math.Clamp(v, min, max);
                if (Math.Abs(clamped - value) > 1e-9) commit(clamped); // focus loss alone is not an edit
            }
            else box.Text = value.ToString("0.0", CultureInfo.InvariantCulture);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); line.Focus(); } };
        return box;
    }

    private UIElement AnnotationPanel()
    {
        var p = Theme.Current;
        var add = new WrapPanel();
        void AddButton(string icon, AnnotationKind kind)
        {
            var b = Ui.SvgButton(icon, KindLabel(kind), () => AddAnnotation(kind), size: 12.5);
            b.Margin = new Thickness(0, 0, 8, 8); add.Children.Add(b);
        }
        AddButton(Icons.ArrowUpRight, AnnotationKind.Arrow);
        AddButton(Icons.Rect, AnnotationKind.Rectangle);
        AddButton(Icons.Eye, AnnotationKind.Spotlight);
        AddButton(Icons.TextT, AnnotationKind.Callout);
        AddButton(Icons.Pin, AnnotationKind.StepBadge);

        var list = Ui.Stack(6);
        for (int n = 0; n < Edit.Annotations.Count; n++)
        {
            int i = n; var a = Edit.Annotations[i];
            bool on = line.Selected == new TrackItem(TrackKind.Annotation, i);
            string detail = a.Kind == AnnotationKind.StepBadge ? $"#{a.StepNumber}"
                : !string.IsNullOrWhiteSpace(a.Text) ? a.Text! : "";
            var label = Ui.Text($"{KindLabel(a.Kind)}  {Ui.Time(a.Start, true)}–{Ui.Time(a.End, true)}" + (detail == "" ? "" : $"  {detail}"), 12.5);
            label.TextTrimming = TextTrimming.CharacterEllipsis; label.TextWrapping = TextWrapping.NoWrap;
            var row = new DockPanel();
            var trash = Ui.SvgButton(Icons.Trash, null, () => DeleteAnnotation(i), size: 11.5)
                .Tip(Loc.T("Delete annotation", "حذف التعليق"));
            DockPanel.SetDock(trash, Dock.Right);
            row.Children.Add(trash); row.Children.Add(label);
            var card = new Border
            {
                Child = row, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 6, 6),
                Background = on ? p.BrushOf(p.Accent, p.IsDark ? 0.22 : 0.12) : p.BgInputBrush,
                BorderThickness = new Thickness(1), BorderBrush = on ? p.BrushOf(p.Accent, 0.45) : p.BorderSubtleBrush,
                Cursor = Cursors.Hand
            };
            card.MouseLeftButtonDown += (_, _) =>
            {
                line.SelectItem(new TrackItem(TrackKind.Annotation, i));
                player.SeekOutput(OutputTimeline.IntroDuration(Edit) + a.Start + 0.01);
                if (tab == 6) Build();
            };
            list.Children.Add(card);
        }

        UIElement? editor = null;
        if (SelectedAnnotation is { } sel)
        {
            int i = line.Selected.Index;
            double main = Math.Max(MainDuration, sel.End);
            var swatches = new WrapPanel();
            foreach (string hex in new[] { "#FFD93B", "#F43F5E", "#38BDF8", "#34D399", "#A78BFA", "#FB923C", "#FFFFFF", "#111827" })
            {
                bool on = string.Equals(sel.Color, hex, StringComparison.OrdinalIgnoreCase);
                var sw = new Border
                {
                    Width = 30, Height = 24, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 6, 6),
                    Background = (Brush)new BrushConverter().ConvertFromString(hex)!,
                    BorderThickness = new Thickness(on ? 2.5 : 1),
                    BorderBrush = on ? p.AccentBrush : p.BorderHighlightBrush, Cursor = Cursors.Hand
                }.Tip(hex);
                string chosen = hex;
                sw.MouseLeftButtonUp += (_, _) => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].Color = chosen; }, "", true);
                swatches.Children.Add(sw);
            }
            var hexBox = new TextBox
            {
                Text = sel.Color ?? "", Width = 92, Padding = new Thickness(8, 5, 8, 5),
                FlowDirection = FlowDirection.LeftToRight, Background = p.BgInputBrush,
                Foreground = p.TextPrimaryBrush, BorderBrush = p.BorderSubtleBrush
            }.Tip(Loc.T("Colour as #RRGGBB", "اللون بصيغة #RRGGBB"));
            void CommitHex()
            {
                string text = hexBox.Text.Trim();
                if (!text.StartsWith('#')) text = "#" + text;
                if (string.Equals(text, sel.Color, StringComparison.OrdinalIgnoreCase)) return;
                try
                {
                    _ = (Brush)new BrushConverter().ConvertFromString(text)!;
                    Do(x => { if (i < x.Annotations.Count) x.Annotations[i].Color = text.ToUpperInvariant(); }, "", true);
                }
                catch { status.Text = Loc.T("Colour must look like #FFD93B.", "يجب أن يكون اللون مثل #FFD93B."); }
            }
            hexBox.LostKeyboardFocus += (_, _) => CommitHex();
            hexBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitHex(); line.Focus(); } };

            TextBox? textBox = null;
            if (sel.Kind == AnnotationKind.Callout)
            {
                textBox = new TextBox
                {
                    Text = sel.Text ?? "", TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 54,
                    Padding = new Thickness(8, 5, 8, 5), Background = p.BgInputBrush, Foreground = p.TextPrimaryBrush,
                    BorderBrush = p.BorderSubtleBrush,
                    FlowDirection = Compositor.IsRightToLeft(sel.Text ?? "") ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
                };
                textBox.TextChanged += (_, _) => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].Text = textBox.Text; }, "anntext" + i);
            }

            editor = Ui.Card(Loc.T("Selected annotation", "التعليق المختار"),
                Note(Loc.T("Drag it on the preview, or drag its handles to resize. Drag its bar on the timeline to retime it.",
                           "اسحبه على المعاينة، أو اسحب مقابضه لتغيير حجمه. واسحب شريطه في الشريط الزمني لتغيير توقيته.")),
                sel.Kind == AnnotationKind.StepBadge
                    ? Ui.Row(Loc.T("Step number", "رقم الخطوة"), Ui.Text($"#{sel.StepNumber}", 13.5, bold: true))
                    : null,
                textBox == null ? null : Ui.Row(Loc.T("Text", "النص"), textBox),
                Ui.Row(Loc.T("Start (s)", "البداية (ث)"), Ui.Line(8,
                    Ui.Slider(0, main, sel.Start, v => Ui.Time(v, true), v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].Start = Math.Min(v, x.Annotations[i].End - 0.2); }, "annstart" + i), 84, 0.1),
                    NumBox(sel.Start, 0, main, v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].Start = Math.Min(v, x.Annotations[i].End - 0.2); }, "", true)))),
                Ui.Row(Loc.T("End (s)", "النهاية (ث)"), Ui.Line(8,
                    Ui.Slider(0, main, sel.End, v => Ui.Time(v, true), v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].End = Math.Max(v, x.Annotations[i].Start + 0.2); }, "annend" + i), 84, 0.1),
                    NumBox(sel.End, 0, main, v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].End = Math.Max(v, x.Annotations[i].Start + 0.2); }, "", true)))),
                Ui.Stack(8, Ui.Row(Loc.T("Colour", "اللون"), hexBox), swatches),
                Ui.Row(Loc.T("Thickness", "السماكة"), Ui.Slider(1, 24, Math.Clamp(sel.Thickness, 1, 24), v => $"{v:0}", v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].Thickness = v; }, "annthick" + i), 110, 1)),
                sel.Kind is AnnotationKind.Callout or AnnotationKind.StepBadge
                    ? Ui.Row(Loc.T("Font size", "حجم الخط"), Ui.Slider(1, 12, Math.Clamp(sel.FontSize, 0.01, 0.12) * 100, v => $"{v:0.0}%", v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].FontSize = v / 100; }, "annfont" + i), 110, 0.5))
                    : null,
                sel.Kind is AnnotationKind.Rectangle or AnnotationKind.Spotlight or AnnotationKind.Callout
                    ? Ui.Row(Loc.T("Fill", "تعبئة"), Ui.Switch(sel.Fill, v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].Fill = v; }, "", true)))
                    : null,
                sel.Fill && sel.Kind is AnnotationKind.Rectangle or AnnotationKind.Spotlight or AnnotationKind.Callout
                    ? Ui.Row(Loc.T("Fill opacity", "شفافية التعبئة"), Ui.Slider(0, 100, Math.Clamp(sel.FillOpacity, 0, 1) * 100, v => $"{v:0}%", v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].FillOpacity = v / 100; }, "annfill" + i), 110))
                    : null,
                sel.Kind is AnnotationKind.Rectangle or AnnotationKind.Callout
                    ? Ui.Row(Loc.T("Corner radius", "استدارة الحواف"), Ui.Slider(0, 40, Math.Clamp(sel.CornerRadius, 0, 40), v => $"{v:0}px", v => Do(x => { if (i < x.Annotations.Count) x.Annotations[i].CornerRadius = v; }, "anncorner" + i), 110))
                    : null,
                Ui.SvgButton(Icons.Trash, Loc.T("Delete annotation", "حذف التعليق"), () => DeleteAnnotation(i)));
        }

        return Ui.Stack(14,
            Ui.Card(Loc.T("Add at playhead", "إضافة عند الخط الأحمر"), add,
                Note(Loc.T("New notes last 3 seconds. Times are in the finished video, after cuts.",
                           "تدوم الملاحظة الجديدة 3 ثوانٍ. والتوقيتات بحسب الفيديو النهائي بعد القص."))),
            Ui.Card(Loc.T("Annotations", "التعليقات"),
                Edit.Annotations.Count == 0 ? Note(Loc.T("No annotations yet.", "لا توجد تعليقات بعد.")) : list),
            editor);
    }

    private UIElement LookPanel()
    {
        var p = Theme.Current;
        var bgItems = new (CanvasBackground Bg, string Name, Brush Swatch)[]
        {
            (CanvasBackground.None, Loc.T("None", "بدون"), p.BgInputBrush),
            (CanvasBackground.VioletIndigo, Loc.T("Indigo", "نيلي"), new LinearGradientBrush(Color.FromRgb(49, 46, 129), Color.FromRgb(109, 40, 217), 45)),
            (CanvasBackground.OceanTeal, Loc.T("Ocean", "محيطي"), new LinearGradientBrush(Color.FromRgb(12, 74, 110), Color.FromRgb(13, 148, 136), 45)),
            (CanvasBackground.WarmSunset, Loc.T("Sunset", "غروب"), new LinearGradientBrush(Color.FromRgb(154, 52, 18), Color.FromRgb(190, 24, 93), 45)),
            (CanvasBackground.DarkCarbon, Loc.T("Carbon", "كربون"), new LinearGradientBrush(Color.FromRgb(24, 26, 32), Color.FromRgb(55, 65, 81), 45)),
            (CanvasBackground.BlurredScreen, Loc.T("Blur", "تمويه"), Ui.Frozen(71, 85, 105)),
            (CanvasBackground.PearlLight, Loc.T("Pearl", "لؤلؤي"), new LinearGradientBrush(Color.FromRgb(224, 231, 255), Color.FromRgb(241, 245, 249), 45))
        };

        var swatches = new WrapPanel();
        foreach (var (bg, name, brush) in bgItems)
        {
            bool on = Edit.Canvas.Background == bg;
            var sw = new Border
            {
                Width = 38, Height = 30, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 6, 6),
                Background = brush, BorderThickness = new Thickness(on ? 2.5 : 1),
                BorderBrush = on ? p.AccentBrush : p.BorderHighlightBrush, Cursor = Cursors.Hand
            }.Tip(name);
            sw.MouseLeftButtonUp += (_, _) => Do(s => s.Canvas.Background = bg, "", true);
            swatches.Children.Add(sw);
        }

        var canvasCard = Ui.Card(Loc.T("Studio Background", "خلفية الاستوديو"),
            swatches,
            Edit.Canvas.Background == CanvasBackground.None ? null : Ui.Stack(10,
                Ui.Row(Loc.T("Padding", "الهامش"), Ui.Slider(0, 20, Edit.Canvas.Padding * 100, v => $"{v:0}%", v => Do(s => s.Canvas.Padding = v / 100, "pad"), 110)),
                Ui.Row(Loc.T("Corner radius", "استدارة الحواف"), Ui.Slider(0, 36, Edit.Canvas.CornerRadius, v => $"{v:0}px", v => Do(s => s.Canvas.CornerRadius = v, "rad"), 110)),
                Ui.Row(Loc.T("Soft shadow", "الظل الناعم"), Ui.Slider(0, 100, Edit.Canvas.Shadow * 100, v => $"{v:0}%", v => Do(s => s.Canvas.Shadow = v / 100, "shd"), 110))));

        var cursorCard = project.SeparateCursor
            ? Ui.Card(Loc.T("Mouse and keyboard", "الفأرة ولوحة المفاتيح"),
                Ui.Row(Loc.T("Show cursor", "إظهار المؤشر"), Ui.Switch(Edit.ShowCursor, v => Do(s => s.ShowCursor = v))),
                Ui.Row(Loc.T("Smooth cursor", "تنعيم حركة المؤشر"), Ui.Switch(Edit.SmoothCursor, v => Do(s => s.SmoothCursor = v))),
                Ui.Row(Loc.T("Cursor size", "حجم المؤشر"), Ui.Slider(0.8, 4, Edit.CursorScale, v => $"×{v:0.0}", v => Do(s => s.CursorScale = v, "cursor"), 110)),
                Ui.Row(Loc.T("Cursor halo", "هالة حول المؤشر"), Ui.Switch(Edit.Halo, v => Do(s => s.Halo = v))),
                Ui.Row(Loc.T("Click ripple", "مؤثر النقر"), Ui.Switch(Edit.Ripple, v => Do(s => s.Ripple = v))),
                Ui.Row(Loc.T("Show shortcuts", "إظهار الاختصارات"), Ui.Switch(Edit.Keys, v => Do(s => s.Keys = v))),
                Ui.Row(Loc.T("3D Keycaps", "مفاتيح 3D بارزة"), Ui.Switch(Edit.TactileKeys, v => Do(s => s.TactileKeys = v))))
            : Ui.Card(null, Note(Loc.T("Imported video: cursor is part of the image.", "فيديو عادي: المؤشر جزء من الصورة نفسها.")));

        var camCard = project.WebcamFile == null ? null : Ui.Card(Loc.T("Webcam", "الكاميرا"),
            Ui.Row(Loc.T("Show", "إظهار"), Ui.Switch(Edit.Webcam.Visible, v => Do(s => s.Webcam.Visible = v))),
            Ui.Row(Loc.T("Shape", "الشكل"), Ui.Combo(RecordPage.Shapes, Edit.Webcam.Shape, v => Do(s => s.Webcam.Shape = v), 160)),
            Ui.Row(Loc.T("Size", "الحجم"), Ui.Slider(12, 60, Edit.Webcam.Size * 100, v => $"{v:0}%", v => Do(s => s.Webcam.Size = v / 100, "cam"), 110)),
            Ui.Row(Loc.T("Auto-shrink on zoom", "تصغير تلقائي أثناء التكبير"), Ui.Switch(Edit.Webcam.AutoShrinkOnZoom, v => Do(s => s.Webcam.AutoShrinkOnZoom = v))),
            Ui.Row(Loc.T("Mirror", "عكس الصورة"), Ui.Switch(Edit.Webcam.Mirror, v => Do(s => s.Webcam.Mirror = v))),
            Note(Loc.T("Tip: drag the webcam bubble directly on the preview.", "تلميح: اسحب دائرة الكاميرا مباشرة على المعاينة لتغيير مكانها.")));

        var wmCard = Ui.Card(Loc.T("Watermark / Logo", "الشعار / العلامة المائية"),
            Ui.Row(Loc.T("Show logo", "إظهار الشعار"), Ui.Switch(Edit.Watermark.Visible, v => Do(s => s.Watermark.Visible = v, "", true))),
            Ui.SvgButton(Icons.Image, Loc.T("Choose PNG logo…", "اختيار شعار PNG…"), () =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.webp" };
                if (d.ShowDialog(this) == true) Do(s => { s.Watermark.ImagePath = d.FileName; s.Watermark.Visible = true; }, "", true);
            }),
            !Edit.Watermark.Visible ? null : Ui.Stack(10,
                Ui.Row(Loc.T("Size", "الحجم"), Ui.Slider(4, 22, Edit.Watermark.Size * 100, v => $"{v:0}%", v => Do(s => s.Watermark.Size = v / 100, "wmsz"), 110)),
                Ui.Row(Loc.T("Opacity", "الشفافية"), Ui.Slider(10, 100, Edit.Watermark.Opacity * 100, v => $"{v:0}%", v => Do(s => s.Watermark.Opacity = v / 100, "wmop"), 110))));

        return Ui.Stack(14, canvasCard, cursorCard, camCard, wmCard);
    }

    private UIElement SoundPanel() => Ui.Stack(14,
        Ui.Card(Loc.T("Sound & Voice", "الصوت وتحسين النبرة"),
            project.MicFile == null && project.SystemFile == null ? Note(Loc.T("This recording has no sound.", "هذا التسجيل بلا صوت.")) : null,
            project.MicFile == null ? null : Ui.Row(project.SystemFile == null && !project.SeparateCursor ? Loc.T("Volume", "قوة الصوت") : Loc.T("Voice", "صوتك"), Ui.Slider(0, 200, Edit.MicVolume * 100, v => $"{v:0}%", v => Do(s => s.MicVolume = v / 100, "mic"), 110)),
            project.SystemFile == null ? null : Ui.Row(Loc.T("PC sound", "صوت الجهاز"), Ui.Slider(0, 200, Edit.SystemVolume * 100, v => $"{v:0}%", v => Do(s => s.SystemVolume = v / 100, "sys"), 110)),
            project.MicFile == null ? null : Ui.Row(Loc.T("Reduce noise", "تقليل الضوضاء"), Ui.Switch(Edit.CleanVoice, v => Do(s => s.CleanVoice = v))),
            project.MicFile == null ? null : Ui.Row(Loc.T("Voice preset", "طابع الصوت"), Ui.Combo([
                (Loc.T("Clean", "نظيف"), VoicePreset.Clean),
                (Loc.T("Podcast Warm", "بودكاست دافئ"), VoicePreset.PodcastWarm),
                (Loc.T("Crisp Tutorial", "شرح واضح"), VoicePreset.CrispTutorial),
                (Loc.T("Off", "إيقاف"), VoicePreset.Off)],
                Edit.VoicePreset, v => Do(s => s.VoicePreset = v), 160)),
            Ui.Row(Loc.T("Even loudness (-14 LUFS)", "توحيد مستوى الصوت (-14 LUFS)"), Ui.Switch(Edit.EvenLoudness, v => Do(s => s.EvenLoudness = v)))),
        Ui.Card(Loc.T("Background Music", "موسيقى خلفية"),
            Ui.Line(8,
                Ui.SvgButton(Icons.Music, string.IsNullOrEmpty(Edit.MusicFile) ? Loc.T("Add music…", "إضافة موسيقى…") : Loc.T("Change music…", "تغيير الموسيقى…"), PickMusic),
                string.IsNullOrEmpty(Edit.MusicFile) ? null : Ui.SvgButton(Icons.Trash, null, () => Do(s => s.MusicFile = null, "", true)).Tip(Loc.T("Remove music", "إزالة الموسيقى"))),
            string.IsNullOrEmpty(Edit.MusicFile) ? null : Ui.Stack(10,
                Ui.Row(Loc.T("Music volume", "صوت الموسيقى"), Ui.Slider(0, 100, Edit.MusicVolume * 100, v => $"{v:0}%", v => Do(s => s.MusicVolume = v / 100, "musv"), 110)),
                Ui.Row(Loc.T("Auto-duck during speech", "خفض تلقائي أثناء الكلام"), Ui.Switch(Edit.MusicDucking, v => Do(s => s.MusicDucking = v))))),
        VoiceoverCard(),
        FadesCard(),
        AudioPointsCard());


    // ---- voiceover, fades, volume points ---------------------------------------------------------------------

    private UIElement VoiceoverCard()
    {
        var list = Ui.Stack(10);
        for (int n = 0; n < Edit.Voiceovers.Count; n++)
        {
            int i = n; var v = Edit.Voiceovers[i];
            var head = new DockPanel();
            var trash = Ui.SvgButton(Icons.Trash, null, () =>
                Do(x => { if (i < x.Voiceovers.Count) x.Voiceovers.RemoveAt(i); }, "", true), size: 11.5)
                .Tip(Loc.T("Delete voiceover", "حذف التعليق الصوتي"));
            DockPanel.SetDock(trash, Dock.Right);
            head.Children.Add(trash);
            var title = Ui.Text($"‎{v.File}  ·  {Ui.Time(v.Start, true)}", 12.5, bold: true);
            title.Cursor = Cursors.Hand;
            title.MouseLeftButtonUp += (_, _) => player.SeekOutput(OutputTimeline.IntroDuration(Edit) + v.Start);
            head.Children.Add(title);
            list.Children.Add(Ui.Stack(6, head,
                Ui.Row(Loc.T("Volume", "قوة الصوت"), Ui.Slider(0, 200, Math.Clamp(v.Volume, 0, 2) * 100, x => $"{x:0}%",
                    x => Do(e => { if (i < e.Voiceovers.Count) e.Voiceovers[i].Volume = x / 100; }, "vovol" + i), 110)),
                Ui.Row(Loc.T("Lower original sound", "خفض الصوت الأصلي"),
                    Ui.Switch(v.DuckOriginal, x => Do(e => { if (i < e.Voiceovers.Count) e.Voiceovers[i].DuckOriginal = x; }))),
                Ui.Row(Loc.T("Mute original sound", "كتم الصوت الأصلي"),
                    Ui.Switch(v.MuteOriginal, x => Do(e => { if (i < e.Voiceovers.Count) e.Voiceovers[i].MuteOriginal = x; })))));
        }
        return Ui.Card(Loc.T("Voiceover", "التعليق الصوتي"),
            Note(Loc.T("Plays the video from the playhead while you speak into the microphone.",
                       "يشغّل الفيديو من موضع الخط الأحمر بينما تتكلم في الميكروفون.")),
            voRecording
                ? Ui.SvgButton(Icons.Stop, Loc.T("Stop voiceover", "إيقاف التعليق الصوتي"), () => StopVoiceover(), primary: true)
                : Ui.SvgButton(Icons.Mic, Loc.T("Record voiceover", "تسجيل تعليق صوتي"), StartVoiceover, primary: true),
            Edit.Voiceovers.Count == 0 ? null : list);
    }

    private void StartVoiceover()
    {
        if (voRecording) return;
        try
        {
            if (AudioDevice.Microphones().Count == 0)
            {
                status.Text = Loc.T("No microphone was found. Connect one and try again.",
                                    "لم يُعثر على ميكروفون. وصّل واحدًا وحاول مرة أخرى.");
                return;
            }
            int n = 1;
            while (File.Exists(System.IO.Path.Combine(project.Folder, $"voiceover-{n}.wav")) ||
                   Edit.Voiceovers.Any(v => v.File == $"voiceover-{n}.wav")) n++;
            voFile = $"voiceover-{n}.wav";
            voStartMain = Math.Min(MainNow, Math.Max(0, MainDuration - 0.1));
            voClock = new RecordingClock();
            voMic = new AudioInput(false, Settings.Now.MicrophoneId, voClock);
            if (voMic.Problem != null)
            {
                status.Text = Loc.T("The microphone could not be opened: ", "تعذّر فتح الميكروفون: ") + voMic.Problem;
                voMic.Dispose(); voMic = null; voClock = null;
                return;
            }
            voWav = new WavWriter(System.IO.Path.Combine(project.Folder, voFile), AudioInput.Rate, 1);
            voRecording = true;
            voThread = new Thread(DrainVoiceover) { IsBackground = true, Name = "FollowRecorder.Voiceover" };
            voThread.Start();
            player.SeekOutput(OutputTimeline.IntroDuration(Edit) + voStartMain);
            voClock.Start();
            player.Play();
            status.Text = Loc.T("Recording voiceover… press Stop when you finish.",
                                "جارٍ تسجيل التعليق الصوتي… اضغط إيقاف عند الانتهاء.");
            Build(); Clock();
        }
        catch (Exception e)
        {
            AppLog.Write("Voiceover start: " + e);
            voRecording = false;
            try { voMic?.Dispose(); } catch { }
            try { voWav?.Dispose(); } catch { }
            voMic = null; voWav = null; voClock = null;
            status.Text = Loc.T("Could not start the voiceover: ", "تعذّر بدء التعليق الصوتي: ") + e.Message;
        }
    }

    /// <summary>Same drain pattern as the recorder: timeline buffer into the WAV file, 0.25 s behind.</summary>
    private void DrainVoiceover()
    {
        const int block = 960; const double latency = 0.25;
        var buffer = new float[block]; long at = 0; double finish = -1; long drainAfter = 0;
        var mic = voMic; var clock = voClock; var wav = voWav;
        if (mic == null || clock == null || wav == null) return;
        while (true)
        {
            long goal;
            if (voRecording)
            {
                goal = (long)((clock.Seconds - latency) * AudioInput.Rate);
                if (at + block > goal) { Thread.Sleep(8); continue; }
            }
            else
            {
                if (finish < 0) { finish = clock.Seconds; drainAfter = Environment.TickCount64 + 300; } // let the last sounds arrive
                if (Environment.TickCount64 < drainAfter) { Thread.Sleep(10); continue; }
                goal = (long)(finish * AudioInput.Rate);
                if (at >= goal) return;
            }
            int count = (int)Math.Min(block, goal - at);
            var span = buffer.AsSpan(0, count); span.Clear();
            mic.Timeline.Read(span);
            wav.Write(span);
            at += count;
        }
    }

    private void StopVoiceover(bool addTrack = true)
    {
        if (!voRecording) return;
        voRecording = false;
        player.Pause();
        voThread?.Join(3000); voThread = null;
        try { voMic?.Dispose(); } catch { }
        try { voWav?.Dispose(); } catch { }
        voMic = null; voWav = null; voClock = null;
        string path = System.IO.Path.Combine(project.Folder, voFile);
        double seconds = 0;
        try { if (File.Exists(path)) seconds = Math.Max(0, new FileInfo(path).Length - 44) / (double)(AudioInput.Rate * 2); } catch { }
        if (addTrack && seconds >= 0.3)
        {
            string file = voFile; double start = voStartMain;
            Do(x => x.Voiceovers.Add(new VoiceoverTrack
            {
                File = file, Start = start, Volume = 1, DuckOriginal = true, MuteOriginal = false
            }), "", true);
            status.Text = Loc.T($"Voiceover added ({seconds:0.0} s).", $"أُضيف التعليق الصوتي ({seconds:0.0} ثانية).");
        }
        else
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            if (addTrack) status.Text = Loc.T("Voiceover was too short and was discarded.",
                                              "كان التعليق الصوتي قصيرًا جدًا فتم تجاهله.");
        }
        if (IsVisible) Build();
        Clock();
    }

    private UIElement FadesCard() => Ui.Card(Loc.T("Fades", "التلاشي التدريجي"),
        Ui.Row(Loc.T("Sound fade in", "ظهور الصوت تدريجيًا"), Ui.Slider(0, 5, Math.Clamp(Edit.AudioFadeInSeconds, 0, 5),
            v => Loc.T($"{v:0.0} s", $"{v:0.0} ث"), v => Do(s => s.AudioFadeInSeconds = v, "fadein"), 110, 0.1)),
        Ui.Row(Loc.T("Sound fade out", "اختفاء الصوت تدريجيًا"), Ui.Slider(0, 5, Math.Clamp(Edit.AudioFadeOutSeconds, 0, 5),
            v => Loc.T($"{v:0.0} s", $"{v:0.0} ث"), v => Do(s => s.AudioFadeOutSeconds = v, "fadeout"), 110, 0.1)),
        Ui.Row(Loc.T("Music fade in", "ظهور الموسيقى تدريجيًا"), Ui.Slider(0, 5, Math.Clamp(Edit.MusicFadeInSeconds, 0, 5),
            v => Loc.T($"{v:0.0} s", $"{v:0.0} ث"), v => Do(s => s.MusicFadeInSeconds = v, "mfadein"), 110, 0.1)),
        Ui.Row(Loc.T("Music fade out", "اختفاء الموسيقى تدريجيًا"), Ui.Slider(0, 5, Math.Clamp(Edit.MusicFadeOutSeconds, 0, 5),
            v => Loc.T($"{v:0.0} s", $"{v:0.0} ث"), v => Do(s => s.MusicFadeOutSeconds = v, "mfadeout"), 110, 0.1)));

    private UIElement AudioPointsCard()
    {
        var list = Ui.Stack(6);
        for (int n = 0; n < Edit.AudioPoints.Count; n++)
        {
            int i = n; var pt = Edit.AudioPoints[i];
            var row = new DockPanel();
            var trash = Ui.SvgButton(Icons.Trash, null, () =>
            {
                if (line.Selected == new TrackItem(TrackKind.AudioPoint, i)) line.SelectItem(TrackItem.None);
                Do(x => { if (i < x.AudioPoints.Count) x.AudioPoints.RemoveAt(i); }, "", true);
            }, size: 11.5).Tip(Loc.T("Delete volume point", "حذف نقطة الصوت"));
            DockPanel.SetDock(trash, Dock.Right);
            row.Children.Add(trash);
            var time = Ui.Text(Ui.Time(pt.Time, true), 12.5, dim: true);
            time.Width = 52; time.Cursor = Cursors.Hand; time.FlowDirection = FlowDirection.LeftToRight;
            time.MouseLeftButtonUp += (_, _) => player.SeekOutput(OutputTimeline.IntroDuration(Edit) + pt.Time);
            DockPanel.SetDock(time, Dock.Left);
            row.Children.Add(time);
            row.Children.Add(Ui.Slider(0, 200, Math.Clamp(pt.Volume, 0, 2) * 100, v => $"{v:0}%",
                v => Do(x => { if (i < x.AudioPoints.Count) x.AudioPoints[i].Volume = v / 100; }, "volpt" + i), 110));
            list.Children.Add(row);
        }
        return Ui.Card(Loc.T("Volume points", "نقاط مستوى الصوت"),
            Note(Loc.T("Raise or lower the sound from a moment on. Drag the dots on the timeline's volume lane.",
                       "ارفع الصوت أو اخفضه بدءًا من لحظة معينة. واسحب النقاط في مسار الصوت بالشريط الزمني.")),
            Ui.SvgButton(Icons.Plus, Loc.T("Add volume point here", "إضافة نقطة صوت هنا"), AddAudioPoint),
            Edit.AudioPoints.Count == 0 ? null : list);
    }

    private void AddAudioPoint()
    {
        double at = MainNow;
        int existing = Edit.AudioPoints.FindIndex(pt => Math.Abs(pt.Time - at) < 0.05);
        if (existing >= 0)
        {
            line.SelectItem(new TrackItem(TrackKind.AudioPoint, existing));
            status.Text = Loc.T("There is already a volume point here.", "توجد نقطة صوت هنا بالفعل.");
            return;
        }
        var item = new AudioPoint { Time = at, Volume = 1 };
        Do(x => { x.AudioPoints.Add(item); x.AudioPoints = [.. x.AudioPoints.OrderBy(pt => pt.Time)]; }, "", true);
        int index = Edit.AudioPoints.IndexOf(item);
        if (index >= 0) line.SelectItem(new TrackItem(TrackKind.AudioPoint, index));
        Build();
    }

    private async void PickMusic()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Audio|*.wav;*.mp3;*.m4a;*.aac;*.mp4" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            status.Text = Loc.T("Preparing music track…", "جارٍ تجهيز الموسيقى…");
            string dest = System.IO.Path.Combine(project.Folder, "music.wav");
            await Task.Run(() => MediaFile.ExtractAudio(d.FileName, dest));
            Do(s => s.MusicFile = "music.wav", "", true);
            status.Text = "";
        }
        catch (Exception e) { status.Text = e.Message; }
    }


    // ---- intro / outro ---------------------------------------------------------------------------------------

    private static (string Text, TransitionKind Value)[] TransitionChoices() =>
    [
        (Loc.T("None", "بدون"), TransitionKind.None),
        (Loc.T("Crossfade", "مزج تدريجي"), TransitionKind.Crossfade),
        (Loc.T("Fade to black", "تلاشٍ إلى الأسود"), TransitionKind.FadeToBlack)
    ];

    private IntroOutroItem? EndItem(bool intro) => intro ? Edit.Intro : Edit.Outro;
    private static bool HasEnd(IntroOutroItem? item) => item is { Enabled: true } && !string.IsNullOrEmpty(item.File);

    private void SetEnd(EditState state, bool intro, IntroOutroItem item)
    {
        if (intro) state.Intro = item; else state.Outro = item;
    }

    private UIElement IntroOutroPanel() => Ui.Stack(14,
        EndCard(true),
        EndCard(false),
        Ui.Card(Loc.T("Between cuts", "بين المقاطع"),
            Ui.Row(Loc.T("Transition", "الانتقال"), Ui.Combo(TransitionChoices(), Edit.CutTransition,
                v => Do(s => s.CutTransition = v, "", true), 170)),
            Edit.CutTransition == TransitionKind.None ? null :
                Ui.Row(Loc.T("Duration", "المدة"), Ui.Slider(0.2, 1.5, Math.Clamp(Edit.CutTransitionSeconds, 0.2, 1.5),
                    v => Loc.T($"{v:0.0} s", $"{v:0.0} ث"), v => Do(s => s.CutTransitionSeconds = v, "cuttrans"), 110, 0.1))),
        TemplateCard());

    private UIElement EndCard(bool intro)
    {
        var item = EndItem(intro);
        string? hidden = intro ? hiddenIntroFile : hiddenOutroFile;
        bool has = item != null && (!string.IsNullOrEmpty(item.File) || !string.IsNullOrEmpty(hidden));
        string title = intro ? Loc.T("Intro", "المقدمة") : Loc.T("Outro", "الخاتمة");
        return Ui.Card(title,
            has
                ? Note($"‎{System.IO.Path.GetFileName(string.IsNullOrEmpty(item!.File) ? hidden : item.File)}" +
                    (string.IsNullOrEmpty(item.File) ? Loc.T(" · hidden", " · مخفية") : "") + (item.IsVideo
                    ? Loc.T($" · video, {item.DurationSeconds:0.0} s", $" · فيديو، {item.DurationSeconds:0.0} ثانية")
                    : Loc.T(" · picture", " · صورة")))
                : Note(intro ? Loc.T("No intro yet. Pick a picture or a short video.",
                                     "لا توجد مقدمة بعد. اختر صورة أو فيديو قصيرًا.")
                             : Loc.T("No outro yet. Pick a picture or a short video.",
                                     "لا توجد خاتمة بعد. اختر صورة أو فيديو قصيرًا.")),
            Ui.Line(8,
                Ui.SvgButton(Icons.Image, has ? Loc.T("Change…", "تغيير…") : Loc.T("Choose picture or video…", "اختيار صورة أو فيديو…"),
                    () => ChooseEnd(intro), size: 12.5),
                has ? Ui.SvgButton(Icons.Trash, Loc.T("Clear", "إزالة"), () => ClearEnd(intro), size: 12.5) : null),
            !has ? null : Ui.Stack(10,
                Ui.Row(Loc.T("Show it", "إظهارها"), Ui.Switch(item!.Enabled, v =>
                {
                    if (v)
                    {
                        string? back = intro ? hiddenIntroFile : hiddenOutroFile;
                        back ??= new[] { ".png", ".jpg", ".jpeg", ".mp4" }
                            .Select(ext => (intro ? "intro" : "outro") + ext)
                            .FirstOrDefault(name => File.Exists(System.IO.Path.Combine(project.Folder, name)));
                        if (back == null) { Build(); return; }
                        Do(s =>
                        {
                            var copy = (intro ? s.Intro : s.Outro)?.Clone() ?? new IntroOutroItem();
                            copy.File = back; copy.IsVideo = back.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
                            SetEnd(s, intro, copy);
                        }, "", true);
                    }
                    else
                    {
                        if (intro) hiddenIntroFile = item.File; else hiddenOutroFile = item.File;
                        Do(s =>
                        {
                            var copy = (intro ? s.Intro : s.Outro)?.Clone() ?? new IntroOutroItem();
                            copy.File = ""; SetEnd(s, intro, copy);
                        }, "", true);
                    }
                })),
                item.IsVideo ? null : Ui.Row(Loc.T("Duration", "المدة"),
                    Ui.Slider(2, 5, Math.Clamp(item.DurationSeconds, 2, 5), v => Loc.T($"{v:0.0} s", $"{v:0.0} ث"),
                        v => Do(s =>
                        {
                            var copy = (intro ? s.Intro : s.Outro)?.Clone() ?? new IntroOutroItem();
                            copy.DurationSeconds = v; SetEnd(s, intro, copy);
                        }, (intro ? "introdur" : "outrodur")), 110, 0.1)),
                Ui.Row(Loc.T("Transition", "الانتقال"), Ui.Combo(TransitionChoices(), item.Transition, v => Do(s =>
                {
                    var copy = (intro ? s.Intro : s.Outro)?.Clone() ?? new IntroOutroItem();
                    copy.Transition = v; SetEnd(s, intro, copy);
                }, "", true), 170)),
                item.Transition == TransitionKind.None ? null : Ui.Row(Loc.T("Transition length", "مدة الانتقال"),
                    Ui.Slider(0.2, 1.5, Math.Clamp(item.TransitionSeconds, 0.2, 1.5), v => Loc.T($"{v:0.0} s", $"{v:0.0} ث"),
                        v => Do(s =>
                        {
                            var copy = (intro ? s.Intro : s.Outro)?.Clone() ?? new IntroOutroItem();
                            copy.TransitionSeconds = v; SetEnd(s, intro, copy);
                        }, (intro ? "introtrans" : "outrotrans")), 110, 0.1))));
    }

    private void ChooseEnd(bool intro)
    {
        var d = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.T("Pictures and video|*.png;*.jpg;*.jpeg;*.mp4", "صور وفيديو|*.png;*.jpg;*.jpeg;*.mp4")
        };
        if (d.ShowDialog(this) != true) return;
        try
        {
            string ext = System.IO.Path.GetExtension(d.FileName).ToLowerInvariant();
            string name = (intro ? "intro" : "outro") + ext;
            string dest = System.IO.Path.Combine(project.Folder, name);
            if (!string.Equals(System.IO.Path.GetFullPath(d.FileName), System.IO.Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                File.Copy(d.FileName, dest, true);
            // The project keeps its own copy, so it stays complete wherever it is moved.
            foreach (string other in new[] { ".png", ".jpg", ".jpeg", ".mp4" })
            {
                string stale = System.IO.Path.Combine(project.Folder, (intro ? "intro" : "outro") + other);
                if (other != ext && File.Exists(stale)) try { File.Delete(stale); } catch { }
            }
            bool isVideo = ext == ".mp4";
            var previous = EndItem(intro);
            double duration = isVideo ? SafeMediaDuration(dest) : Math.Clamp(previous?.DurationSeconds ?? 3, 2, 5);
            var item = new IntroOutroItem
            {
                File = name, IsVideo = isVideo, DurationSeconds = duration,
                Transition = previous?.Transition ?? TransitionKind.Crossfade,
                TransitionSeconds = previous is { TransitionSeconds: > 0 } ? Math.Clamp(previous.TransitionSeconds, 0.2, 1.5) : 0.5
            };
            if (intro) hiddenIntroFile = null; else hiddenOutroFile = null;
            Do(s => SetEnd(s, intro, item), "", true);
            player.SeekOutput(intro ? 0 : Math.Max(0, player.TotalDuration - OutputTimeline.OutroDuration(Edit)));
        }
        catch (Exception e)
        {
            AppLog.Write("Intro/outro choose: " + e);
            status.Text = Loc.T("Could not use that file: ", "تعذّر استخدام هذا الملف: ") + e.Message;
        }
    }

    private static double SafeMediaDuration(string path)
    {
        try { double d = MediaFile.Duration(path); return d > 0.1 ? d : 3; }
        catch { return 3; }
    }

    private void ClearEnd(bool intro)
    {
        if (intro) hiddenIntroFile = null; else hiddenOutroFile = null;
        var previous = EndItem(intro);
        var item = new IntroOutroItem
        {
            File = "", IsVideo = false, DurationSeconds = 3,
            Transition = previous?.Transition ?? TransitionKind.Crossfade,
            TransitionSeconds = previous?.TransitionSeconds ?? 0.5
        };
        Do(s => SetEnd(s, intro, item), "", true);
    }

    // Templates live with the app data (next to settings), one folder per template:
    // the media copies plus template.json with both ends' settings.
    private static string TemplateRoot => System.IO.Path.Combine(AppLog.Folder, "templates", "intro-outro");

    private sealed class IntroOutroTemplate
    {
        public IntroOutroItem? Intro { get; set; }
        public IntroOutroItem? Outro { get; set; }
    }

    private UIElement TemplateCard()
    {
        var list = Ui.Stack(6);
        try
        {
            if (Directory.Exists(TemplateRoot))
                foreach (string dir in Directory.GetDirectories(TemplateRoot).OrderBy(x => x))
                {
                    string name = System.IO.Path.GetFileName(dir);
                    var row = new DockPanel();
                    var trash = Ui.SvgButton(Icons.Trash, null, () =>
                    {
                        if (!Ui.Ask(this, Loc.T($"Delete template {name}?", $"حذف القالب {name}؟"))) return;
                        try { Directory.Delete(dir, true); } catch (Exception e) { status.Text = e.Message; }
                        Build();
                    }, size: 11.5).Tip(Loc.T("Delete template", "حذف القالب"));
                    DockPanel.SetDock(trash, Dock.Right);
                    var use = Ui.SvgButton(Icons.Check, Loc.T("Use", "استخدام"), () => UseTemplate(dir), size: 12);
                    DockPanel.SetDock(use, Dock.Right);
                    row.Children.Add(trash); row.Children.Add(use);
                    row.Children.Add(Ui.Text($"‎{name}", 12.5));
                    list.Children.Add(row);
                }
        }
        catch (Exception e) { AppLog.Write("Templates list: " + e.Message); }
        bool canSave = HasEnd(Edit.Intro) || HasEnd(Edit.Outro);
        return Ui.Card(Loc.T("Intro / outro templates", "قوالب المقدمة والخاتمة"),
            Note(Loc.T("Save this intro and outro once, then apply them to the next video in one click.",
                       "احفظ هذه المقدمة والخاتمة مرة واحدة، ثم طبّقهما على الفيديو التالي بنقرة واحدة.")),
            Ui.SvgButton(Icons.Copy, Loc.T("Save as template", "حفظ كقالب"), SaveTemplate, primary: canSave)
                .With(b => b.IsEnabled = canSave),
            list.Children.Count == 0 ? Note(Loc.T("No templates yet.", "لا توجد قوالب بعد.")) : list);
    }

    private void SaveTemplate()
    {
        try
        {
            Directory.CreateDirectory(TemplateRoot);
            int n = 1;
            while (Directory.Exists(System.IO.Path.Combine(TemplateRoot, $"template-{n}"))) n++;
            string dir = System.IO.Path.Combine(TemplateRoot, $"template-{n}");
            Directory.CreateDirectory(dir);
            IntroOutroItem? CopyEnd(IntroOutroItem? item)
            {
                if (!HasEnd(item)) return null;
                string source = project.PathOf(item!.File!);
                string name = System.IO.Path.GetFileName(item.File!);
                if (File.Exists(source)) File.Copy(source, System.IO.Path.Combine(dir, name), true);
                var copy = item.Clone(); copy.File = name;
                return copy;
            }
            var template = new IntroOutroTemplate { Intro = CopyEnd(Edit.Intro), Outro = CopyEnd(Edit.Outro) };
            File.WriteAllText(System.IO.Path.Combine(dir, "template.json"),
                JsonSerializer.Serialize(template, new JsonSerializerOptions { WriteIndented = true }));
            status.Text = Loc.T($"Saved as template-{n}.", $"تم الحفظ باسم template-{n}.");
            Build();
        }
        catch (Exception e)
        {
            AppLog.Write("Template save: " + e);
            status.Text = Loc.T("Could not save the template: ", "تعذّر حفظ القالب: ") + e.Message;
        }
    }

    private void UseTemplate(string dir)
    {
        try
        {
            var template = JsonSerializer.Deserialize<IntroOutroTemplate>(
                File.ReadAllText(System.IO.Path.Combine(dir, "template.json")));
            if (template == null) throw new InvalidDataException("template.json");
            IntroOutroItem ApplyEnd(IntroOutroItem? item, bool intro)
            {
                if (item == null || string.IsNullOrEmpty(item.File))
                    return new IntroOutroItem { File = "", DurationSeconds = 3, Transition = TransitionKind.Crossfade, TransitionSeconds = 0.5 };
                string ext = System.IO.Path.GetExtension(item.File).ToLowerInvariant();
                string name = (intro ? "intro" : "outro") + ext;
                string source = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(item.File));
                if (File.Exists(source)) File.Copy(source, System.IO.Path.Combine(project.Folder, name), true);
                var copy = item.Clone(); copy.File = name;
                return copy;
            }
            var introItem = ApplyEnd(template.Intro, true);
            var outroItem = ApplyEnd(template.Outro, false);
            Do(s => { s.Intro = introItem; s.Outro = outroItem; }, "", true);
            status.Text = Loc.T("Template applied.", "تم تطبيق القالب.");
            player.SeekOutput(0);
        }
        catch (Exception e)
        {
            AppLog.Write("Template use: " + e);
            status.Text = Loc.T("Could not apply the template: ", "تعذّر تطبيق القالب: ") + e.Message;
        }
    }

    private ListBox? captionList;
    private void FocusCaption(int i) { if (captionList == null || i >= captionList.Items.Count) return; captionList.ScrollIntoView(captionList.Items[i]); Dispatcher.InvokeAsync(() => { if (((ListBoxItem)captionList.Items[i]).Content is DockPanel d) d.Children.OfType<TextBox>().FirstOrDefault()?.Focus(); }, DispatcherPriority.Background); }

    private UIElement CaptionPanel()
    {
        var progress = new ProgressBar { Height = 6, Maximum = 1, Visibility = Visibility.Collapsed };
        var note = Note(""); var model = SpeechModels.Find(Settings.Now.CaptionModel); Button? make = null;
        string Label(SpeechModel m) => SpeechModels.Installed(m) ? Loc.T("Create captions", "إنشاء الترجمة") : Loc.T($"Download ({m.Megabytes} MB) and create", $"تنزيل ({m.Megabytes} ميجابايت) وإنشاء الترجمة");
        void Relabel() => ((TextBlock)((StackPanel)make!.Content).Children[1]).Text = job != null ? Loc.T("Stop", "إيقاف") : Label(model);
        make = Ui.Button("", Label(model), async () =>
        {
            if (job != null) { job.Cancel(); return; }
            if (Edit.Captions.Count > 0 && !Ui.Ask(this, Loc.T("Replace the current captions?", "هل تريد استبدال الترجمة الحالية؟"))) return;
            job = new CancellationTokenSource(); var token = job.Token; progress.Visibility = Visibility.Visible; Relabel(); string what = ""; var report = new Progress<double>(v => { progress.Value = v; note.Text = $"{what} {v * 100:0}%"; });
            try
            {
                if (!SpeechModels.Installed(model)) { what = Loc.T("Downloading…", "جارٍ التنزيل…"); await SpeechModels.Download(model, report, token); }
                what = Loc.T("Listening to the recording…", "جارٍ الاستماع إلى التسجيل…"); note.Text = what; progress.Value = 0; var found = await Transcriber.Run(project, SpeechModels.PathOf(model), Settings.Now.CaptionLanguage, Edit.AspectW < Edit.AspectH ? 28 : 46, report, token);
                job.Dispose(); job = null; if (found.Count == 0) { note.Text = Loc.T("No speech was found.", "لم يُعثر على كلام في التسجيل."); progress.Visibility = Visibility.Collapsed; Relabel(); return; } Do(s => { s.Captions = found; s.CaptionStyle.Visible = true; }, "", tab == 3);
            }
            catch (OperationCanceledException) { note.Text = Loc.T("Stopped.", "تم الإيقاف."); }
            catch (Exception e) { AppLog.Write("Captions: " + e); note.Text = e.Message; }
            finally { job?.Dispose(); job = null; progress.Visibility = Visibility.Collapsed; Relabel(); }
        }, true);
        var create = Ui.Card(Loc.T("Automatic captions", "ترجمة تلقائية"), Note(Loc.T("Runs locally on your PC.", "تعمل محليًا على جهازك دون إرسال الصوت لأي مكان.")),
            Ui.Row(Loc.T("Language", "اللغة"), Ui.Combo([("العربية", "ar"), ("English", "en"), (Loc.T("Detect", "تلقائي"), "auto")], Settings.Now.CaptionLanguage, v => { Settings.Now.CaptionLanguage = v; Settings.Now.Save(); }, 160)),
            Ui.Row(Loc.T("Accuracy", "الدقة"), Ui.Combo(SpeechModels.All.Select(m => (m.Name, m.File)), model.File, v => { model = SpeechModels.Find(v); Settings.Now.CaptionModel = v; Settings.Now.Save(); Relabel(); }, 160)), make, progress, note);
        make.IsEnabled = project.MicFile != null || project.SystemFile != null;

        captionList = new ListBox { MaxHeight = 280, BorderThickness = new Thickness(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(captionList, ScrollBarVisibility.Disabled);
        for (int n = 0; n < Edit.Captions.Count; n++)
        {
            int i = n; var c = Edit.Captions[i]; var time = Ui.Text(Ui.Time(c.Start), 12, dim: true); time.Width = 44; time.Cursor = Cursors.Hand; time.FlowDirection = FlowDirection.LeftToRight;
            time.MouseLeftButtonUp += (_, _) => { player.Seek(c.Start + .01); line.SelectItem(new TrackItem(TrackKind.Caption, i)); };
            var box = new TextBox { Text = c.Text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, Padding = new Thickness(8, 5, 8, 5), Background = Theme.Current.BgInputBrush, Foreground = Theme.Current.TextPrimaryBrush, BorderBrush = Theme.Current.BorderSubtleBrush, FlowDirection = Compositor.IsRightToLeft(c.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            box.GotKeyboardFocus += (_, _) => { if (!player.Playing) player.Seek(Edit.Captions[Math.Min(i, Edit.Captions.Count - 1)].Start + .01); };
            box.TextChanged += (_, _) => Do(s => { if (i < s.Captions.Count) s.Captions[i].Text = box.Text; }, "text" + i);
            var row = new DockPanel(); DockPanel.SetDock(time, Dock.Left); row.Children.Add(time); row.Children.Add(box);
            captionList.Items.Add(new ListBoxItem { Content = row, Padding = new Thickness(0, 2, 4, 2), Focusable = false });
        }

        var style = Edit.CaptionStyle; var actions = new WrapPanel(); void Add(Button b) { b.Margin = new Thickness(0, 0, 8, 8); actions.Children.Add(b); }
        Add(Ui.SvgButton(Icons.Plus, Loc.T("Add here", "إضافة هنا"), () => { double t = player.Time; int at = Edit.Captions.Count(c => c.Start <= t); Do(s => s.Captions.Insert(at, new Caption { Start = t, End = Math.Min(project.Duration, t + 2.5), Text = Loc.T("New caption", "نص جديد") }), "", true); FocusCaption(at); }, size: 12.5));
        Add(Ui.SvgButton(Icons.Folder, Loc.T("Open SRT", "فتح SRT"), OpenSrt, size: 12.5));
        if (Edit.Captions.Count > 0) { Add(Ui.SvgButton(Icons.Export, Loc.T("Save SRT", "حفظ SRT"), SaveSrt, size: 12.5)); Add(Ui.SvgButton(Icons.Trash, Loc.T("Delete all", "حذف الكل"), () => { line.SelectItem(TrackItem.None); Do(s => s.Captions = [], "", true); }, size: 12.5)); }

        return Ui.Stack(14, create, Ui.Card(Loc.T("Text", "النص"), Edit.Captions.Count == 0 ? Note(Loc.T("No captions yet.", "لا توجد ترجمة بعد.")) : captionList, actions),
            Edit.Captions.Count == 0 ? null : Ui.Card(Loc.T("Dynamic Reels Style", "مظهر الترجمة الديناميكية"),
                Ui.Row(Loc.T("Show on video", "إظهارها على الفيديو"), Ui.Switch(style.Visible, v => Do(s => s.CaptionStyle.Visible = v))),
                Ui.Row(Loc.T("Preset", "القالب"), Ui.Combo([
                    (Loc.T("Reels Pop", "ريلز ديناميكي"), CaptionPreset.ReelsPop),
                    (Loc.T("Glass Pill", "كبسولة زجاجية"), CaptionPreset.GlassPill),
                    (Loc.T("Neon Glow", "توهج حديث"), CaptionPreset.NeonGlow),
                    (Loc.T("Classic", "كلاسيكي"), CaptionPreset.Classic)],
                    style.Preset, v => Do(s => s.CaptionStyle.Preset = v), 160)),
                Ui.Row(Loc.T("Highlight spoken word", "تظليل الكلمة المنطوقة"), Ui.Switch(style.HighlightWord, v => Do(s => s.CaptionStyle.HighlightWord = v))),
                Ui.Row(Loc.T("Font", "الخط"), Ui.Combo([("IBM Plex Sans Arabic", "IBM Plex Sans Arabic"), ("Cairo", "Cairo"), ("Tajawal", "Tajawal"), ("Segoe UI", "Segoe UI")], style.Font, v => Do(s => s.CaptionStyle.Font = v), 160)),
                Ui.Row(Loc.T("Size", "الحجم"), Ui.Slider(3, 12, style.Size * 100, v => $"{v:0.0}%", v => Do(s => s.CaptionStyle.Size = v / 100, "csize"), 110)),
                Ui.Row(Loc.T("Height", "الموضع الرأسي"), Ui.Slider(5, 95, style.PlaceFor(Edit.AspectW, Edit.AspectH) * 100, v => $"{v:0}%", v => Do(s => s.CaptionStyle.Y = v / 100, "cy"), 110)),
                Ui.Row(Loc.T("Colour", "اللون"), Ui.Combo([(Loc.T("White", "أبيض"), "#FFFFFF"), (Loc.T("Yellow", "أصفر"), "#FFD93B"), (Loc.T("Cyan", "سماوي"), "#5CE1FF"), (Loc.T("Green", "أخضر"), "#7CF29A")], style.Color, v => Do(s => s.CaptionStyle.Color = v), 160)),
                Ui.Row(Loc.T("Dark box", "خلفية داكنة"), Ui.Switch(style.Box, v => Do(s => s.CaptionStyle.Box = v)))));
    }

    private void OpenSrt()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "SRT|*.srt" }; if (d.ShowDialog(this) != true) return;
        try { var cuts = new EditList(Edit.Segments); var read = Captions.FromSrt(File.ReadAllText(d.FileName)); if (read.Count == 0) { status.Text = Loc.T("No captions in this file.", "لا يحتوي هذا الملف على ترجمة."); return; } foreach (var c in read) (c.Start, c.End) = (cuts.ToSource(c.Start), cuts.ToSource(c.End)); Do(s => s.Captions = read, "", true); }
        catch (Exception e) { status.Text = e.Message; }
    }

    private void SaveSrt()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "SRT|*.srt", FileName = project.Name + ".srt" }; if (d.ShowDialog(this) != true) return;
        try { File.WriteAllText(d.FileName, Captions.ToSrt(Captions.ForOutput(Edit.Captions, new EditList(Edit.Segments, Edit.Freezes), OutputTimeline.IntroDuration(Edit))), new System.Text.UTF8Encoding(true)); status.Text = Loc.T("Saved.", "تم الحفظ."); } catch (Exception e) { status.Text = e.Message; }
    }
}
