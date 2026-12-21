using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FollowCore;
using FollowRecorder.Engine;
using Microsoft.VisualBasic.FileIO;

namespace FollowRecorder.UI;

/// <summary>Everything in the recordings folder, newest first, with filtering, durations, copy-to-clipboard, and rename.</summary>
sealed class LibraryPage(MainWindow window)
{
    private enum FilterKind { All, Projects, Videos }
    /// <summary>A recording. <paramref name="Mp4"/> (4.0): the finished MP4 made from a project, shown on the project's own card.</summary>
    private sealed record Item(string Path, bool Project, string Name, DateTime Date, long Bytes, double Seconds, string Video, string? Mp4 = null)
    {
        /// <summary>The file to play, copy or upload: the finished MP4 when there is one.</summary>
        public string? Playable => Project ? Mp4 : Path;
    }

    private static readonly ConcurrentDictionary<string, ImageSource?> Pictures = new();
    private static readonly ConcurrentDictionary<string, double> Durations = new();
    private string filter = "";
    private CancellationTokenSource? uploadJob;
    private FilterKind kind = FilterKind.All;
    private TextBox? searchInputBox;

    public void FocusSearch(string? query = null)
    {
        if (searchInputBox == null) return;
        if (query != null) searchInputBox.Text = query;
        searchInputBox.Focus();
        searchInputBox.CaretIndex = searchInputBox.Text.Length;
    }

