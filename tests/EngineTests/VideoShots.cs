using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using FollowCore;
using FollowRecorder;
using FollowRecorder.Engine;
using FollowRecorder.UI;
using Path = System.IO.Path;
using Session = FollowRecorder.UI.Session;

namespace EngineTests;

/// <summary>The English windows for the tutorial video, with the place of every label so that the video can point at it.</summary>
static partial class GuideShots
{
    private static readonly Dictionary<string, List<object>> places = [];

    private static void Snap(Window w, string name, bool clear = false, bool wait = true, bool content = false)
    {
        if (wait) Pump(.4); w.UpdateLayout(); var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0); var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
        var b = new RenderTargetBitmap((int)(area.Width * 2), (int)(area.Height * 2), 192, 192, PixelFormats.Pbgra32); var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) { if (!clear) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(32, 32, 32)), null, area); }
        b.Render(v); b.Render(content && w.Content is Visual inside ? inside : root); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(Path.Combine(dir, name + ".png"))) png.Save(f);
        if (!wait) return;
        var list = places[name] = [];
        foreach (var t in Find<FrameworkElement>(root).Where(t => t.IsVisible && t is TextBlock or Button or TextBox or Timeline or System.Windows.Controls.Primitives.ToggleButton or Slider or ProgressBar))
        {
            var p = t.TransformToAncestor(root).TransformBounds(new Rect(0, 0, t.ActualWidth, t.ActualHeight)); string text = t is TextBlock x ? x.Text : t is TextBox y ? y.Text : t is Button ? System.Windows.Automation.AutomationProperties.GetName(t) : "";
            list.Add(new { kind = t is TextBlock ? "text" : t.GetType().Name, text, x = p.X * 2, y = p.Y * 2, w = p.Width * 2, h = p.Height * 2 });
        }
        Console.WriteLine($"{name} {b.PixelWidth}x{b.PixelHeight}");
    }

    private static void Press(DependencyObject w, string name) => Application.Current.Dispatcher.BeginInvoke(() => Find<Button>(w).First(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b) == name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));

    public static int RunVideo(string folder)
    {
        dir = folder; string library = Path.Combine(dir, "library"); if (Directory.Exists(library)) Directory.Delete(library, true); Directory.CreateDirectory(library);
        Settings.Load(); var s = Settings.Now; s.Language = "en"; s.Theme = "Dark"; Loc.Arabic = false; s.UseMicrophone = true; s.UseSystem = true; s.UseWebcam = false; s.Countdown = 3; s.CaptionLanguage = "en"; s.Current = Profile.BuiltIn()[1]; const string shown = @"D:\Videos\Follow Recorder";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; App.ApplyTheme(app); int failed = 0; app.DispatcherUnhandledException += (_, x) => { Console.WriteLine("FAIL " + x.Exception); failed++; x.Handled = true; };
        var p = Demo(library, "Road lesson", ["Welcome to a new lesson", "First, draw the road", "Then check the curve data", "Review all the stations", "Finally, save the drawing"]);

        s.Folder = shown; var main = new MainWindow(); Away(main); main.Height = 800; main.Show(); Pump(.6); Snap(main, "record-a"); s.Current = Profile.BuiltIn()[0]; main.Go(0); Snap(main, "record-b");
        Settings.Now.MoreOptionsOpen = true; main.Height = 1000; main.Go(0); Snap(main, "more-a"); s.Current.Mode = RecordMode.Project; main.Go(0); Snap(main, "more-b"); s.Current.Mode = RecordMode.Video; Settings.Now.MoreOptionsOpen = false;
        main.Height = 800; main.Go(2); Pump(.3); foreach (var v in Find<ScrollViewer>(main)) v.ScrollToEnd(); Snap(main, "settings");

        var e = new EditorWindow(p); Away(e); e.Show(); Pump(1.5); var player = Field<PreviewPlayer>(e, "player"); var line = Field<Timeline>(e, "line");
        void Tab(int tab) { e.GetType().GetField("tab", Hidden)!.SetValue(e, tab); e.GetType().GetMethod("Build", Hidden)!.Invoke(e, []); }
        void Shape(int w, int h) { var m = e.GetType().GetMethod("Do", Hidden)!; var args = m.GetParameters().Select(q => q.HasDefaultValue ? q.DefaultValue : null).ToArray(); args[0] = (Action<EditState>)(x => (x.AspectW, x.AspectH) = (w, h)); m.Invoke(e, args); Pump(.3); }
        void Play(string name, double from, double to) { Directory.CreateDirectory(Path.Combine(dir, name)); int n = 0; for (double t = from; t < to; t += 1 / 15.0) { player.Seek(t); Pump(.09); Snap(e, Path.Combine(name, $"{n++:000}"), wait: false); } Console.WriteLine($"{name}: {n} pictures"); }
        Tab(0); player.Seek(12.2); Pump(.5); player.Seek(5.6); Pump(.6); Snap(e, "editor-frame"); Play("play-frame", 5.6, 12.2);
        Shape(16, 9); Tab(0); player.Seek(9.01); Pump(.8); Snap(e, "editor-wide");
        Shape(9, 16); Tab(1); line.SelectItem(new TrackItem(TrackKind.Zoom, 0)); player.Seek(5.4); Pump(.8); Snap(e, "editor-zoom"); Play("play-zoom", 5.4, 10.4);
        line.SelectItem(TrackItem.None); Tab(2); player.Seek(3); Pump(.6); Snap(e, "cuts-a"); Press(e, "Remove pauses"); Pump(.6); Snap(e, "cuts-b");
        Tab(3); player.Seek(6.5); Pump(.6); Snap(e, "captions"); Tab(4); player.Seek(9.6); Pump(.6); Snap(e, "look"); Tab(5); Pump(.4); Snap(e, "sound"); e.Close();

        void Hide(Window w) { foreach (var t in Find<TextBlock>(w).Where(t => t.Text.Contains(":\\") || t.Text.Contains(":/"))) t.Text = shown; }
        s.Folder = library; var x = new ExportDialog(main, p, p.Edit.Clone()) { Owner = null }; Away(x); x.Show(); Pump(.4); Hide(x); Snap(x, "export-a"); Find<System.Windows.Controls.Primitives.ToggleButton>(x).Where(t => t.IsVisible).Skip(1).First().IsChecked = true; Snap(x, "export-b");
        Directory.CreateDirectory(Path.Combine(dir, "exporting")); Press(x, "Export"); int shots = 0; for (int i = 0; i < 300 && Directory.GetFiles(library, "*16x9*").Length + shots < 400; i++) { Pump(.12); Hide(x); Snap(x, Path.Combine("exporting", $"{shots++:000}"), wait: false); if (Find<TextBlock>(x).Any(t => t.Text.StartsWith("Done in"))) break; }
        Console.WriteLine($"exporting: {shots} pictures"); Snap(x, "export-c", content: true); x.Close(); // the root stays empty in a picture after the window has shrunk
        main.Height = 620; main.Go(1); Pump(2); Snap(main, "library-page");

        var bar = new DrawBar(new DrawOverlay(Session.Monitor)); bar.ShowOn(new System.Drawing.Rectangle(-9000, 100, 1920, 1080)); Snap(bar, "drawbar", true); bar.Close();
        // Real drawing code, without taking over the screen of whoever makes the video.
        var overlay = new DrawOverlay(Session.Monitor); var canvas = new Canvas { Width = 1920, Height = 1080 }; var type = overlay.GetType(); Directory.CreateDirectory(Path.Combine(dir, "draw")); int d = 0;
        void Stroke(Shape shape, Point a, Point b)
        {
            shape.Stroke = new SolidColorBrush(overlay.Ink); shape.StrokeThickness = 7; shape.StrokeLineJoin = PenLineJoin.Round; canvas.Children.Add(shape); type.GetField("start", Hidden)!.SetValue(overlay, a); type.GetField("current", Hidden)!.SetValue(overlay, shape);
            for (int i = 1; i <= 18; i++)
            {
                double f = i / 18.0; f = f * f * (3 - 2 * f); type.GetMethod("Move", Hidden)!.Invoke(overlay, [a + (b - a) * f]); canvas.Measure(new Size(1920, 1080)); canvas.Arrange(new Rect(0, 0, 1920, 1080)); canvas.UpdateLayout();
                var image = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32); image.Render(canvas); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image)); using var f2 = File.Create(Path.Combine(dir, "draw", $"{d++:000}.png")); png.Save(f2);
            }
        }
        Stroke(new Rectangle { RadiusX = 4, RadiusY = 4 }, new(1290, 170), new(1600, 330)); Stroke(new System.Windows.Shapes.Path { Fill = new SolidColorBrush(overlay.Ink) }, new(1000, 760), new(1225, 440));

        string temporary = Path.Combine(dir, "temporary"); Directory.CreateDirectory(temporary); s.Folder = temporary; s.Countdown = 0; s.OpenEditor = false; s.UseMicrophone = false; bool done = false; main.Session.Saved += _ => done = true; main.Session.Failed += m => { Console.WriteLine("FAIL " + m); failed++; done = true; };
        main.Session.Run(Command.Record); for (int i = 0; i < 80 && !app.Windows.OfType<MiniBar>().Any() && !done; i++) Pump(.1);
        Directory.CreateDirectory(Path.Combine(dir, "bar")); if (app.Windows.OfType<MiniBar>().FirstOrDefault() is { } mini) { for (int i = 0; i < 60; i++) { Pump(.2); Snap(mini, Path.Combine("bar", $"{i:000}"), true, false); } Snap(mini, "minibar", true); }
        main.Session.Run(Command.Record); for (int i = 0; i < 100 && !done; i++) Pump(.1); Pump(.5); Directory.Delete(temporary, true); main.CloseForRebuild(); app.Shutdown();
        File.WriteAllText(Path.Combine(dir, "places.json"), JsonSerializer.Serialize(places)); return failed;
    }
}
