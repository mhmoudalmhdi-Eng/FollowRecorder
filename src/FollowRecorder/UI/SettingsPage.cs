using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FollowRecorder.Engine;

namespace FollowRecorder.UI;

sealed class SettingsPage(MainWindow window)
{
    private static Settings S => Settings.Now;
    /// <summary>0 general, 1 shortcuts, 2 help.</summary>
    public static int Section { get; set; }

    public UIElement View()
    {
        var p = Theme.Current;
        var folder = Ui.Text(S.Folder, 13, dim: true); folder.FlowDirection = FlowDirection.LeftToRight; folder.MaxWidth = 300; folder.TextWrapping = TextWrapping.NoWrap; folder.TextTrimming = TextTrimming.CharacterEllipsis; folder.ToolTip = S.Folder;

        var freeSpace = Ui.Text("…", 13.5);
        UpdateFreeSpace(freeSpace);

        var general = Ui.Card(null,
            Ui.Row(Loc.T("Language", "اللغة"), Ui.Combo([("العربية", "ar"), ("English", "en")], S.Language, v => { S.Language = v; Loc.Arabic = v == "ar"; S.Save(); App.Reopen(2); })),
            Ui.Row(Loc.T("Colours", "المظهر والألوان"), Ui.Combo([(Loc.T("Dark", "داكن"), "Dark"), (Loc.T("Light", "فاتح"), "Light"), (Loc.T("Like Windows", "مثل ويندوز"), "System")], S.Theme, v => { S.Theme = v; S.Save(); App.Reopen(2); })),
            Ui.Row(Loc.T("Recordings folder", "مجلد التسجيلات"), Ui.Line(10, folder, Ui.SvgButton(Icons.Folder, Loc.T("Change…", "تغيير…"), ChooseFolder)), Loc.T("Everything is saved here without asking", "يُحفظ كل شيء هنا تلقائيًا")),
            Ui.Row(Loc.T("Free space", "المساحة الحرة"), freeSpace, Loc.T("Estimated recording time at the current settings", "تقدير مدة التسجيل بالإعدادات الحالية")),
            Ui.Row(Loc.T("Countdown", "العد التنازلي"), Ui.Combo([(Loc.T("None", "بدون"), 0), (Loc.T("3 seconds", "3 ثوانٍ"), 3), (Loc.T("5 seconds", "5 ثوانٍ"), 5), (Loc.T("10 seconds", "10 ثوانٍ"), 10)], S.Countdown, v => { S.Countdown = v; S.Save(); })),
            Ui.Row(Loc.T("Make the MP4 after recording", "إخراج MP4 بعد التسجيل"), Ui.Switch(S.AutoMp4, v => { S.AutoMp4 = v; S.Save(); }),
                Loc.T("A finished video next to the editable project, made in the background", "فيديو جاهز بجانب المشروع القابل للتعديل، يُصنع في الخلفية")),
            Ui.Row(Loc.T("Open the editor after recording", "فتح المحرر بعد التسجيل"), Ui.Switch(S.OpenEditor, v => { S.OpenEditor = v; S.Save(); })),
            Ui.Row(Loc.T("Hardware video encoding", "تسريع ترميز الفيديو"), Ui.Switch(S.AllowHardwareEncoder, v => { S.AllowHardwareEncoder = v; S.Save(); }),
                Loc.T("Allow GPU encoding. Turn off to troubleshoot with H.264 on the CPU.", "يسمح بالترميز على كرت الشاشة. عطّله لتجربة H.264 على المعالج عند حدوث مشكلة.")),
            Ui.Row(Loc.T("Auto-hide recording bar", "إخفاء شريط التسجيل تلقائيًا"), Ui.Switch(S.MiniBarAutoHide, v => { S.MiniBarAutoHide = v; S.Save(); }),
                Loc.T("Shrinks to a tiny timer pill while you work and opens on hover", "يتقلص لشارة وقت دقيقة أثناء العمل ويظهر تلقائيًا عند تقريب الفأرة")),
            Ui.Row(Loc.T("PC sound timing", "توقيت صوت الجهاز"), Ui.Slider(-300, 300, S.SystemOffsetMs, v => $"{v:0} ms", v => { S.SystemOffsetMs = (int)v; S.Save(); }, step: 10),
                Loc.T("Only if PC sound is early or late in your videos. Negative = earlier.", "استخدمه فقط إذا سبق صوت الجهاز الصورة أو تأخر عنها. السالب = أبكر.")));

        UIElement Shortcut(Command c, string svg, string name) => Ui.Row(name, new HotkeyBox(S.Hotkeys[c], h => SetHotkey(c, h))).With(r =>
        {
            var icon = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(9), Background = p.BgInputBrush, Child = Icons.Svg(svg, 15, p.TextPrimaryBrush), Margin = new Thickness(0, 0, 12, 0) };
            var label = (FrameworkElement)r.Children[0]; r.Children.Remove(label);
            r.Children.Insert(0, Ui.Line(0, icon, label).With(x => x.VerticalAlignment = VerticalAlignment.Center));
        });

