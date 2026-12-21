using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FollowCore;
using FollowRecorder.Engine;

namespace FollowRecorder.UI;

/// <summary>Visual Multi-Platform Export Modal: MP4 formats + Animated GIF + GPU acceleration summary.</summary>
sealed class ExportDialog : Window
{
    private readonly RecordingProject project;
    private readonly EditState edit;
    private CancellationTokenSource? cancel;
    private readonly List<(string Key, AspectRatio Aspect, bool IsGif, bool Selected, Border Card, Border Check, TextBlock Sub)> targets = [];
    private int side, fps, quality;
    private VideoCodec codec = VideoCodec.H264;
    private bool srt;
    private string folder;
    private readonly ProgressBar bar = new() { Height = 6, Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly TextBlock status = Ui.Text("", 12.5, dim: true);
    private readonly StackPanel form, done = new();
    private readonly Button start, close;

    public ExportDialog(Window owner, RecordingProject project, EditState edit)
    {
        (this.project, this.edit) = (project, edit);
        Owner = owner; Title = Loc.T("Multi-Platform Export", "تصدير متعدد المنصات");
        Width = 600; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Ui.Prepare(this); ShowInTaskbar = false;

        var p = Settings.Now.Current; side = p.ShortSide; fps = project.SeparateCursor ? Math.Max(p.Fps, project.Fps) : project.Fps; quality = p.Quality; codec = p.Codec;
        if (side == 0 && !project.SeparateCursor) side = Math.Clamp(Math.Min(project.Width, project.Height), 480, 2160);
        if (!project.SeparateCursor) side = Math.Clamp(Math.Min(project.Width, project.Height), 480, 2160);
        string parent = Path.GetDirectoryName(project.Folder.TrimEnd('\\', '/')) ?? Settings.Now.Folder;
        folder = Directory.Exists(parent) ? parent : Settings.Now.Folder;

        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        void AddTarget(string key, string title, string subtitle, string svg, AspectRatio aspect, bool isGif, bool on)
        {
            var t = Theme.Current;
            var checkIcon = Icons.Svg(Icons.Check, 11, Brushes.White, 2.5);
            var checkBox = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1.5), Child = checkIcon, VerticalAlignment = VerticalAlignment.Top
            };
            var subText = Ui.Text(subtitle, 11.5, dim: true);
            var card = new Border
            {
                Margin = new Thickness(4), Padding = new Thickness(12, 11, 12, 11),
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1.5),
                Cursor = Cursors.Hand,
                Child = new DockPanel
                {
                    Children =
                    {
                        checkBox.With(c => DockPanel.SetDock(c, Dock.Right)),
                        Ui.Line(10, Icons.Svg(svg, 20, t.TextPrimaryBrush), Ui.Stack(2, Ui.Text(title, 13.5, bold: true), subText))
                    }
                }
            };
            int idx = targets.Count;
            targets.Add((key, aspect, isGif, on, card, checkBox, subText));
            card.MouseLeftButtonUp += (_, _) =>
            {
                var cur = targets[idx];
                targets[idx] = cur with { Selected = !cur.Selected };
                Refresh();
            };
            grid.Children.Add(card);
        }

        AddTarget("reels", "Reels / TikTok / Shorts", $"9:16 · {side}p", Icons.Frame, new AspectRatio(9, 16), false, edit.Aspect == new AspectRatio(9, 16));
        AddTarget("yt", "YouTube", $"16:9 · {side}p", Icons.Play, new AspectRatio(16, 9), false, edit.Aspect == new AspectRatio(16, 9));
        AddTarget("post", "Instagram / LinkedIn", $"4:5 · {side}p", Icons.AppWindow, new AspectRatio(4, 5), false, edit.Aspect == new AspectRatio(4, 5));
        AddTarget("gif", Loc.T("Animated GIF", "صورة متحركة GIF"), Loc.T("For quick sharing", "للمشاركة السريعة"), Icons.Image, edit.Aspect, true, false);

        var place = Ui.Text("‎" + folder, 12, dim: true); place.MaxWidth = 270; place.TextWrapping = TextWrapping.NoWrap; place.TextTrimming = TextTrimming.CharacterEllipsis;
        int[] sides = [.. new[] { 720, 1080, 1440, 2160, side }.Distinct().Order()];

        var resChoices = new List<(string, int)> { (Loc.T("Native 1:1 (sharpest)", "الأصلية 1:1 (أعلى حدّة)"), 0) };
        foreach (var s in sides.Where(x => x > 0)) resChoices.Add(($"{s}p", s));

        form = Ui.Stack(14,
            Ui.Card(Loc.T("Export platforms", "اختر المنصات للتصدير دفعة واحدة"), grid),
            Ui.Card(Loc.T("Output settings", "إعدادات التصدير"),
                Ui.Row(Loc.T("Resolution", "الدقة"), Ui.Combo(resChoices, side, v => { side = v; Refresh(); }, 196)),
                Ui.Row(Loc.T("Frames per second", "الإطارات في الثانية"), Ui.Combo(new[] { 24, 30, 60, fps }.Distinct().Order().Select(f => ($"{f}", f)), fps, v => { fps = v; Refresh(); }, 170)),
                Ui.Row(Loc.T("Quality", "الجودة"), Ui.Choices([(Loc.T("Small", "أصغر"), 0), (Loc.T("Balanced", "متوازنة"), 1), (Loc.T("Best", "أعلى جودة"), 2)], quality, v => { quality = v; Refresh(); }, 10)),
                Ui.Row(Loc.T("Video codec", "نوع الفيديو"), Ui.Combo([
                    ("H.264", VideoCodec.H264),
                    ("H.265 / HEVC", VideoCodec.Hevc),
                    (Loc.T("Full Color 4:4:4", "ألوان كاملة 4:4:4"), VideoCodec.Hevc444)], codec, v => { codec = v; Refresh(); }, 196)),
                edit.Captions.Count > 0 ? Ui.Row(Loc.T("Save captions SRT", "حفظ ملف الترجمة SRT"), Ui.Switch(false, v => srt = v)) : null,
                Ui.Row(Loc.T("Even loudness (-14 LUFS)", "توحيد الصوت (-14 LUFS)"), Ui.Switch(edit.EvenLoudness, v => edit.EvenLoudness = v)),
                Ui.Row(Loc.T("Folder", "المجلد"), Ui.Line(8, place, Ui.SvgButton(Icons.Folder, null, () =>
                {
                    var d = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = folder };
                    if (d.ShowDialog(this) == true) { folder = d.FolderName; place.Text = "‎" + folder; }
                }).Tip(Loc.T("Change folder", "تغيير المجلد"))))));

        start = Ui.SvgButton(Icons.Export, Loc.T("Start Export", "بدء التصدير"), () => _ = Run(), true, 14);
        close = Ui.Button(null, Loc.T("Close", "إغلاق"), Close);

        var body = Ui.Stack(12, form, status, bar, done, Ui.Line(8, start, close)).With(x => x.Margin = new Thickness(20));
        Content = WindowChromeHelper.WrapChrome(this, body, Ui.Text(Title, 13, bold: true), null, false, Close);
        Closing += (_, e) => { if (cancel == null) return; e.Cancel = true; if (Ui.Ask(this, Loc.T("Stop exporting?", "هل تريد إيقاف التصدير؟"))) cancel?.Cancel(); };
        Refresh();
    }

    private void Refresh()
    {
        var t = Theme.Current;
        foreach (var item in targets)
        {
            item.Card.Background = item.Selected ? t.BrushOf(t.Accent, t.IsDark ? 0.16 : 0.08) : t.BgInputBrush;
            item.Card.BorderBrush = item.Selected ? t.AccentBrush : t.BorderSubtleBrush;
            item.Check.Background = item.Selected ? t.AccentBrush : Brushes.Transparent;
            item.Check.BorderBrush = item.Selected ? t.AccentBrush : t.TextMutedBrush;
            ((System.Windows.Shapes.Path)item.Check.Child).Visibility = item.Selected ? Visibility.Visible : Visibility.Collapsed;
            if (!item.IsGif)
            {
                var (ow, oh) = side == 0
                    ? VideoFormats.NativeOutput(project.Width, project.Height, item.Aspect)
                    : VideoFormats.OutputSize(item.Aspect, side);
                item.Sub.Text = side == 0
                    ? $"{item.Aspect.W}:{item.Aspect.H} · {ow}×{oh} (1:1)"
                    : $"{item.Aspect.W}:{item.Aspect.H} · {ow}×{oh}";
            }
        }
        int n = targets.Count(s => s.Selected);
        start.IsEnabled = n > 0 && cancel == null;
        // Full output length: intro + edited main (freeze frames included) + outro.
        double length = OutputTimeline.Total(edit, new EditList(edit.Segments, edit.Freezes));
        var firstVid = targets.FirstOrDefault(x => x.Selected && !x.IsGif);
        string rateNote = "";
        if (firstVid.Card != null && length > 0)
        {
            var (ew, eh) = side == 0
                ? VideoFormats.NativeOutput(project.Width, project.Height, firstVid.Aspect)
                : VideoFormats.OutputSize(firstVid.Aspect, side);
            int mean = VideoFileWriter.Bitrate(ew, eh, fps, codec, quality);
            rateNote = $" · ≈{mean * length / 8e6:0.0} MB ({mean / 1e6:0.0} Mbit/s)";
        }
        status.Text = n == 0 ? Loc.T("Choose at least one format.", "اختر صيغة واحدة على الأقل.")
            : Loc.T($"Length {Ui.Time(length)} · {n} output(s){rateNote}", $"المدة {Ui.Time(length)} · {n} ملفات للتصدير{rateNote}");
    }

    private async Task Run()
    {
        var jobs = targets.Where(s => s.Selected).ToList();
        cancel = new CancellationTokenSource(); var token = cancel.Token;
        form.IsEnabled = false; start.IsEnabled = false; bar.Visibility = Visibility.Visible; done.Children.Clear();
        bool ok = false; close.Content = Loc.T("Cancel", "إلغاء");
        Session? session = App.Window?.Session;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (session?.Busy == true) throw new InvalidOperationException(Loc.T("Finish the recording first.", "أنهِ التسجيل أولًا."));
            Directory.CreateDirectory(folder);
            string name = string.Join("_", project.Name.Split(Path.GetInvalidFileNameChars()));
            for (int i = 0; i < jobs.Count; i++)
            {
                int index = i; var job = jobs[i]; var a = job.Aspect;
                string ext = job.IsGif ? ".gif" : ".mp4";
                string suffix = job.IsGif ? "GIF" : $"{a.W}x{a.H}";
                string path = Recorder.FreeName(Path.Combine(folder, $"{name} {suffix}{ext}"));
                var progress = new Progress<double>(v =>
                {
                    if (cancel == null) return;
                    double all = (index + v) / jobs.Count; bar.Value = all;
                    double left = all > .03 ? watch.Elapsed.TotalSeconds * (1 - all) / all : -1;
                    status.Text = $"‎{suffix}‎ ({index + 1}/{jobs.Count}) · {all * 100:0}%" + (left >= 0 ? " · " + Loc.T($"{Ui.Time(left)} left", $"المتبقي {Ui.Time(left)}") : "");
                });
                if (job.IsGif)
                    await Task.Run(() => GifExporter.Run(project, edit, a, path, progress, token), token);
                else
                    await Task.Run(() => Exporter.Run(project, edit, new ExportOptions(path, a, side, fps, codec, quality), progress, token, Settings.Now.AllowHardwareEncoder), token);

                done.Children.Add(Ui.Row($"‎{Path.GetFileName(path)}",
                    Ui.Line(6, Ui.SvgButton(Icons.Play, null, () => Shell.Open(path)).Tip(Loc.T("Play", "تشغيل")),
                        Ui.SvgButton(Icons.Folder, null, () => Shell.Reveal(path)).Tip(Loc.T("Show in folder", "فتح موقعه")))));
            }
            if (srt) File.WriteAllText(Recorder.FreeName(Path.Combine(folder, name + ".srt")), Captions.ToSrt(Captions.ForOutput(edit.Captions, new EditList(edit.Segments, edit.Freezes), OutputTimeline.IntroDuration(edit))), new System.Text.UTF8Encoding(true));
            ok = true;
        }
        catch (OperationCanceledException) { status.Text = Loc.T("Cancelled.", "تم الإلغاء."); }
        catch (Exception e) { AppLog.Write("Export: " + e); status.Text = Loc.T("Export failed: ", "فشل التصدير:") + e.Message; }
        finally { cancel.Dispose(); cancel = null; form.IsEnabled = true; start.IsEnabled = true; bar.Visibility = Visibility.Collapsed; close.Content = Loc.T("Close", "إغلاق"); }
        if (ok) { form.Visibility = Visibility.Collapsed; start.Visibility = Visibility.Collapsed; status.Text = Loc.T($"Done in {Ui.Time(watch.Elapsed.TotalSeconds)}.", $"اكتمل في {Ui.Time(watch.Elapsed.TotalSeconds)}."); }
    }
}
