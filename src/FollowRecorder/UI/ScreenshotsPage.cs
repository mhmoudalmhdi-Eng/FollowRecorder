using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualBasic.FileIO;

namespace FollowRecorder.UI;

/// <summary>Grid of captured PNG screenshots with instant annotate, copy to clipboard, reveal, and delete.</summary>
sealed class ScreenshotsPage(MainWindow window)
{
    private string filter = "";

    private static List<FileInfo> Scan()
    {
        var dir = new DirectoryInfo(Path.Combine(Settings.Now.Folder, "Screenshots"));
        if (!dir.Exists) return [];
        return [.. dir.EnumerateFiles("*.png").OrderByDescending(f => f.LastWriteTime)];
    }

    public UIElement View()
    {
        var p = Theme.Current;
        var list = new WrapPanel();
        var empty = Ui.Text("", 15, dim: true).With(t =>
        {
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.Margin = new Thickness(0, 80, 0, 0);
            t.TextAlignment = TextAlignment.Center;
            t.Visibility = Visibility.Collapsed;
        });

        var search = new TextBox
        {
            Style = Ui.TransparentTextBoxStyle, Text = filter,
            Background = Brushes.Transparent, Foreground = p.AuroraTextBrush, CaretBrush = p.AuroraTextBrush,
            BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center
        }.Tip(Loc.T("Search screenshots", "بحث في لقطات الشاشة"));
        var searchHint = Ui.Text(Loc.T("Search screenshots…", "ابحث في اللقطات…"), 12.5, dim: true).With(t =>
        {
            t.IsHitTestVisible = false;
            t.VerticalAlignment = VerticalAlignment.Center;
            t.TextWrapping = TextWrapping.NoWrap;
            t.Visibility = string.IsNullOrEmpty(filter) ? Visibility.Visible : Visibility.Collapsed;
        });
        var searchHolder = new Border
        {
            Width = 220, Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(12, 0, 12, 0),
            Background = p.AuroraPillBrush, BorderBrush = p.AuroraPillBorderBrush, BorderThickness = new Thickness(1),
            Child = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
                Children = { Icons.Svg(Icons.Search, 14, p.AuroraMutedBrush).With(i => i.Margin = new Thickness(0, 0, 8, 0)).At(0, 0), new Grid { Children = { searchHint, search } }.At(0, 1) }
            }
        };

        List<FileInfo> files = [];
        void Show()
        {
            list.Children.Clear();
            var shown = files.Where(f => f.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).Take(200).ToList();
            foreach (var f in shown) list.Children.Add(Tile(f));
            empty.Visibility = shown.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            empty.Text = files.Count > 0
                ? Loc.T("No screenshots match your search.", "لا توجد لقطات تطابق البحث.")
                : Loc.T("Screenshots taken with Ctrl+Alt+F11 or the Capture button will appear here.", "ستظهر لقطات الشاشة الملتقطة بـ Ctrl+Alt+F11 أو زر اللقطة هنا.");
        }

        async void Load() { files = await Task.Run(Scan); Show(); }
        search.TextChanged += (_, _) => { filter = search.Text; searchHint.Visibility = string.IsNullOrEmpty(filter) ? Visibility.Visible : Visibility.Collapsed; Show(); };

        var buttons = Ui.Line(8,
            searchHolder,
            Ui.SvgButton(Icons.Camera, Loc.T("Take screenshot", "التقاط شاشة"), () => window.Session.Run(Command.Screenshot), primary: true),
            Ui.SvgButton(Icons.Folder, Loc.T("Open folder", "فتح المجلد"), () =>
            {
                string dir = Path.Combine(Settings.Now.Folder, "Screenshots");
                Directory.CreateDirectory(dir);
                Shell.Open(dir);
            }));

        var head = new DockPanel { Margin = new Thickness(24, 20, 24, 14) };
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(Ui.Stack(2, Ui.Text(Loc.T("Screenshots", "لقطات الشاشة"), 22, bold: true), Ui.Text(Loc.T("Annotate, copy, or organize your captures", "اشرح على اللقطات أو انسخها أو نظّمها"), 12.5, dim: true)));

        var page = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);
        page.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Margin = new Thickness(24, 0, 14, 24), Children = { empty, list } } });
        Load();
        return page;
    }

    private UIElement Tile(FileInfo file)
    {
        var p = Theme.Current;
        var img = new Image { Stretch = Stretch.UniformToFill, FlowDirection = FlowDirection.LeftToRight };
        var box = new Border { Height = 140, Background = p.BgInputBrush, Child = img, Cursor = Cursors.Hand, CornerRadius = new CornerRadius(10), ClipToBounds = true };
        _ = Task.Run(() =>
        {
            try
            {
                using var fs = File.OpenRead(file.FullName);
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 420; bi.StreamSource = fs; bi.EndInit(); bi.Freeze();
                img.Dispatcher.InvokeAsync(() => img.Source = bi);
            }
            catch { }
        });

        void Annotate()
        {
            try
            {
                var bmp = new System.Drawing.Bitmap(file.FullName);
                var ed = new ScreenshotEditor(bmp);
                ed.Closed += (_, _) => { bmp.Dispose(); window.Go(3); };
                ed.Show(); ed.Activate();
            }
            catch (Exception e) { window.Notice(e.Message, Ui.Red); }
        }

        void CopyImg()
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(file.FullName); bi.EndInit();
                Clipboard.SetImage(bi);
                window.Notice(Loc.T("Copied screenshot to clipboard.", "تم نسخ لقطة الشاشة للحافظة."), Ui.Green);
            }
            catch (Exception e) { window.Notice(e.Message, Ui.Red); }
        }

        void Delete()
        {
            if (!Ui.Ask(window, Loc.T($"Move \"{file.Name}\" to Recycle Bin?", $"نقل \"{file.Name}\" إلى سلة المحذوفات؟"))) return;
            try { FileSystem.DeleteFile(file.FullName, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); window.Go(3); }
            catch (Exception e) { window.Notice(e.Message, Ui.Red); }
        }

        box.MouseLeftButtonUp += (_, _) => Annotate();
        var title = Ui.Text(Path.GetFileNameWithoutExtension(file.Name), 13, bold: true).With(t => { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; });
        var info = Ui.Text($"{file.LastWriteTime:yyyy/MM/dd HH:mm} · {file.Length / 1024.0:0} KB", 11.5, dim: true);
        var actions = Ui.Line(6,
            Ui.SvgButton(Icons.Pen, Loc.T("Annotate", "تعديل"), Annotate, size: 12.5),
            Ui.SvgButton(Icons.Copy, null, CopyImg, size: 12.5).Tip(Loc.T("Copy image", "نسخ الصورة")),
            Ui.SvgButton(Icons.Folder, null, () => Shell.Reveal(file.FullName), size: 12.5).Tip(Loc.T("Show in folder", "فتح المجلد")),
            Ui.SvgButton(Icons.Trash, null, Delete, size: 12.5).Tip(Loc.T("Delete", "حذف")));

        return new Border
        {
            Width = 264, Margin = new Thickness(0, 0, 14, 14), CornerRadius = new CornerRadius(16),
            Padding = new Thickness(10), BorderThickness = new Thickness(1),
            Background = p.AuroraPillBrush, BorderBrush = p.AuroraPillBorderBrush,
            Child = Ui.Stack(8, box, Ui.Stack(2, title, info), actions)
        };
    }
}