        var keys = Ui.Stack(14,
            Ui.Card(Loc.T("Recording", "التسجيل"),
                Shortcut(Command.Record, Icons.RecordCircle, Loc.T("Start / stop recording", "بدء / إنهاء التسجيل")),
                Shortcut(Command.Pause, Icons.Pause, Loc.T("Pause / resume", "إيقاف مؤقت / استئناف")),
                Shortcut(Command.Screenshot, Icons.Camera, Loc.T("Screenshot", "لقطة شاشة")),
                Shortcut(Command.Bookmark, Icons.Bookmark, Loc.T("Timeline bookmark", "علامة مرجعية أثناء التسجيل"))),
            Ui.Card(Loc.T("Frame and zoom", "الإطار والتكبير"),
                Shortcut(Command.Zoom, Icons.ZoomIn, Loc.T("Zoom in / out", "تقريب / إبعاد")),
                Shortcut(Command.Frame, Icons.Eye, Loc.T("Show / hide the frame", "إظهار / إخفاء الإطار")),
                Shortcut(Command.Bigger, Icons.Plus, Loc.T("Larger frame", "تكبير الإطار")),
                Shortcut(Command.Smaller, Icons.Minimize, Loc.T("Smaller frame", "تصغير الإطار"))),
            Ui.Card(Loc.T("Tools", "أدوات"),
                Shortcut(Command.Draw, Icons.Pen, Loc.T("Draw on screen", "الرسم على الشاشة"))),
            Ui.Stack(8, Ui.SvgButton(Icons.Restart, Loc.T("Restore defaults", "استعادة الافتراضي"), () =>
            {
                foreach (var (c, k) in Settings.DefaultKeys) S.Hotkeys[c] = new Hotkey { Key = k };
                S.Save(); window.RegisterKeys(); window.Go(2);
            }).With(b => b.HorizontalAlignment = HorizontalAlignment.Left),
            Ui.Text(Loc.T("Click a shortcut, then press the new keys. Backspace removes it, Esc keeps it.", "انقر على الاختصار ثم اضغط المفاتيح الجديدة. Backspace يحذفه، وEsc يُبقيه كما هو."), 12.5, dim: true)));