    private static List<Item> Scan()
    {
        var all = new List<Item>();
        var folder = new DirectoryInfo(Settings.Now.Folder);
        if (!folder.Exists) return all;
        var pairedMp4 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in folder.EnumerateDirectories("*" + RecordingProject.Extension))
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(d.FullName, RecordingProject.FileName)));
                var r = json.RootElement;
                if (!r.GetProperty("Complete").GetBoolean()) continue;
                string video = r.GetProperty("ScreenFile").GetString()!;
                if (!System.IO.Path.IsPathRooted(video)) video = System.IO.Path.Combine(d.FullName, video);
                // 4.0: the MP4 made after recording sits beside the project with the same name.
                string mp4 = System.IO.Path.Combine(folder.FullName, System.IO.Path.GetFileNameWithoutExtension(d.Name) + ".mp4");
                bool paired = File.Exists(mp4);
                if (paired) pairedMp4.Add(mp4);
                long bytes = d.EnumerateFiles("*", System.IO.SearchOption.AllDirectories).Sum(f => f.Length) + (paired ? new FileInfo(mp4).Length : 0);
                all.Add(new Item(d.FullName, true, r.GetProperty("Name").GetString() ?? d.Name, r.GetProperty("Created").GetDateTime(), bytes, r.GetProperty("Duration").GetDouble(), video, paired ? mp4 : null));
            }
            catch (Exception e) { AppLog.Write($"Library: {d.Name}: {e.Message}"); }

        string[] working = [".recording.mp4", ".partial.mp4", ".exporting.mp4"];
        foreach (var f in folder.EnumerateFiles("*.mp4"))
            if (!working.Any(w => f.Name.EndsWith(w, StringComparison.OrdinalIgnoreCase)) && !pairedMp4.Contains(f.FullName))
            {
                double sec = Durations.TryGetValue(f.FullName, out var known) ? known : -1;
                all.Add(new Item(f.FullName, false, System.IO.Path.GetFileNameWithoutExtension(f.Name), f.LastWriteTime, f.Length, sec, f.FullName));
            }
        return [.. all.OrderByDescending(i => i.Date)];
    }

    public UIElement View()
    {
        var p = Theme.Current;
        var list = new WrapPanel();
        var empty = Ui.Text("", 15, dim: true);
        empty.HorizontalAlignment = HorizontalAlignment.Center; empty.Margin = new Thickness(0, 80, 0, 0);
        empty.TextAlignment = TextAlignment.Center; empty.Visibility = Visibility.Collapsed;

        var search = searchInputBox = new TextBox
        {
            Style = Ui.TransparentTextBoxStyle, Text = filter,
            Background = Brushes.Transparent, Foreground = p.AuroraTextBrush, CaretBrush = p.AuroraTextBrush,
            BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center
        }.Tip(Loc.T("Search", "بحث"));
        var placeholder = Ui.Text(Loc.T("Search recordings…", "ابحث في التسجيلات…"), 13, dim: true).With(t =>
        {
            t.IsHitTestVisible = false;
            t.VerticalAlignment = VerticalAlignment.Center;
            t.TextWrapping = TextWrapping.NoWrap;
            t.Visibility = string.IsNullOrEmpty(filter) ? Visibility.Visible : Visibility.Collapsed;
        });
        var searchInput = new Grid { Children = { placeholder, search } };
        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchGrid.Children.Add(Icons.Svg(Icons.Search, 14, p.AuroraMutedBrush).With(i => i.Margin = new Thickness(0, 0, 8, 0)).At(0, 0));
        searchGrid.Children.Add(searchInput.At(0, 1));
        var searchBox = new Border
        {
            Width = 230, Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(12, 0, 12, 0),
            Background = p.AuroraPillBrush, BorderBrush = p.AuroraPillBorderBrush, BorderThickness = new Thickness(1),
            Child = searchGrid
        };
        search.GotKeyboardFocus += (_, _) => searchBox.BorderBrush = p.AccentLightBrush;
        search.LostKeyboardFocus += (_, _) => searchBox.BorderBrush = p.AuroraPillBorderBrush;

        List<Item> items = [];
        void Show()
        {
            list.Children.Clear();
            var shown = items
                .Where(i => kind switch { FilterKind.Projects => i.Project, FilterKind.Videos => i.Playable != null, _ => true })
                .Where(i => i.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .Take(300)
                .ToList();
            foreach (var i in shown) list.Children.Add(Tile(i));
            empty.Visibility = shown.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            empty.Text = items.Count > 0 ? Loc.T("Nothing matches the filter.", "لا توجد نتائج تطابق التصفية.")
                : Loc.T("Recordings will appear here.\nYou can also drop any video on this window to edit it.", "ستظهر التسجيلات هنا.\nويمكنك أيضًا سحب أي فيديو إلى هذه النافذة لتحريره.");
        }

        async void Load() { items = await Task.Run(Scan); Show(); }
        search.TextChanged += (_, _) => { filter = search.Text; placeholder.Visibility = string.IsNullOrEmpty(filter) ? Visibility.Visible : Visibility.Collapsed; Show(); };

        var filters = Ui.Choices([
            (Loc.T("All", "الكل"), FilterKind.All),
            (Loc.T("Projects", "مشاريع"), FilterKind.Projects),
            (Loc.T("Finished videos", "فيديوهات جاهزة"), FilterKind.Videos)],
            kind, v => { kind = v; Show(); }, 11);

        var buttons = Ui.Line(8,
            searchBox,
            Ui.SvgButton(Icons.Plus, Loc.T("Import video…", "استيراد فيديو…"), Import, primary: true),
            Ui.SvgButton(Icons.Folder, Loc.T("Open folder", "فتح المجلد"), () => { Directory.CreateDirectory(Settings.Now.Folder); Shell.Open(Settings.Now.Folder); }));

        var topRow = new DockPanel { Margin = new Thickness(24, 18, 24, 10) };
        DockPanel.SetDock(buttons, Dock.Right);
        topRow.Children.Add(buttons);
        topRow.Children.Add(Ui.Text(Loc.T("Library", "المكتبة"), 22, bold: true));

        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 0, 24, 14), Children = { filters } };
        var head = Ui.Stack(0, topRow, filterRow);

        var page = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);
        page.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Margin = new Thickness(24, 0, 14, 20), Children = { empty, list } } });
        Load();
        return page;
    }

    public void Import()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("Videos", "فيديو") + "|*.mp4;*.mov;*.m4v;*.avi;*.wmv;*.mkv" };
        if (d.ShowDialog(window) == true) window.OpenPath(d.FileName);
    }

    private UIElement Tile(Item i)
    {
        var p = Theme.Current;
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        var picture = new Border { Height = 138, Background = p.BgInputBrush, Child = image, Cursor = Cursors.Hand };
        picture.SizeChanged += (_, e) => picture.Clip = new RectangleGeometry(new Rect(e.NewSize), 9, 9);
        string thumbOf = i.Mp4 ?? i.Video;
        if (Pictures.TryGetValue(thumbOf, out var known)) image.Source = known;
        else _ = Task.Run(() => { var pic = Thumbnail(thumbOf); if (pic != null) Pictures[thumbOf] = pic; image.Dispatcher.InvokeAsync(() => image.Source = pic); });

        var badge = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8),
            Background = i.Project ? p.AccentBrush : Ui.Frozen(15, 23, 42, 200),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = i.Mp4 != null ? Loc.T("MP4 + project", "MP4 + مشروع") : i.Project ? Loc.T("Project", "مشروع") : "MP4", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold }
        };

        var durText = new TextBlock { Text = i.Seconds > 0 ? Ui.Time(i.Seconds) : "", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold, FlowDirection = FlowDirection.LeftToRight };
        var durBadge = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(8),
            Background = Ui.Frozen(11, 14, 20, 210), Visibility = i.Seconds > 0 ? Visibility.Visible : Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = durText
        };
        if (i.Seconds <= 0 && !i.Project)
        {
            _ = Task.Run(() =>
            {
                try { double sec = FrameSources.Duration(i.Video); Durations[i.Video] = sec; return sec; }
                catch { return -1.0; }
            }).ContinueWith(t =>
            {
                if (t.Result > 0) durText.Dispatcher.InvokeAsync(() => { durText.Text = Ui.Time(t.Result); durBadge.Visibility = Visibility.Visible; });
            });
        }

        string size = i.Bytes > 1e9 ? $"{i.Bytes / 1e9:0.0} GB" : $"{i.Bytes / 1e6:0.0} MB";
        var name = Ui.Text("‎" + i.Name, 13.5, bold: true); name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis; name.ToolTip = i.Name;
        var info = Ui.Text($"‎{i.Date:yyyy/MM/dd HH:mm}‎ · ‎{size}", 11.5, dim: true); info.TextWrapping = TextWrapping.NoWrap;

        void Open() { if (i.Playable is { } f) Shell.Open(f); else window.OpenPath(i.Path); }

        void CopyFile()
        {
            try
            {
                string fileToCopy = i.Playable ?? i.Video;
                if (!File.Exists(fileToCopy)) return;
                if (FollowCore.ScreenMaster.IsMaster(fileToCopy))
                { window.Notice(Loc.T("This project keeps a lossless master. Export it to get an MP4 you can paste.", "هذا المشروع يحفظ نسخة أصلية بلا فقد. صدّره أولًا لتحصل على MP4 يمكن لصقه."), Ui.Red); return; }
                var files = new StringCollection { fileToCopy };
                Clipboard.SetFileDropList(files);
                window.Notice(Loc.T("Video file copied to clipboard — paste anywhere.", "تم نسخ ملف الفيديو للحافظة — يمكنك لصقه في أي تطبيق."), Ui.Green);
            }
            catch (Exception e) { window.Notice(e.Message, Ui.Red); }
        }

        void Rename()
        {
            var next = Prompt.Ask(window, Loc.T("New name", "الاسم الجديد"), i.Name);
            if (string.IsNullOrWhiteSpace(next) || next == i.Name) return;
            try
            {
                string clean = string.Join("_", next.Split(System.IO.Path.GetInvalidFileNameChars()));
                if (i.Project)
                {
                    var proj = RecordingProject.Load(i.Path);
                    proj.Name = clean; proj.Save();
                }
                else
                {
                    string target = Recorder.FreeName(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(i.Path)!, clean + ".mp4"));
                    File.Move(i.Path, target);
                }
                window.Go(1);
            }
            catch (Exception e) { window.Notice(e.Message, Ui.Red); }
        }

        // 3.3.0: card widened to 344, icons 32x32, gap 4 so all 7 actions fit comfortably
        // even in Arabic or at 125% DPI without clipping the Trash button.
        static Button IconBtn(Button b) => b.With(x => { x.Width = 32; x.Height = 32; x.Padding = new Thickness(0); });
        Button? uploadBtn = null;
        if (i.Playable is { } playable)
        {
            var asVideo = i with { Path = playable, Project = false, Video = playable, Mp4 = null, };
            uploadBtn = IconBtn(Ui.SvgButton(Icons.Export, null, () => { }, size: 12))
                .Tip(Loc.T("Make an upload copy (720p Reels or 1080p YouTube — original untouched)",
                    "اعمل نسخة للرفع (720p ريلز أو 1080p يوتيوب — والأصلي لا يُمس)"));
            uploadBtn.Click += (_, _) => ShowUploadMenu(asVideo, uploadBtn);
        }
        var actions = Ui.Line(4,
            Ui.SvgButton(i.Playable != null ? Icons.Play : Icons.Pen, i.Playable != null ? Loc.T("Play", "تشغيل") : Loc.T("Edit", "تحرير"), Open, primary: true, size: 12)
                .With(x => { x.Height = 32; x.Padding = new Thickness(10, 0, 10, 0); }),
            i.Playable == null ? null : IconBtn(Ui.SvgButton(Icons.Pen, null, () => window.OpenPath(i.Path), size: 12)).Tip(Loc.T("Edit", "تحرير")),
            uploadBtn,
            IconBtn(Ui.SvgButton(Icons.Copy, null, CopyFile, size: 12)).Tip(Loc.T("Copy video file", "نسخ الملف للحافظة")),
            IconBtn(Ui.SvgButton(Icons.TextT, null, Rename, size: 12)).Tip(Loc.T("Rename", "إعادة التسمية")),
            IconBtn(Ui.SvgButton(Icons.Folder, null, () => Shell.Reveal(i.Playable ?? i.Path), size: 12)).Tip(Loc.T("Show in folder", "فتح موقعه")),
            IconBtn(Ui.SvgButton(Icons.Trash, null, () => Delete(i), size: 12)).Tip(Loc.T("Move to Recycle Bin", "نقل إلى سلة المحذوفات")));

        picture.MouseLeftButtonUp += (_, _) => Open();
        return new Border
        {
            Width = 344, Margin = new Thickness(0, 0, 14, 14), CornerRadius = new CornerRadius(16),
            Padding = new Thickness(10), BorderThickness = new Thickness(1),
            Background = p.AuroraPillBrush, BorderBrush = p.AuroraPillBorderBrush,
            Child = Ui.Stack(8, new Grid { Children = { picture, badge, durBadge } }, Ui.Stack(2, name, info), actions)
        };
    }

    private void ShowUploadMenu(Item i, Button anchor)
    {
        string EstimateLabel(int maxShort, string name)
        {
            double sec = i.Seconds > 0 ? i.Seconds : (Durations.TryGetValue(i.Video, out var cached) ? cached : 0);
            string sizeInfo = "";
            try
            {
                var (srcSize, _) = MediaFile.VideoInfo(i.Path);
                var (w, h) = VideoFormats.PlatformOutputSize(srcSize.Width, srcSize.Height, maxShort);
                if (sec > 0)
                {
                    int mean = VideoFormats.PlatformBitrate(w, h, 30);
                    double estMb = (mean + 128_000) * sec / 8e6;
                    sizeInfo = $" · {w}×{h} · ≈{estMb:0.0} MB";
                }
                else sizeInfo = $" · {w}×{h}";
            }
            catch { sizeInfo = $" · ≤{maxShort}p"; }
            return $"{name}{sizeInfo}";
        }
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var m720 = new MenuItem { Header = EstimateLabel(720, Loc.T("Reels / Facebook (720p · 30 fps)", "ريلز / فيسبوك (720p · 30 إطار)")) };
        m720.Click += (_, _) => MakeUploadCopy(i, 720);
        var m1080 = new MenuItem { Header = EstimateLabel(1080, Loc.T("YouTube / Landscape (1080p · 30 fps)", "يوتيوب / أفقي (1080p · 30 إطار)")) };
        m1080.Click += (_, _) => MakeUploadCopy(i, 1080);
        menu.Items.Add(m720);
        menu.Items.Add(m1080);
        menu.IsOpen = true;
    }

    private async void MakeUploadCopy(Item i, int maxShortSide = 720)
    {
        if (uploadJob != null)
        {
            window.Notice(Loc.T("An upload copy is already being made.", "جارٍ عمل نسخة رفع بالفعل."), Ui.Amber);
            return;
        }
        string target = Recorder.FreeName(System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(i.Path)!, i.Name + Loc.T($" - upload {maxShortSide}p", $" - للرفع {maxShortSide}p") + ".mp4"));
        uploadJob = new CancellationTokenSource();
        var token = uploadJob.Token;
        int shown = -1;
        var progress = new Progress<double>(v =>
        {
            int pct = (int)(v * 100);
            if (pct == shown || pct >= 100) return;
            shown = pct;
            window.Notice(Loc.T($"Making the upload copy ({maxShortSide}p)… {pct}%", $"جارٍ عمل نسخة الرفع ({maxShortSide}p)… {pct}%"), Ui.Accent,
                (Loc.T("Cancel", "إلغاء"), () => uploadJob?.Cancel()));
        });
        try
        {
            window.Notice(Loc.T($"Making the upload copy ({maxShortSide}p)… 0%", $"جارٍ عمل نسخة الرفع ({maxShortSide}p)… 0%"), Ui.Accent,
                (Loc.T("Cancel", "إلغاء"), () => uploadJob?.Cancel()));
            var result = await Task.Run(() => UploadCopy.Run(i.Path, target, progress, token, Settings.Now.AllowHardwareEncoder, maxShortSide), token);
            window.Go(1);
            window.Notice(Loc.T(
                    $"Upload copy ready: {System.IO.Path.GetFileName(result.Path)} · {result.Width}×{result.Height} · {result.Bytes / 1e6:0.0} MB · {result.Description}",
                    $"نسخة الرفع جاهزة: \u2066{System.IO.Path.GetFileName(result.Path)}\u2069 · \u2066{result.Width}×{result.Height}\u2069 · {result.Bytes / 1e6:0.0} MB · {result.Description}"),
                Ui.Green, (Loc.T("Show in folder", "فتح موقعه"), () => Shell.Reveal(result.Path)));
        }
        catch (OperationCanceledException)
        {
            try { File.Delete(target); } catch { }
            window.Notice(Loc.T("Upload copy cancelled. The original is untouched.", "أُلغيت نسخة الرفع. الأصلي لم يُمس."), Ui.Amber);
        }
        catch (Exception e)
        {
            try { File.Delete(target); } catch { }
            AppLog.Write("Upload copy: " + e);
            window.Notice(Loc.T("Could not make the upload copy: ", "تعذّر عمل نسخة الرفع: ") + e.Message, Ui.Red);
        }
        finally { uploadJob?.Dispose(); uploadJob = null; }
    }

    private void Delete(Item i)
    {
        string what = i.Mp4 != null ? Loc.T(" (the project and its MP4)", " (المشروع وفيديو MP4 الخاص به)") : "";
        if (!Ui.Ask(window, Loc.T($"Move \"{i.Name}\"{what} to the Recycle Bin?", $"هل تريد نقل \"{i.Name}\"{what} إلى سلة المحذوفات؟"))) return;
        try
        {
            if (i.Mp4 != null && File.Exists(i.Mp4)) FileSystem.DeleteFile(i.Mp4, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            if (i.Project) FileSystem.DeleteDirectory(i.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            else FileSystem.DeleteFile(i.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            window.Go(1);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { window.Notice(Loc.T("Could not delete. ", "تعذّر الحذف. ") + e.Message, Ui.Red); }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap); }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int W, H; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, IntPtr bind, in Guid id, out IShellItemImageFactory item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    private static ImageSource? Thumbnail(string path)
    {
        try
        {
            if (FollowCore.ScreenMaster.IsMaster(path)) return MasterThumbnail(path);
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var item) != 0 || item.GetImage(new SIZE { W = 480, H = 480 }, 0x08, out var h) != 0) return null;
            try { var s = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); s.Freeze(); return s; }
            finally { DeleteObject(h); }
        }
        catch { return null; }
    }

    /// <summary>4.0: Windows cannot preview a lossless screen master, so decode a picture from it.</summary>
    private static ImageSource? MasterThumbnail(string path)
    {
        using var r = new FollowCore.ScreenMasterReader(path);
        if (r.Entries.Count == 0) return null;
        r.SeekTo(Math.Min(1.0, r.LastFrameTime), out _);
        var full = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgr32, null, r.Pixels, r.Width * 4);
        double k = Math.Min(1, 480.0 / Math.Max(r.Width, r.Height));
        var small = new TransformedBitmap(full, new ScaleTransform(k, k)); small.Freeze();
        return small;
    }
}
