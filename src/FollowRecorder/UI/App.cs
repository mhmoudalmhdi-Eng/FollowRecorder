using System.Windows;
using FollowRecorder.UI;

namespace FollowRecorder;

static class App
{
    /// <summary>The one version number lives in FollowRecorder.csproj (&lt;Version&gt;).</summary>
    public static readonly string Version = typeof(App).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";
    public static MainWindow Window { get; private set; } = null!;

    [STAThread]
    private static int Main(string[] args) => Start(args);

    private static int Start(string[] args)
    {
        // A second start brings the first window to the front and hands over the file it was given.
        using var single = new Mutex(true, "Local\\FollowRecorder.1" + (Environment.GetEnvironmentVariable("FOLLOWRECORDER_HOME") is { Length: > 0 } h ? "." + h.Aggregate(17, (a, c) => unchecked(a * 31 + c)) : ""), out bool first);
        string handover = Path.Combine(AppLog.Folder, "open-request.txt");
        if (!first) { try { File.WriteAllText(handover, string.Join("\n", args)); } catch { } return 0; }
        try { File.Delete(handover); } catch { }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write("CRASH: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Write("Background task: " + e.Exception); e.SetObserved(); };
        AppLog.Write($"Start {Version} on Windows {Environment.OSVersion.Version}"); Settings.Load();
        System.Windows.Forms.Application.EnableVisualStyles();
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose }; ApplyTheme(app);
        app.DispatcherUnhandledException += (_, e) =>
        {
            AppLog.Write("Interface error: " + e.Exception); e.Handled = true;
            if (Window?.Session.Busy == true) return;
            Ui.Message(Window, Loc.T("Something went wrong, but the program is still running.\n\n", "حدثت مشكلة، لكن البرنامج ما زال يعمل.\n\n") + e.Exception.Message, warning: true);
        };
        app.SessionEnding += (_, _) => Window?.Session.Stop();
        Open(app);
        var watch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(0.7) };
        watch.Tick += (_, _) =>
        {
            if (!File.Exists(handover)) return;
            try { var files = File.ReadAllLines(handover); File.Delete(handover); if (Window.Session.Busy) return; Window.Show(); Window.WindowState = WindowState.Normal; Window.Activate(); foreach (var f in files) Window.OpenPath(f); } catch (IOException) { }
        };
        watch.Start(); foreach (var a in args) Window.Dispatcher.InvokeAsync(() => Window.OpenPath(a));
        int code = app.Run(); Settings.Now.Save(); return code;
    }

    internal static void Open(Application app) { Window = new MainWindow(); app.MainWindow = Window; Window.Show(); }

    public static void ApplyTheme(Application app)
    {
        bool dark = Settings.Now.Theme != "Light";
        if (Settings.Now.Theme == "System")
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                dark = (int)(k?.GetValue("AppsUseLightTheme") ?? 0) == 0;
            }
            catch { dark = true; }
        }
        Theme.Set(dark);
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        Ui.Colours(app.Resources);
    }

    /// <summary>Language or theme changed: build the window again with the same place and page.</summary>
    public static void Reopen(int page)
    {
        var app = Application.Current; var old = Window; var mode = app.ShutdownMode; app.ShutdownMode = ShutdownMode.OnExplicitShutdown; ApplyTheme(app);
        Window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = old.Left, Top = old.Top, Width = old.Width, Height = old.Height }; app.MainWindow = Window;
        Window.Show(); Window.Go(page); old.CloseForRebuild(); app.ShutdownMode = mode;
    }
}
