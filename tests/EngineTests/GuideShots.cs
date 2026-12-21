using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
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

/// <summary>Takes the pictures of the user guide from the real windows, using the drawn recording made by docs/guide/demo.py.</summary>
static partial class GuideShots
{
    private static string dir = "";
    private static void Pump(double seconds)
    {
        var frame = new DispatcherFrame(); var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; }; t.Start(); Dispatcher.PushFrame(frame);
    }
    private static void Shot(Window w, string name, bool clear = false)
    {
        Pump(.4); w.UpdateLayout(); var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0); var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
        var b = new RenderTargetBitmap((int)(area.Width * 2), (int)(area.Height * 2), 192, 192, PixelFormats.Pbgra32); var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) { if (!clear) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(32, 32, 32)), null, area); dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None }, null, area); }
        b.Render(v); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(dir, $"shot-{name}.png")); png.Save(f); Console.WriteLine($"{name} {b.PixelWidth}x{b.PixelHeight}");
    }
    private static void Away(Window w) { w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -9000; w.Top = 100; w.ShowInTaskbar = false; }
    private static IEnumerable<T> Find<T>(DependencyObject o) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is T t) yield return t; foreach (var x in Find<T>(c)) yield return x; }
    }
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
    private static T Field<T>(object o, string name) => (T)o.GetType().GetField(name, Hidden)!.GetValue(o)!;

    private static RecordingProject Demo(string folder, string name, string[]? lines = null, double zoomSeconds = AutoZoom.Seconds)
    {
        lines ??= ["أهلًا بكم في درس جديد", "نبدأ برسم محور الطريق", "ثم نحدد بيانات المنحنى", "ونراجع المحطات كلها", "وأخيرًا نحفظ الملف"];
        string f = Path.Combine(folder, name + RecordingProject.Extension); Directory.CreateDirectory(f); File.Copy(Path.Combine(dir, "demo.mp4"), Path.Combine(f, "screen.mp4"), true); File.Copy(Path.Combine(dir, "cam.mp4"), Path.Combine(f, "webcam.mp4"), true);
        using (var wav = new WavWriter(Path.Combine(f, "microphone.wav"), 48000, 1)) wav.Write(MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(Path.Combine(dir, "voice.f32"))).ToArray());
        var p = new RecordingProject { Folder = f, Name = name, Width = 1920, Height = 1080, Duration = 18, MicFile = "microphone.wav", WebcamFile = "webcam.mp4", Complete = true };
        var lib = new CursorLibrary(null, f); lib.IdOf(System.Windows.Forms.Cursors.Arrow.Handle); p.CursorShapes = lib.Shapes;
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "demo.json")));
        foreach (var c in json.RootElement.GetProperty("cursor").EnumerateArray()) p.Events.Cursor.Add(new(c[0].GetDouble(), c[1].GetSingle(), c[2].GetSingle(), 0));
        foreach (var c in json.RootElement.GetProperty("clicks").EnumerateArray()) p.Events.Clicks.Add(new(c[0].GetDouble(), c[1].GetSingle(), c[2].GetSingle(), false));
        p.Events.Keys.Add(new(9.3, "Ctrl + S")); p.Edit.Segments = [new(0, 18)]; p.Edit.Halo = true; p.Edit.Keys = true; p.Edit.Zooms = AutoZoom.FromClicks(p.Events.Clicks.Skip(1).ToList(), 18, 1.6, zoomSeconds);
        p.Edit.Captions = [new() { Start = .6, End = 4.1, Text = lines[0] }, new() { Start = 5.6, End = 7.4, Text = lines[1] }, new() { Start = 7.4, End = 10.6, Text = lines[2] }, new() { Start = 11.1, End = 14, Text = lines[3] }, new() { Start = 14, End = 17.2, Text = lines[4] }];
        p.SaveEvents(); p.Save(); return RecordingProject.Load(f);
    }

    public static int Run(string folder)
    {
        dir = folder; string library = Path.Combine(dir, "library"); if (Directory.Exists(library)) Directory.Delete(library, true); Directory.CreateDirectory(library);
        Settings.Load(); var s = Settings.Now; s.Language = "ar"; s.Theme = "Dark"; Loc.Arabic = true; s.UseMicrophone = true; s.UseSystem = true; s.UseWebcam = false; s.Countdown = 3; s.Current = Profile.BuiltIn()[0]; const string shown = @"D:\Videos\Follow Recorder";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; App.ApplyTheme(app); int failed = 0; app.DispatcherUnhandledException += (_, x) => { Console.WriteLine("FAIL " + x.Exception); failed++; x.Handled = true; };
        var p = Demo(library, "شرح محور الطريق");
        foreach (var (name, w, h) in new[] { ("ريلز", 9, 16), ("يوتيوب", 16, 9) }) Exporter.Run(p, p.Edit, new ExportOptions(Path.Combine(library, $"{p.Name} - {name}.mp4"), new(w, h), 1080, 30, VideoCodec.H264, 2), null, default);

        // Two neutral programs to record: Paint with the drawn road, and Notepad with the steps of the lesson. Nothing of the screen of whoever takes the pictures.
        var (paint, notepad) = DemoPrograms(); if (paint == null || notepad == null) { app.Shutdown(); return 1; }
        s.AppExe = paint.Exe; s.AppName = paint.AppName; s.AppOnlyWindow = false; s.Hide = HideStyle.Blur; s.Away = AwayAction.Pause; Session.ChosenWindow = paint.Handle;
        s.Folder = shown; var main = new MainWindow(); Away(main); main.Height = 900; main.Show(); Pump(2.5); Shot(main, "record");
        var picker = (Window)Activator.CreateInstance(typeof(SourcePicker), Hidden, null, [main], null)!; picker.Owner = null; Away(picker);
        typeof(SourcePicker).GetField("open", Hidden)!.SetValue(picker, new List<OpenWindow> { paint, notepad }); typeof(SourcePicker).GetField("chosenWindow", Hidden)!.SetValue(picker, paint);
        typeof(SourcePicker).GetMethod("Fill", Hidden)!.Invoke(picker, []); picker.Height = 560; picker.Show(); Pump(2.5); Shot(picker, "picker"); picker.Close();
        AppVideo(paint); s.AppExe = null; s.AppName = null;
        main.Height = 1120; main.Go(2); Shot(main, "settings"); s.Folder = library; main.Height = 620; main.Go(1); Pump(2); Shot(main, "library");

        var e = new EditorWindow(p); Away(e); e.Show(); Pump(1.5); var player = Field<PreviewPlayer>(e, "player"); var line = Field<Timeline>(e, "line");
        foreach (var (tab, at, name) in new[] { (0, 7.0, "frame"), (1, 9.8, "zoom"), (3, 9.8, "captions"), (4, 9.6, "look"), (5, 12.0, "sound"), (2, 12.0, "cuts") })
        {
            if (tab == 2) { p.Edit.Segments = [new(0, 4.25), new(5.45, 9.55), new(10.95, 18)]; line.SelectItem(TrackItem.None); }
            e.GetType().GetField("tab", Hidden)!.SetValue(e, tab); if (tab == 1) line.SelectItem(new TrackItem(TrackKind.Zoom, 1 % Math.Max(1, p.Edit.Zooms.Count))); else line.SelectItem(TrackItem.None);
            e.GetType().GetMethod("Build", Hidden)!.Invoke(e, []); player.Seek(at); Pump(.8); Shot(e, "editor-" + name);
        }
        e.Close(); var x = new ExportDialog(main, p, p.Edit.Clone()) { Owner = null }; Away(x); x.Show(); s.Folder = shown; Pump(.3);
        foreach (var t in Find<TextBlock>(x).Where(t => t.Text.Contains(":\\") || t.Text.Contains(":/"))) t.Text = shown; // not the folder of whoever takes the pictures
        Find<System.Windows.Controls.Primitives.ToggleButton>(x).Where(t => t.IsVisible).Skip(1).First().IsChecked = true; Shot(x, "export"); x.Close();

        var bar = new DrawBar(new DrawOverlay(Session.Monitor)); bar.ShowOn(new System.Drawing.Rectangle(-9000, 100, 1920, 1080)); Shot(bar, "drawbar", true); bar.Close();
        // The recording bar needs a running recording: a few seconds in a folder that is removed again.
        string temporary = Path.Combine(dir, "temporary"); Directory.CreateDirectory(temporary); s.Folder = temporary; s.Countdown = 0; s.OpenEditor = false; s.UseMicrophone = false; bool done = false; main.Session.Saved += _ => done = true; main.Session.Failed += m => { Console.WriteLine("FAIL " + m); failed++; done = true; };
        main.Session.Run(Command.Record); for (int i = 0; i < 80 && !app.Windows.OfType<MiniBar>().Any() && !done; i++) Pump(.1); Pump(2.3); if (app.Windows.OfType<MiniBar>().FirstOrDefault() is { } mini) Shot(mini, "minibar", true);
        main.Session.Run(Command.Record); for (int i = 0; i < 100 && !done; i++) Pump(.1); Pump(.5); Directory.Delete(temporary, true); main.CloseForRebuild();
        foreach (var w in new[] { paint, notepad }) try { System.Diagnostics.Process.GetProcessById(WindowList.ProcessOf(w.Handle)).CloseMainWindow(); } catch { }
        NotepadTabs.Forget(dir);
        app.Shutdown(); return failed;
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    private static void ToTop(IntPtr h) { SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x13); SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, 0x13); }

    private static (OpenWindow? Paint, OpenWindow? Notepad) DemoPrograms()
    {
        if (System.Diagnostics.Process.GetProcessesByName("mspaint").Length > 0 || System.Diagnostics.Process.GetProcessesByName("Notepad").Length > 0)
        { Console.WriteLine("FAIL close Paint and Notepad first: the pictures use them"); return (null, null); }
        var picture = Path.Combine(dir, "طريق.png"); File.Copy(Path.Combine(dir, "demo.png"), picture, true);
        var text = Path.Combine(dir, "خطوات الدرس.txt");
        File.WriteAllText(text, "خطوات الدرس\r\n\r\n1. رسم محور الطريق\r\n2. تحديد بيانات المنحنى\r\n3. مراجعة المحطات\r\n4. حفظ الملف\r\n", new System.Text.UTF8Encoding(true));
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mspaint.exe", $"\"{picture}\"") { UseShellExecute = true });
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{text}\"") { UseShellExecute = true });
        OpenWindow? paint = null, notepad = null;
        for (int i = 0; i < 60 && (paint == null || notepad == null); i++)
        {
            Pump(.25); var open = WindowList.Open();
            paint ??= open.FirstOrDefault(o => o.Exe.Equals("mspaint", StringComparison.OrdinalIgnoreCase)); notepad ??= open.FirstOrDefault(o => o.Title.Contains("خطوات الدرس"));
        }
        if (paint == null || notepad == null) { Console.WriteLine("FAIL Paint or Notepad did not open"); return (paint, notepad); }
        var m = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        ShowWindow(paint.Handle, 3); ToTop(paint.Handle); Pump(.8);
        SetWindowPos(notepad.Handle, IntPtr.Zero, m.X + 1080, m.Y + 470, 720, 430, 0x40); ToTop(notepad.Handle); Pump(1.5);
        return (WindowList.Open().First(o => o.Handle == paint.Handle), WindowList.Open().First(o => o.Handle == notepad.Handle));
    }

    /// <summary>A few seconds of Paint with Notepad on top: in the video Notepad is blurred.</summary>
    private static void AppVideo(OpenWindow paint)
    {
        var m = System.Windows.Forms.Screen.PrimaryScreen!.Bounds; string target = Path.Combine(dir, "app-video.mp4"); File.Delete(target);
        var (w, h) = VideoFormats.FullScreenOutput(m.Width, m.Height, 1080);
        using (var rec = new Recorder(new RecorderOptions
        {
            Target = target, Monitor = m, Aspect = new(m.Width, m.Height), Output = new System.Drawing.Size(w, h), Follow = false, UseMicrophone = false, UseSystem = false, Cursor = false,
            App = new AppSource(paint.Exe, paint.AppName, paint.Handle, false), Hide = HideStyle.Blur
        }))
        {
            rec.Prepare(); using var stop = new CancellationTokenSource(); var run = Task.Run(() => rec.Run(stop.Token)); Pump(2.5); stop.Cancel(); run.Wait();
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ffmpeg", $"-v error -y -ss 1.5 -i \"{target}\" -frames:v 1 \"{Path.Combine(dir, "shot-app-video.png")}\"") { UseShellExecute = false })!.WaitForExit();
        File.Delete(target); Console.WriteLine("app-video " + File.Exists(Path.Combine(dir, "shot-app-video.png")));
    }
}
