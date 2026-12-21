using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FollowCore;
using FollowRecorder.Engine;

namespace FollowRecorder.UI;

/// <summary>"What do you want to record?": one program (everything else is hidden), a whole
/// screen (the frame follows the mouse), or a fixed custom region of a screen.</summary>
sealed class SourcePicker : Window
{
    private const double TileW = 236, PictureH = 134;
    private static Settings S => Settings.Now;
    /// <summary>0 = a program, 1 = whole screen / mouse-follow, 2 = custom region.</summary>
    private int mode; private OpenWindow? chosenWindow; private string? chosenMonitor; private bool onlyWindow;
    private CustomRegion? pendingRegion;
    private bool apps => mode == 0;
    private readonly ContentControl body = new(); private Button ok = null!; private bool ok_;
    private List<OpenWindow> open = [];

    private SourcePicker(Window owner)
    {
        Owner = owner; Title = Loc.T("What do you want to record?", "ماذا تريد أن تسجّل؟"); Ui.Prepare(this); ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Width = 840; Height = 660; MinWidth = 560; MinHeight = 440;
        var p = Theme.Current;

        mode = S.UseCustomRegion && S.LastRegion != null ? 2 : !string.IsNullOrEmpty(S.AppExe) ? 0 : 1;
        onlyWindow = S.AppOnlyWindow; pendingRegion = S.LastRegion?.Clone();
        chosenMonitor = S.Monitor ?? System.Windows.Forms.Screen.PrimaryScreen!.DeviceName;
        open = WindowList.Open();
        chosenWindow = open.FirstOrDefault(w => w.Handle == Session.ChosenWindow) ?? open.FirstOrDefault(w => w.Exe.Equals(S.AppExe, StringComparison.OrdinalIgnoreCase) && !w.Minimized);

        var tabs = Ui.Choices([(Loc.T("A program", "برنامج"), 0), (Loc.T("Whole screen · follow mouse", "الشاشة كاملة · تتبع الماوس"), 1),
            (Loc.T("Custom region", "منطقة مخصصة من الشاشة"), 2)], mode, v => { mode = v; Fill(); }, 22);
        tabs.HorizontalAlignment = HorizontalAlignment.Left;
        var head = Ui.Stack(6, Ui.Text(Title, 20, bold: true),
            Ui.Text(Loc.T("When you record a program, only its windows, dialogs and menus are shown. Any other window on top of it is hidden in the video.",
                "عند تسجيل برنامج يظهر في الفيديو هو فقط: نوافذه ونوافذ الحوار والقوائم. وأي نافذة أخرى فوقه تُخفى في الفيديو."), 12.5, dim: true),
            tabs.With(t => t.Margin = new Thickness(0, 10, 0, 0)));
        head.Margin = new Thickness(24, 18, 24, 12);

        ok = Ui.Button(null, Loc.T("Choose", "اختيار"), Accept, true);
        var buttons = Ui.Line(8, ok, Ui.Button(null, Loc.T("Cancel", "إلغاء"), Close)); buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var foot = new Border { Child = buttons, Padding = new Thickness(24, 12, 24, 14), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = p.BorderSubtleBrush, Background = p.BgSurfaceBrush };

        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(head); root.Children.Add(foot); root.Children.Add(body);
        Content = WindowChromeHelper.WrapChrome(this, root, Ui.Text(Title, 13, bold: true), null, false, Close);
        Fill();
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); if (e.Key == System.Windows.Input.Key.Enter && ok.IsEnabled) Accept(); };
    }

    public static bool Choose(Window owner) { var p = new SourcePicker(owner); p.ShowDialog(); return p.ok_; }

    private void Accept()
    {
        if (apps)
        {
            if (chosenWindow == null) return;
            S.AppExe = chosenWindow.Exe; S.AppName = chosenWindow.AppName; S.AppOnlyWindow = onlyWindow; Session.ChosenWindow = chosenWindow.Handle;
            S.UseCustomRegion = false;
        }
        else if (mode == 2)
        {
            if (pendingRegion == null) return;
            // The program choice is kept, not cleared: switching back to follow restores it.
            S.Monitor = chosenMonitor;
            S.LastRegion = pendingRegion.Clone(); S.UseCustomRegion = true;
        }
        else { S.AppExe = null; S.AppName = null; S.Monitor = chosenMonitor; S.UseCustomRegion = false; }
        S.Save(); ok_ = true; Close();
    }

    private System.Drawing.Rectangle ChosenMonitorBounds =>
        (System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == chosenMonitor)
            ?? System.Windows.Forms.Screen.PrimaryScreen!).Bounds;

    private void PickRegion()
    {
        var bounds = ChosenMonitorBounds;
        // Hide this dialog so the whole monitor is visible while drawing the region.
        Hide();
        try
        {
            if (RegionPicker.Show(null, bounds, pendingRegion) is { } picked) pendingRegion = picked;
        }
        finally { Show(); Activate(); }
        Fill();
    }

    private void Fill()
    {
        var p = Theme.Current;
        var tiles = new WrapPanel { Margin = new Thickness(18, 0, 18, 12) }; var all = new List<(Border Tile, object Value)>();
        void Paint()
        {
            foreach (var (t, v) in all)
            {
                bool on = Equals(v, apps ? chosenWindow : chosenMonitor);
                t.BorderBrush = on ? p.AccentBrush : p.BorderSubtleBrush;
                t.Background = on ? p.BrushOf(p.Accent, p.IsDark ? 0.14 : 0.08) : p.BgElevatedBrush;
            }
            ok.IsEnabled = apps ? chosenWindow != null : mode == 2 ? pendingRegion != null : true;
        }
        Border Tile(object value, ImageSource? icon, string name, string detail, Image picture, bool faded)
        {
            var frame = new Border { Height = PictureH, CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = p.BgInputBrush, Child = picture };
            var title = Ui.Text(name, 13.5, bold: true).With(t => { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; });
            var sub = Ui.Text(detail, 12, dim: true).With(t => { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; });
            var label = new DockPanel { Margin = new Thickness(2, 8, 2, 0) };
            if (icon != null) { var i = new Image { Source = icon, Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top }; DockPanel.SetDock(i, Dock.Left); label.Children.Add(i); }
            label.Children.Add(Ui.Stack(1, title, sub));
            var tile = new Border { Width = TileW, Margin = new Thickness(6), Padding = new Thickness(8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Cursor = System.Windows.Input.Cursors.Hand, Focusable = true, Opacity = faded ? 0.6 : 1, Background = p.BgElevatedBrush, BorderBrush = p.BorderSubtleBrush, Child = Ui.Stack(0, frame, label) }.Tip(name);
            void Pick() { if (apps) chosenWindow = (OpenWindow)value; else chosenMonitor = (string)value; Paint(); }
            tile.MouseLeftButtonUp += (_, _) => Pick(); tile.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { Pick(); if (mode == 2) PickRegion(); else Accept(); } };
            tile.KeyDown += (_, e) => { if (e.Key is System.Windows.Input.Key.Space or System.Windows.Input.Key.Enter) { Pick(); e.Handled = true; } };
            all.Add((tile, value)); tiles.Children.Add(tile); return tile;
        }

        UIElement? options = null;
        if (apps)
        {
            if (open.Count == 0) tiles.Children.Add(Ui.Text(Loc.T("No program windows are open.", "لا توجد نوافذ برامج مفتوحة."), 14, dim: true).With(t => t.Margin = new Thickness(8)));
            foreach (var w in open)
            {
                var picture = new Image { Stretch = Stretch.Uniform };
                Tile(w, IconOf(w.Path), w.AppName, w.Minimized ? Loc.T("Minimized — ", "مصغّر — ") + w.Title : w.Title, picture, w.Minimized);
                if (!w.Minimized) _ = LoadPicture(w.Handle, picture); else picture.Source = null;
            }
            var refresh = Ui.SvgButton(Icons.Refresh, Loc.T("Refresh", "تحديث"), () => { open = WindowList.Open(); if (chosenWindow != null) chosenWindow = open.FirstOrDefault(w => w.Handle == chosenWindow.Handle); Fill(); });
            var only = Ui.Row(Loc.T("This window only", "هذا الملف فقط"), Ui.Switch(onlyWindow, v => onlyWindow = v),
                Loc.T("Only the chosen window and its dialogs, not the program's other files.", "النافذة المختارة ونوافذ الحوار الخاصة بها فقط، دون ملفات البرنامج الأخرى."));
            options = Ui.Stack(10, only, refresh.With(b => b.HorizontalAlignment = HorizontalAlignment.Left)).With(x => x.Margin = new Thickness(24, 0, 24, 8));
        }
        else
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                var s = screens[i]; var picture = new Image { Stretch = Stretch.Uniform, Source = ScreenPicture(s.Bounds) };
                Tile(s.DeviceName, null, Loc.T($"Screen {i + 1}", $"الشاشة {i + 1}") + (s.Primary ? Loc.T(" (main)", " (الرئيسية)") : ""), $"‎{s.Bounds.Width}×{s.Bounds.Height}", picture, false);
            }
            if (mode == 2)
            {
                var bounds = ChosenMonitorBounds;
                var shown = pendingRegion?.Normalized(bounds.Width, bounds.Height);
                var select = Ui.SvgButton(Icons.Rect, Loc.T("Select region", "تحديد المنطقة"), PickRegion, primary: shown == null);
                select.HorizontalAlignment = HorizontalAlignment.Left;
                var detail = Ui.Text(shown != null
                    ? Loc.T($"Region {shown.W}×{shown.H} — fixed, recorded 1:1 at Native. Mouse-follow stays available on the other tabs.",
                            $"المنطقة \u2066{shown.W}×{shown.H}\u2069 — ثابتة، وتُسجَّل 1:1 مع الدقة الأصلية. تتبع الماوس متاح دائمًا في التبويبات الأخرى.")
                    : Loc.T("Draw a fixed rectangle on the chosen screen and record only that, 1:1 at Native.",
                            "ارسم مستطيلًا ثابتًا على الشاشة المختارة وسجّل ما بداخله فقط، 1:1 مع الدقة الأصلية."), 12.5, dim: true);
                options = Ui.Stack(10, select, detail).With(x => x.Margin = new Thickness(24, 0, 24, 8));
            }
        }
        Paint();
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = tiles };
        var dock = new DockPanel(); if (options != null) { DockPanel.SetDock(options, Dock.Bottom); dock.Children.Add(options); }
        dock.Children.Add(scroll); body.Content = dock;
    }

    private static readonly Dictionary<string, ImageSource?> icons = [];
    public static ImageSource? IconOf(string? path)
    {
        if (path == null) return null;
        if (icons.TryGetValue(path, out var known)) return known;
        ImageSource? image = null;
        try { using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path); if (icon != null) { using var bitmap = icon.ToBitmap(); image = ToImage(bitmap); } }
        catch { }
        return icons[path] = image;
    }

    private static async Task LoadPicture(IntPtr window, Image target)
    {
        var picture = await Task.Run(() =>
        {
            using var b = WindowList.Picture(window); if (b == null) return null;
            double scale = Math.Min(1, Math.Min(TileW * 2 / b.Width, PictureH * 2 / b.Height));
            using var small = new System.Drawing.Bitmap(b, Math.Max(1, (int)(b.Width * scale)), Math.Max(1, (int)(b.Height * scale)));
            return ToImage(small);
        });
        target.Source = picture;
    }

    private static ImageSource? ScreenPicture(System.Drawing.Rectangle r)
    {
        try
        {
            using var full = new System.Drawing.Bitmap(r.Width, r.Height);
            using (var g = System.Drawing.Graphics.FromImage(full)) g.CopyFromScreen(r.Location, System.Drawing.Point.Empty, r.Size);
            double scale = Math.Min(TileW * 2 / r.Width, PictureH * 2 / r.Height);
            using var small = new System.Drawing.Bitmap(full, (int)(r.Width * scale), (int)(r.Height * scale));
            return ToImage(small);
        }
        catch { return null; }
    }

    private static BitmapSource ToImage(System.Drawing.Bitmap b)
    {
        using var stream = new MemoryStream(); b.Save(stream, ImageFormat.Png); stream.Position = 0;
        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze(); return image;
    }
}