        string readmePath = Path.Combine(AppContext.BaseDirectory, "README-ar.txt");
        string licensesPath = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
        var about = Ui.Card(Loc.T("Help", "مساعدة"),
            Ui.Row(Loc.T("Problem report", "الإبلاغ عن مشكلة"), Ui.SvgButton(Icons.Info, Loc.T("Save report…", "حفظ تقرير…"), Report), Loc.T("Program log and display details only. Nothing is sent anywhere.", "سجل البرنامج وبيانات الشاشة فقط. لا يُرسَل أي شيء.")),
            Ui.Row(Loc.T("Caption models", "نماذج الترجمة"), Ui.SvgButton(Icons.Folder, Loc.T("Open folder", "فتح المجلد"), () => { Directory.CreateDirectory(SpeechModels.Folder); Shell.Open(SpeechModels.Folder); }),
                Loc.T("Downloaded speech models; delete them to free space", "نماذج التعرف على الكلام التي نُزّلت؛ احذفها إذا احتجت إلى مساحة")),
            File.Exists(readmePath) ? Ui.Row(Loc.T("User guide", "دليل الاستخدام"), Ui.SvgButton(Icons.FileText, Loc.T("Open", "فتح"), () => Shell.Open(readmePath)),
                Loc.T("Shortcuts, recording tips and recovery instructions", "الاختصارات ونصائح التسجيل وتعليمات الاستعادة")) : null,
            File.Exists(licensesPath) ? Ui.Row(Loc.T("Open-source licenses", "تراخيص المكونات"), Ui.SvgButton(Icons.Info, Loc.T("View", "عرض"), () => Shell.Open(licensesPath))) : null,
            Ui.Text($"Follow Recorder {App.Version} · .NET {Environment.Version}", 12.5, dim: true));

        var sections = new[] { (Icons.Settings, Loc.T("General", "عام"), (UIElement)general), (Icons.Keyboard, Loc.T("Shortcuts", "الاختصارات"), keys), (Icons.Info, Loc.T("About and help", "حول البرنامج"), about) };
        int now = Math.Clamp(Section, 0, sections.Length - 1);
        var list = new StackPanel { Width = 200, Margin = new Thickness(20, 66, 0, 20) };
        for (int i = 0; i < sections.Length; i++)
        {
            int index = i; var (svg, name, _) = sections[i];
            bool active = index == now;
            var item = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 4),
                Cursor = Cursors.Hand, Focusable = true,
                BorderThickness = new Thickness(1),
                BorderBrush = active ? p.BrushOf(p.Accent, 0.4) : Brushes.Transparent,
                Background = active ? p.BrushOf(p.Accent, p.IsDark ? 0.18 : 0.10) : Brushes.Transparent,
                Child = Ui.Line(10, Icons.Svg(svg, 15, active ? p.AccentBrush : p.TextSecondaryBrush), Ui.Text(name, 14, dim: !active, bold: active))
            };
            System.Windows.Automation.AutomationProperties.SetName(item, name);
            void Open() { Section = index; window.Go(2); }
            item.MouseLeftButtonUp += (_, _) => Open(); item.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) Open(); };
            list.Children.Add(item);
        }
        var content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = Ui.Stack(16, Ui.Text(sections[now].Item2, 22, bold: true), sections[now].Item3).With(x => { x.Margin = new Thickness(24, 20, 24, 24); x.MaxWidth = 760; x.HorizontalAlignment = HorizontalAlignment.Left; })
        };
        var page = new DockPanel(); DockPanel.SetDock(list, Dock.Left); page.Children.Add(list); page.Children.Add(content); return page;
    }

    public static string FormatFreeSpace(long free, double hours, bool shortForm = false)
    {
        string amount = free >= 1_000_000_000
            ? Loc.T($"{free / 1e9:0} GB", $"{free / 1e9:0} جيجابايت")
            : Loc.T($"{free / 1e6:0} MB", $"{free / 1e6:0} ميجابايت");
        if (shortForm)
            return hours < 1
                ? Loc.T($"{amount} free (~{hours * 60:0} min)", $"متاح {amount} (نحو {hours * 60:0} دقيقة)")
                : Loc.T($"{amount} free (~{hours:0} hrs)", $"متاح {amount} (نحو {hours:0} ساعة)");
        return hours < 1
            ? Loc.T($"{amount} (~{hours * 60:0} min)", $"{amount} (نحو {hours * 60:0} دقيقة)")
            : Loc.T($"{amount} (~{hours:0} hrs)", $"{amount} (نحو {hours:0} ساعة)");
    }

    /// <summary>Free space on the recordings drive, and how long it records for at the current settings.</summary>
    public static void UpdateFreeSpace(TextBlock target, bool shortForm = false)
    {
        string folder = S.Folder;
        var current = S.Current;
        int fps = current.Fps;
        var codec = S.AllowHardwareEncoder || current.Codec == VideoCodec.Hevc444 ? current.Codec : VideoCodec.H264;
        int quality = current.Quality;
        System.Drawing.Size size;
        try
        {
            var m = Session.CaptureMonitor;
            size = current.Mode == RecordMode.Project ? (Session.RegionOn(m) is { } r ? new System.Drawing.Size(r.W, r.H) : m.Size) : Session.OutputOn(m);
        }
        catch { size = new System.Drawing.Size(1920, 1080); }
        _ = Task.Run(() =>
        {
            string text;
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(folder))!;
                long free = new DriveInfo(root).AvailableFreeSpace;
                double rate = VideoFileWriter.Bitrate(size.Width, size.Height, fps, codec, quality) / 8.0; // Peak-VBR mean; actual varies under the peak cap
                // 4.0: a project keeps the lossless master and its sound tracks; the MP4 made from it is counted above.
                if (current.Mode == RecordMode.Project) rate += FollowCore.ScreenMaster.PlanningBytesPerSecond(size.Width, size.Height) + 48_000 * 4 * 3;
                double hours = free / Math.Max(1, rate) / 3600;
                text = FormatFreeSpace(free, hours, shortForm);
            }
            catch { text = Loc.T("Unavailable", "غير متاحة"); }
            target.Dispatcher.InvokeAsync(() => target.Text = text);
        });
    }

    private void ChooseFolder()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Directory.Exists(S.Folder) ? S.Folder : "" };
        if (d.ShowDialog(window) == true) { S.Folder = d.FolderName; S.Save(); window.Go(2); }
    }

    private void SetHotkey(Command command, Hotkey h)
    {
        foreach (var other in S.Hotkeys.Where(o => o.Key != command && h.IsSet && o.Value.Key == h.Key && o.Value.Modifiers == h.Modifiers).Select(o => o.Key).ToList()) S.Hotkeys[other] = new Hotkey { Key = Key.None };
        S.Hotkeys[command] = h; S.Save(); window.RegisterKeys(); window.Go(2);
    }

    private void Report()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "ZIP|*.zip", FileName = $"FollowRecorder-report-{DateTime.Now:yyyyMMdd-HHmm}.zip" };
        if (d.ShowDialog(window) != true) return;
        try { File.Delete(d.FileName); AppLog.CreateProblemReport(d.FileName); Shell.Reveal(d.FileName); } catch (Exception e) { window.Notice(e.Message, Ui.Red); }
    }
}

