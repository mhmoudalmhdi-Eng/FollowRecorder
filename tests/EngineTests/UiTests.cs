using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FollowCore;
using FollowRecorder;
using FollowRecorder.Engine;
using FollowRecorder.UI;
using Session = FollowRecorder.UI.Session;

namespace EngineTests;

/// <summary>Opens the real windows outside the visible desktop, uses them, and saves a picture of every page.</summary>
static class UiTests
{
    private static string dir = ""; private static int failed;
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    private static void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}"); if (!ok) failed++; }

    private static void Pump(double seconds)
    {
        var frame = new DispatcherFrame(); var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; }; t.Start(); Dispatcher.PushFrame(frame);
    }

    private static void Shot(Window w, string name)
    {
        Pump(.35); w.UpdateLayout(); var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
        var b = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32); var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawRectangle(Settings.Now.Theme == "Light" ? new SolidColorBrush(Color.FromRgb(243, 243, 243)) : new SolidColorBrush(Color.FromRgb(32, 32, 32)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None }, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        b.Render(v); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(dir, $"ui-{name}.png")); png.Save(f);
    }

    private static void OffScreen(Window w) { w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -9000; w.Top = 100; w.ShowInTaskbar = false; }
    private static T Private<T>(object o, string field) => (T)o.GetType().GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(o)!;
    private static void Call(object o, string method, params object[] args) => o.GetType().GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(o, args);

    /// <summary>4.1: the Size list (as on the screen, 1080p, 720p) is there, starts at the screen and changes the setting.</summary>
    private static void SizeList(MainWindow w, string lang)
    {
        ComboBox? List() => Find<ComboBox>(w).FirstOrDefault(x => x.Items.Contains("1080p"));
        Check(List() is { Items.Count: 3, SelectedIndex: 0 }, "size list: three sizes, as on the screen first");
        foreach (var (index, side) in new[] { (1, 1080), (2, 720), (0, 0) })
        {
            if (List() is not { } list) { Check(false, "size list is there"); return; }
            list.SelectedIndex = index; Pump(.3);
            Check(Settings.Now.Current.ShortSide == side && List()?.SelectedIndex == index, $"size list: choice {index} sets {side}");
            if (side == 720) Shot(w, $"{lang}-record-more-720");
        }
    }

    private static void More(bool on) => Settings.Now.MoreOptionsOpen = on;

    public static int Run(string folder)
    {
        dir = folder; string recordings = Path.Combine(dir, "library"); Directory.CreateDirectory(recordings); Settings.Load(); var s = Settings.Now; s.Folder = recordings; s.Countdown = 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; App.ApplyTheme(app);
        app.DispatcherUnhandledException += (_, e) => { Check(false, "interface error: " + e.Exception); e.Handled = true; };
        foreach (var (lang, theme) in new[] { ("ar", "Dark"), ("en", "Light") })
        {
            s.Language = lang; s.Theme = theme; Loc.Arabic = lang == "ar"; s.SidebarCollapsed = false; More(false); App.ApplyTheme(app); s.Current = Profile.BuiltIn()[0]; s.UseSystem = true; s.UseWebcam = lang == "ar";
            var w = new MainWindow(); OffScreen(w); w.Show(); Pump(.5);
            Shot(w, $"{lang}-record");
            w.SetSidebarCollapsed(true); Pump(.45); Shot(w, $"{lang}-record-collapsed"); w.SetSidebarCollapsed(false); Pump(.45);
            More(true); w.Height = 1500; w.Go(0); Shot(w, $"{lang}-record-more"); SizeList(w, lang); More(false); w.Height = 780; w.Go(0); w.Notice(Loc.T("Saved: Reels 2026-12-14", "اتحفظ: Reels 2026-12-14"), Ui.Green, (Loc.T("Edit", "تحرير"), () => { }), (Loc.T("Folder", "المجلد"), () => { })); Shot(w, $"{lang}-record-video");
            w.Go(1); Pump(1.2); Shot(w, $"{lang}-library"); w.Go(3); Shot(w, $"{lang}-shots"); w.Go(2); Shot(w, $"{lang}-settings");
            SettingsPage.Section = 1; w.Go(2); Shot(w, $"{lang}-shortcuts"); SettingsPage.Section = 0;
            // A program as the thing to record: the record page shows it and its options, the picker lists it.
            var note = OpenNotepad();
            if (note != null)
            {
                s.AppExe = note.Exe; s.AppName = note.AppName; Session.ChosenWindow = note.Handle; w.Go(0); Pump(1.5); Shot(w, $"{lang}-record-app");
                Check(Session.ChosenApp()?.Window == note.Handle, "the chosen program is found for recording");
                var picker = (Window)Activator.CreateInstance(typeof(SourcePicker), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [w], null)!;
                picker.Owner = null; OffScreen(picker); picker.Show(); Pump(1.5); Shot(picker, $"{lang}-picker"); picker.Close();
                s.AppExe = null; s.AppName = null; w.Go(0);
            }

            var source = Path.Combine(dir, "synthetic.followproj"); var project = RecordingProject.Load(source); var e = new EditorWindow(project); OffScreen(e); e.Show(); Pump(1.5);
            Check(Private<PreviewPlayer>(e, "player").Bitmap != null, "preview shows a picture");
            for (int tab = 0; tab < 6; tab++) { e.GetType().GetField("tab", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(e, tab); Call(e, "Build"); if (tab == 1) { Private<PreviewPlayer>(e, "player").Seek(6.65); Private<Timeline>(e, "line").SelectItem(new TrackItem(TrackKind.Zoom, 0)); } Shot(e, $"{lang}-editor{tab}"); }
            if (lang == "ar") Use(e, project);
            e.Close(); var x = new ExportDialog(w, project, project.Edit.Clone()) { Owner = null }; OffScreen(x); x.Show(); Shot(x, $"{lang}-export"); x.Close();
            s.Current.ShortSide = 720; x = new ExportDialog(w, project, project.Edit.Clone()) { Owner = null }; Check(Private<int>(x, "side") == (project.SeparateCursor ? 720 : Math.Clamp(Math.Min(project.Width, project.Height), 480, 2160)), "export window uses the chosen size"); OffScreen(x); x.Show(); Shot(x, $"{lang}-export-720"); x.Close(); s.Current.ShortSide = 0; w.CloseForRebuild();
        }
        // Pictures of the screen leave the frame out, so it is made visible to them for a moment to see that it is really painted.
        using (var frame = new FrameOverlay { Aspect = new(9, 16), SafeZones = true })
        {
            Check(frame.HideFromRecording(), "Windows keeps the frame out of recordings"); frame.SetCropRectangle(new(200, 160, 270, 480)); frame.Show(); Pump(.3); SetWindowDisplayAffinity(frame.Handle, 0); Pump(.3);
            using var seen = Screenshots.Grab(new(190, 150, 290, 500), false); bool Blue(int x, int y) { var c = seen.GetPixel(x, y); return c is { R: 0, G: 120, B: 215 }; }
            Check(Blue(8, 250) && Blue(282, 250) && Blue(140, 8) && Blue(140, 492) && !Blue(145, 250), "the frame is painted on the screen with an open middle"); frame.Hide();
        }
        CloseNotepad();         app.Shutdown(); Console.WriteLine(failed == 0 ? "UI: ALL PASS" : $"UI: {failed} FAILED"); return failed;
    }

    private static OpenWindow? notepad;
    /// <summary>Notepad with a known text, so pictures of a chosen program show nothing private.</summary>
    public static OpenWindow? OpenNotepad()
    {
        if (notepad != null && WindowList.IsWindow(notepad.Handle)) return notepad;
        // Notepad opens files as tabs of a window that is already open: never touch someone's own Notepad.
        if (System.Diagnostics.Process.GetProcessesByName("Notepad").Length > 0) { Console.WriteLine("Notepad is already open: program tests skipped"); return null; }
        var file = Path.Combine(dir, "Follow Recorder test.txt");
        File.WriteAllText(file, string.Join("\r\n", Enumerable.Range(1, 30).Select(i => $"Line {i}: the quick brown fox jumps over the lazy dog.")));
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{file}\"") { UseShellExecute = true });
        for (int i = 0; i < 50 && notepad == null; i++) { Pump(.2); notepad = WindowList.Open().FirstOrDefault(o => o.Title.Contains("Follow Recorder test")); }
        Check(notepad != null, "Notepad opened for the program tests"); return notepad;
    }
    public static void CloseNotepad() { if (notepad == null) return; try { System.Diagnostics.Process.GetProcessById(WindowList.ProcessOf(notepad.Handle)).CloseMainWindow(); } catch { } notepad = null; NotepadTabs.Forget(dir); }

    /// <summary>A complete recording through the real interface: bar, frame, drawing, stop, editor.</summary>
    public static int RunSession(string folder)
    {
        dir = folder; string recordings = Path.Combine(dir, "session"); if (Directory.Exists(recordings)) Directory.Delete(recordings, true); Directory.CreateDirectory(recordings);
        Settings.Load(); var s = Settings.Now; s.Folder = recordings; s.Countdown = 1; s.Language = "ar"; Loc.Arabic = true; s.UseMicrophone = false; s.UseSystem = true; s.UseWebcam = false; s.OpenEditor = false; s.AutoMp4 = true;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; App.ApplyTheme(app); app.DispatcherUnhandledException += (_, e) => { Check(false, "interface error: " + e.Exception); e.Handled = true; };
        foreach (var mode in new[] { RecordMode.Video, RecordMode.Project })
        {
            s.Current = Profile.BuiltIn()[0]; s.Current.Mode = mode; var w = new MainWindow(); OffScreen(w); w.Show(); RecordingResult? saved = null; string? error = null; w.Session.Saved += r => saved = r; w.Session.Failed += m => error = m; Check(!w.Session.FrameShown, $"{mode}: no frame before recording"); w.Session.Run(Command.Frame); Check(!w.Session.FrameShown, $"{mode}: the shortcut does not bring it early");
            w.Session.Run(Command.Record); for (int i = 0; i < 100 && !Application.Current.Windows.OfType<MiniBar>().Any() && error == null; i++) Pump(.1);
            var bar = Application.Current.Windows.OfType<MiniBar>().FirstOrDefault(); Check(bar != null, $"{mode}: recording bar appears {error}"); if (bar == null) continue;
            Pump(1.2); Check(w.Session.FrameShown, $"{mode}: frame comes with the recording"); Shot(bar, $"minibar-{mode}");
            w.Session.Run(Command.Frame); Pump(.3); Check(!w.Session.FrameShown, $"{mode}: frame off from the bar"); Shot(bar, $"minibar-{mode}-off"); w.Session.Run(Command.Frame); Pump(.3); Check(w.Session.FrameShown, $"{mode}: frame on again");
            w.Session.Run(Command.Zoom); Pump(.8); w.Session.Run(Command.Zoom); Pump(.8);
            if (mode == RecordMode.Video)
                foreach (double seconds in new[] { .5, 1.5 })
                {
                    // A click as the mouse hook reports it, then the width of the recorded area until it is normal again. Half a second is too short to reach the full strength.
                    var r = Private<Recorder>(w.Session, "recorder"); Private<RecorderOptions>(w.Session, "options").ZoomSeconds = seconds; int full = r.CurrentCrop.Width, least = full; double clicked = r.Elapsed, back = 0;
                    Private<InputHooks>(r, "hooks").Clicks.Enqueue(new(clicked, System.Windows.Forms.Cursor.Position, false));
                    while (r.Elapsed < clicked + 4 && back == 0) { Pump(.02); int now = r.CurrentCrop.Width; least = Math.Min(least, now); if (least < full * .8 && now > full * .98) back = r.Elapsed - clicked; }
                    Check(least < full / (seconds < 1 ? 1.35 : 1.55) && back > seconds && back < seconds + 1, $"zoom set to {seconds} s is completely over {back:0.00} s after the click");
                } w.Session.Run(Command.Pause); Pump(.6); w.Session.Run(Command.Pause); Pump(.3); w.Session.Run(Command.Draw); Pump(.8);
            var draw = Application.Current.Windows.OfType<DrawOverlay>().First(); var m = Session.Monitor; double k = VisualTreeHelper.GetDpi(draw).DpiScaleX; var center = System.Windows.Forms.Cursor.Position;
            Private<Canvas>(draw, "canvas").Children.Add(new System.Windows.Shapes.Rectangle { Width = 200, Height = 120, Fill = Brushes.Lime }.With(r => { Canvas.SetLeft(r, (center.X - m.X) / k - 100); Canvas.SetTop(r, (center.Y - m.Y) / k - 60); }));
            Pump(.6); Shot(Application.Current.Windows.OfType<DrawBar>().First(), "drawbar"); draw.Freeze(true); Pump(.6); Check(draw.IsFrozen, $"{mode}: freeze"); w.Session.Run(Command.Screenshot); Pump(.3); draw.Close(); Pump(.5);
            w.Session.Run(Command.Record); for (int i = 0; i < 100 && w.Session.Busy; i++) Pump(.1); Pump(.2);
            Check(saved != null && saved.Duration is > 5 and < 14 && saved.Warning == null, $"{mode}: saved {saved?.Duration:0.00}s {saved?.Details} {saved?.Warning} {error}"); Check(w.IsVisible, "main window is back"); Check(!w.Session.FrameShown, $"{mode}: frame goes with the recording"); if (saved is { IsProject: true }) Check(RecordingProject.Load(saved.Path).Edit.Zooms is [{ } z] && z.End - z.Start is > .6 and < 1.3, "zoom shortcut is on the timeline");
            if (saved is { IsProject: true })
            {
                // 4.0: the finished MP4 appears next to the project by itself.
                string mp4 = Path.Combine(recordings, Path.GetFileNameWithoutExtension(saved.Path) + ".mp4"); var made = Stopwatch.StartNew();
                while (made.Elapsed.TotalSeconds < 120 && (!File.Exists(mp4) || Directory.GetFiles(recordings, "*.exporting.mp4").Length > 0)) Pump(.2);
                Check(File.Exists(mp4), $"automatic MP4 made in {made.Elapsed.TotalSeconds:0.0} s");
                if (File.Exists(mp4))
                {
                    double length = MediaFile.Duration(mp4); var (size, _) = MediaFile.VideoInfo(mp4); var c = s.Current;
                    var want = AutoExport.OptionsFor(RecordingProject.Load(saved.Path), recordings, c.ShortSide, c.Fps, c.Codec, c.Quality);
                    var full = RecordingProject.Load(saved.Path); Check(Math.Abs(length - saved.Duration) < .2 && size == want.SizeFor(full.Width, full.Height), $"automatic MP4 {size.Width}x{size.Height} {length:0.00}s for a {saved.Duration:0.00}s recording, shape {want.Aspect}");
                    Console.WriteLine("mp4 " + mp4);
                    foreach (int side in new[] { 1080, 720 })
                    {
                        string sized = Path.Combine(dir, $"size-{side}.mp4"); var o = want with { Path = sized, ShortSide = side };
                        Exporter.Run(full, full.Edit, o, null, default); var (got, _) = MediaFile.VideoInfo(sized);
                        Check(got == o.SizeFor(full.Width, full.Height) && Math.Min(got.Width, got.Height) == side && Math.Abs(MediaFile.Duration(sized) - saved.Duration) < .2, $"size {side}p gives {got.Width}x{got.Height}");
                    }
                }
            }
            w.CloseForRebuild();
            if (saved != null) Console.WriteLine("file " + saved.Path);
        }
        Check(Directory.GetFiles(Path.Combine(recordings, "Screenshots")).Length == 2, "screenshots taken while recording"); app.Shutdown(); return failed;
    }

    /// <summary>Press the real captions button in the editor, on a wide video with four spoken sentences (five lines). Needs ggml-base.bin in FOLLOWRECORDER_HOME\models.</summary>
    public static int RunCaptions(string source)
    {
        dir = Path.GetDirectoryName(source)!; Settings.Load(); Settings.Now.CaptionModel = "ggml-base.bin"; Settings.Now.CaptionLanguage = "en"; Loc.Arabic = true; Settings.Now.Language = "ar";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; App.ApplyTheme(app); app.DispatcherUnhandledException += (_, x) => { Check(false, "interface error: " + x.Exception); x.Handled = true; };
        var p = RecordingProject.Load(source); p.Edit.Captions.Clear(); var e = new EditorWindow(p); OffScreen(e); e.Show(); Pump(1);
        e.GetType().GetField("tab", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(e, 3); Call(e, "Build"); Pump(.3);
        var make = Find<Button>(e).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "إنشاء الترجمة");
        // Through the dispatcher, like a real click: that is what brings the answer back to this thread.
        void Press() => e.Dispatcher.BeginInvoke(() => make.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));
        bool Busy() => e.GetType().GetField("job", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(e) != null;
        Press(); Pump(.3); Check(Busy(), "button starts the work"); Press(); Pump(.2); for (int i = 0; i < 100 && Busy(); i++) Pump(.1); Check(!Busy() && p.Edit.Captions.Count == 0, "second press stops it");
        Press(); Pump(.2); for (int i = 0; i < 600 && Busy(); i++) Pump(.1); Pump(.3); Check(p.Edit.Captions.Count == 5 && p.Edit.CaptionStyle.Visible, $"button made {p.Edit.Captions.Count} captions"); Private<PreviewPlayer>(e, "player").Seek(3); Pump(1); Shot(e, "captions");
        Call(e, "Step", Private<System.Collections.Generic.Stack<EditState>>(e, "undo"), Private<System.Collections.Generic.Stack<EditState>>(e, "redo")); Check(p.Edit.Captions.Count == 0, "undo removes them"); Call(e, "Step", Private<System.Collections.Generic.Stack<EditState>>(e, "redo"), Private<System.Collections.Generic.Stack<EditState>>(e, "undo")); Check(p.Edit.Captions.Count == 5, "redo brings them back");
        e.Close(); Pump(.3); Check(RecordingProject.Load(source).Edit.Captions.Count == 5, "captions saved with the project"); app.Shutdown(); return failed;
    }

    private static IEnumerable<T> Find<T>(DependencyObject o) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is T t) yield return t; foreach (var x in Find<T>(c)) yield return x; }
    }

    /// <summary>Edit like a person would and check the outcome.</summary>
    private static void Use(EditorWindow e, RecordingProject p)
    {
        var player = Private<PreviewPlayer>(e, "player"); var line = Private<Timeline>(e, "line"); string before = System.Text.Json.JsonSerializer.Serialize(p.Edit);
        player.Seek(8); Pump(.3); Check(Math.Abs(player.Time - 8) < .02, $"seek to 8 s shows {player.Time:0.000}");
        Call(e, "Split"); Pump(.1); Check(p.Edit.Segments.Count == 3, $"split makes 3 parts ({p.Edit.Segments.Count})");
        line.SelectItem(new TrackItem(TrackKind.Segment, 2)); Call(e, "DeleteSelected"); Pump(.1); Check(Math.Abs(new EditList(p.Edit.Segments).Duration - 6) < .05, $"delete leaves {new EditList(p.Edit.Segments).Duration:0.00} s");
        player.Seek(2.5); Pump(.2); player.Play(); var watch = System.Diagnostics.Stopwatch.StartNew(); double min = 99, max = 0; int frames = 0; void Count() { frames++; if (player.Time is > 3.04 and < 4.99) min = -1; max = Math.Max(max, player.Time); }
        player.Frame += Count; Pump(1.5); player.Frame -= Count; double at = player.Time; player.Pause(); Check(min > 0 && at is > 5.6 and < 6.3, $"playing 1.5 s from 2.5 s jumps over the cut (now {at:0.00}, {frames / watch.Elapsed.TotalSeconds:0} pictures/s)");
        player.Seek(7.9); Pump(.2); player.Play(); Pump(.8); Check(!player.Playing, "playback stops at the end");
        Call(e, "AddZoom", 1.0); Check(p.Edit.Zooms.Count == 2, "zoom added"); while (Private<System.Collections.Generic.Stack<EditState>>(e, "undo").Count > 0) Call(e, "Step", Private<System.Collections.Generic.Stack<EditState>>(e, "undo"), Private<System.Collections.Generic.Stack<EditState>>(e, "redo"));
        Check(System.Text.Json.JsonSerializer.Serialize(p.Edit) == before, "undo returns to the start");
    }
}