/// <summary>Click, then press the new combination. Backspace removes the shortcut, Esc keeps the old one.</summary>
sealed class HotkeyBox : Button
{
    public static bool Listening { get; private set; }
    private readonly Hotkey current; private readonly Action<Hotkey> changed;

    public HotkeyBox(Hotkey hotkey, Action<Hotkey> changed)
    {
        (current, this.changed) = (hotkey, changed);
        Content = hotkey.ToString(); MinWidth = 170; Padding = new Thickness(12, 6, 12, 6);
        FlowDirection = FlowDirection.LeftToRight;
        Background = Theme.Current.BgInputBrush; Foreground = Theme.Current.TextPrimaryBrush;
        BorderBrush = Theme.Current.BorderSubtleBrush; BorderThickness = new Thickness(1);
        Click += (_, _) => { Listening = true; Content = Loc.T("Press new shortcut…", "اضغط الاختصار الجديد…"); };
        LostKeyboardFocus += (_, _) => { Listening = false; Content = current.ToString(); };
        Unloaded += (_, _) => Listening = false;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!Listening) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true; var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (key == Key.Escape) { Listening = false; Content = current.ToString(); return; }
        if (key == Key.Back) { Listening = false; changed(new Hotkey { Key = Key.None }); return; }
        var mods = Keyboard.Modifiers; bool functionKey = key is >= Key.F1 and <= Key.F24 or Key.Pause or Key.PrintScreen;
        if ((mods & ~ModifierKeys.Shift) == 0 && !functionKey) return;
        Listening = false; changed(new Hotkey { Key = key, Modifiers = mods });
    }
}
