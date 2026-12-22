using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using FollowCore;
using FollowRecorder.Engine;

namespace FollowRecorder;

/// <summary>Everything that describes one kind of recording; a preset is a named copy of this.</summary>
sealed class Profile
{
    public string Name { get; set; } = "";
    /// <summary>4.0: Project (lossless master + automatic MP4) for everyone; Video records an MP4 directly (More options).</summary>
    public RecordMode Mode { get; set; } = RecordMode.Project;
    /// <summary>0:0 records the whole monitor without following.</summary>
    public int AspectW { get; set; } = 9;
    public int AspectH { get; set; } = 16;
    /// <summary>4.1: 0 = as on the screen (the default); the Size list also offers 1080 and 720.</summary>
    public int ShortSide { get; set; }
    public int Fps { get; set; } = 60;
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    public int Quality { get; set; } = 2;
    public double FrameScale { get; set; } = 1;
    public bool Cursor { get; set; } = true;
    public double CursorScale { get; set; } = 1.4;
    public bool Halo { get; set; }
    public bool Ripple { get; set; } = true;
    public bool Keys { get; set; }
    public bool AutoZoom { get; set; } = true;
    public double ZoomFactor { get; set; } = 1.6;
    /// <summary>How long a zoom stays after the last click.</summary>
    public double ZoomSeconds { get; set; } = FollowCore.AutoZoom.Seconds;
    /// <summary>Part of the frame kept free ahead of the mouse: the frame starts moving when the mouse enters it.</summary>
    public double EdgeMargin { get; set; } = FollowCore.CameraRig.DefaultMargin;
    /// <summary>Seconds the frame takes to follow the mouse; larger is calmer.
    /// Absent in settings saved before 3.2.1, so existing users get the calmer
    /// 0.38 s default automatically and nothing else changes.</summary>
    public double FramePanSeconds { get; set; } = FollowCore.CameraRig.DefaultPanSeconds;
    public bool SafeZones { get; set; } = true;
    public StudioCanvasStyle Canvas { get; set; } = new();
    public WatermarkStyle Watermark { get; set; } = new();
    public bool SmoothCursor { get; set; } = true;
    public bool TactileKeys { get; set; } = true;
    /// <summary>When true, snaps Native 1:1 crop origin to whole pixels even while panning (sharpest moving text, slight stepping).</summary>
    public bool CrispPan { get; set; }
    [JsonIgnore] public bool WholeScreen => AspectW == 0 || AspectH == 0;
    public Profile Clone(string? name = null)
    {
        var p = (Profile)MemberwiseClone();
        p.Name = name ?? Name;
        p.Canvas = Canvas.Clone();
        p.Watermark = Watermark.Clone();
        return p;
    }

    /// <summary>The preset for detailed tutorials of desktop programs: sharp, large cursor, shortcuts shown.</summary>
    public static string DetailedName => Loc.T("Detailed", "شرح تفصيلي");

    public static List<Profile> BuiltIn() =>
    [
        // 4.1: the look is the same for all of them (exactly as on the screen); they differ in shape and effects.
        new() { Name = "Reels" },
        new() { Name = "YouTube", AspectW = 16, AspectH = 9, SafeZones = false },
        new() { Name = DetailedName, AspectW = 16, AspectH = 9, Keys = true, Halo = true, CursorScale = 1.7, ZoomFactor = 1.8, SafeZones = false }
    ];
}

enum Command { Record, Pause, Zoom, Draw, Screenshot, Frame, Bigger, Smaller, Bookmark }

sealed class Hotkey
{
    public Key Key { get; set; }
    public ModifierKeys Modifiers { get; set; } = ModifierKeys.Control | ModifierKeys.Alt;
    [JsonIgnore] public bool IsSet => Key != Key.None;
    public override string ToString()
    {
        if (!IsSet) return "—";
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl"); if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift"); if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Key switch { Key.OemPlus => "+", Key.OemMinus => "-", >= Key.D0 and <= Key.D9 => ((int)Key - (int)Key.D0).ToString(), _ => Key.ToString() });
        return string.Join(" + ", parts);
    }
}

sealed class Settings
{
    public string Language { get; set; } = Loc.Arabic ? "ar" : "en";
    public string Theme { get; set; } = "Dark";
    public string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Follow Recorder");
    public Profile Current { get; set; } = Profile.BuiltIn()[0];
    public List<Profile> Presets { get; set; } = [];
    public string? Monitor { get; set; }
    /// <summary>Allow GPU (hardware) video encoding; off forces H.264 on the CPU for troubleshooting.</summary>
    public bool AllowHardwareEncoder { get; set; } = true;
    public bool UseMicrophone { get; set; } = true;
    public string? MicrophoneId { get; set; }
    public double MicVolume { get; set; } = 1;
    public bool UseSystem { get; set; }
    public double SystemVolume { get; set; } = 0.8;
    public int SystemOffsetMs { get; set; }
    public bool CleanVoice { get; set; } = true;
    public bool AutoLevel { get; set; } = true;
    public bool UseWebcam { get; set; }
    public string? WebcamLink { get; set; }
    public WebcamStyle Webcam { get; set; } = new();
    public int Countdown { get; set; } = 3;
    public bool OpenEditor { get; set; }
    /// <summary>4.0: make the finished MP4 from each project right after stopping (in the background).</summary>
    public bool AutoMp4 { get; set; } = true;
    /// <summary>Whether "More options" on the Record page was left open.</summary>
    public bool MoreOptionsOpen { get; set; }
    /// <summary>Whether the Aurora Glass sidebar is collapsed to its slim pill.</summary>
    public bool SidebarCollapsed { get; set; }
    /// <summary>Auto-hide the horizontal recording bar into a tiny edge pill when idle.</summary>
    public bool MiniBarAutoHide { get; set; } = true;
    /// <summary>Saved relative position (0..1) of the recording bar on its monitor; null = bottom-center above taskbar.</summary>
    public double? MiniBarX { get; set; }
    public double? MiniBarY { get; set; }
    /// <summary>Typed-text drawing style: 0 free, 1 callout card, 2 big title, 3 numbered step.</summary>
    public int DrawTextMode { get; set; }
    /// <summary>Font size for typed drawing notes.</summary>
    public double DrawTextSize { get; set; } = 38;
    /// <summary>Seconds a big title note stays before fading; 0 keeps it until clicked.</summary>
    public double DrawTitleSeconds { get; set; } = 4;
    /// <summary>Show the frame while recording. It can be switched on and off from the small bar at any time.</summary>
    public bool ShowFrame { get; set; } = true;
    /// <summary>Null records the whole screen; otherwise the program (file name without .exe) whose windows are recorded.</summary>
    public string? AppExe { get; set; }
    public string? AppName { get; set; }
    /// <summary>Only the chosen window and its dialogs, not the program's other windows.</summary>
    public bool AppOnlyWindow { get; set; }
    /// <summary>Record a fixed custom region of the monitor instead of the mouse-follow frame.
    /// An additional source choice only: turning it off returns to the exact follow/program/
    /// whole-screen behaviour saved in the current profile, which is never retuned by this.</summary>
    public bool UseCustomRegion { get; set; }
    /// <summary>Last custom region chosen, in pixels relative to the recorded monitor's
    /// top-left corner; kept even while follow mode is active so it can be re-selected as-is.</summary>
    public CustomRegion? LastRegion { get; set; }
    public HideStyle Hide { get; set; } = HideStyle.Blur;
    public AwayAction Away { get; set; } = AwayAction.Pause;
    public bool HideCursorOutside { get; set; } = true;
    /// <summary>Which version of the program wrote this file; 0 is everything before 1.5.</summary>
    public int Version { get; set; }
    public string CaptionModel { get; set; } = "ggml-large-v3-turbo-q5_0.bin";
    public string CaptionLanguage { get; set; } = "ar";
    public string UiStyle { get; set; } = "Obsidian";
    public Dictionary<Command, Hotkey> Hotkeys { get; set; } = [];

    public static readonly IReadOnlyDictionary<Command, Key> DefaultKeys = new Dictionary<Command, Key>
    {
        [Command.Frame] = Key.F8, [Command.Zoom] = Key.F9, [Command.Record] = Key.F10, [Command.Screenshot] = Key.F11,
        [Command.Pause] = Key.F12, [Command.Draw] = Key.D, [Command.Bigger] = Key.OemPlus, [Command.Smaller] = Key.OemMinus,
        [Command.Bookmark] = Key.M
    };

    private static string FilePath => Path.Combine(AppLog.Folder, "settings-v1.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static Settings Now { get; private set; } = new();

    public static void Load()
    {
        try { if (File.Exists(FilePath)) Now = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new(); }
        catch (Exception e)
        {
            AppLog.Write("Settings could not be read, starting with defaults: " + e.Message);
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
            Now = new();
        }
        Loc.Arabic = Now.Language == "ar"; Now.Repair(); // the repair names presets in the user's language
    }

    private void Repair()
    {
        var c = Current;
        if (Version < 15) { c.Mode = RecordMode.Video; Version = 15; } // since 1.5 a recording is a finished video unless the user chooses otherwise
        if (Version < 16) { if (c.Name.StartsWith("Civil", StringComparison.OrdinalIgnoreCase)) c.Name = Profile.DetailedName; Version = 16; } // 1.6: the program is for any desktop program
        if (c.Name is "Detailed" or "شرح تفصيلي") c.Name = Profile.DetailedName; // the name follows the language
        if (Version < 31)
        {
            // 3.1.0 quality migration, deliberately narrow: only the
            // documented wasteful combination is retuned, once: output larger than
            // the real crop + 60 fps + Best (e.g. square 1440p/60/Best upscaling a
            // 1080x1080 crop, ~170 MB/min). It becomes Native 1:1, 30 fps, Balanced
            // (~20-34 MB/min, sharper). Saved presets and tested values (lead
            // margin, zoom seconds, frame visibility) are never touched, and any
            // other Current profile is left exactly as saved.
            var bounds = (System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == Monitor)
                ?? System.Windows.Forms.Screen.PrimaryScreen)?.Bounds;
            int nativeShort = bounds is { } b && !c.WholeScreen
                ? Math.Min(VideoFormats.NativeOutput(b.Width, b.Height, new AspectRatio(c.AspectW, c.AspectH)).w,
                           VideoFormats.NativeOutput(b.Width, b.Height, new AspectRatio(c.AspectW, c.AspectH)).h)
                : 0;
            bool wasteful = c.ShortSide > 0 && nativeShort > 0 && c.ShortSide > nativeShort && c.Fps >= 60 && c.Quality >= 2;
            bool oldReelsDefault = c.Name == "Reels" && c.AspectW == 9 && c.AspectH == 16 && c.ShortSide == 1080 && c.Fps == 30 && c.Quality == 1;
            if (wasteful)
            {
                AppLog.Write($"3.1.0 quality migration: {c.AspectW}:{c.AspectH} {c.ShortSide}p/{c.Fps}fps/Best upscaled a {nativeShort}px crop; retuned to Native 1:1, 30 fps, Balanced.");
                c.ShortSide = 0; c.Fps = 30; c.Quality = 1; c.Codec = VideoCodec.H264;
            }
            else if (oldReelsDefault)
            {
                AppLog.Write("3.1.0 quality migration: old Reels default 1080p retuned to platform 720p (30 fps, Balanced).");
                c.ShortSide = 720;
            }
            Version = 31;
        }
        if (Version < 32) Version = 32; // 3.2.0: encoder fixes only; no saved profile is retuned
        if (Version < 33) Version = 33; // 3.2.1: calmer frame movement; FramePanSeconds defaults to 0.38, nothing else retuned
        if (Version < 34) Version = 34; // 3.2.2: fidelity calibration raised; saved profiles untouched (Balanced stays Balanced, now 7 Mbit/s square)
        if (Version < 35) Version = 35; // 3.3.0: export Native 1:1, real-time QvS balance, H.264 level, UI & preview polish; saved profiles untouched
        if (Version < 36) Version = 36; // 3.3.1: frame-motion smoothness only; saved profiles untouched
        if (Version < 37)
        {
            // 3.4.0: if the Detailed profile was accidentally upscaling above the real crop
            // (e.g. 1080p on 4:5 FHD), switch it once to Native 1:1 and enable Full Color 4:4:4
            // when FFmpeg is installed. Keep aspect, FPS, calmness, margin, cursor and presets untouched.
            if (c.Name == Profile.DetailedName || c.Name is "Detailed" or "شرح تفصيلي")
            {
                var bounds = (System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == Monitor)
                    ?? System.Windows.Forms.Screen.PrimaryScreen)?.Bounds;
                int nativeShort = bounds is { } b && !c.WholeScreen
                    ? Math.Min(VideoFormats.NativeOutput(b.Width, b.Height, new AspectRatio(c.AspectW, c.AspectH)).w,
                               VideoFormats.NativeOutput(b.Width, b.Height, new AspectRatio(c.AspectW, c.AspectH)).h)
                    : 0;
                if (nativeShort > 0 && c.ShortSide > nativeShort)
                {
                    AppLog.Write($"3.4.0 migration: {c.Name} {c.AspectW}:{c.AspectH} {c.ShortSide}p upscaled a {nativeShort}px crop; switched to Native 1:1.");
                    c.ShortSide = 0;
                }
                if (Ffmpeg444.Available && c.Codec == VideoCodec.H264)
                {
                    AppLog.Write($"3.4.0 migration: {c.Name} switched to Full Color 4:4:4 (FFmpeg available).");
                    c.Codec = VideoCodec.Hevc444;
                }
            }
            Version = 37;
        }
        if (Version < 38) Version = 38; // 3.5.0: custom-region source added (UseCustomRegion/LastRegion default off/null); mouse-follow settings and presets untouched, nothing retuned
        if (Version < 40)
        {
            // 4.0: every recording is a lossless project and the MP4 is made from it automatically, so the
            // user still gets a finished video after stopping. Someone who already recorded projects keeps
            // their editor choice; for everyone else the editor stays optional.
            bool wasVideo = c.Mode == RecordMode.Video;
            c.Mode = RecordMode.Project; foreach (var pr in Presets) pr.Mode = RecordMode.Project;
            if (wasVideo) OpenEditor = false;
            AutoMp4 = true;
            Version = 40;
        }
        if (Version < 41)
        {
            // 4.1: one result, the screen exactly as it is, instead of resolution, quality and
            // codec lists. Every profile starts at it (the Size list can still make it smaller); shape, frames per
            // second, zoom and cursor stay as they were.
            foreach (var pr in Presets.Append(c)) (pr.ShortSide, pr.Codec, pr.Quality, pr.CrispPan) = (0, VideoCodec.H264, 2, false);
            Version = 41;
        }
        c.ZoomSeconds = Math.Clamp(c.ZoomSeconds, 0.5, 6);
        DrawTextMode = Math.Clamp(DrawTextMode, 0, 3);
        DrawTextSize = FollowCore.TextNoteLogic.SnapFontSize(DrawTextSize);
        DrawTitleSeconds = FollowCore.TextNoteLogic.ClampTitleSeconds(DrawTitleSeconds);
        c.EdgeMargin = Math.Clamp(c.EdgeMargin, FollowCore.CameraRig.MinMargin, FollowCore.CameraRig.MaxMargin);
        c.FramePanSeconds = FollowCore.CameraRig.ClampPanSeconds(c.FramePanSeconds);
        c.Fps = Math.Clamp(c.Fps, 15, 60); if (c.ShortSide != 0) c.ShortSide = Math.Clamp(c.ShortSide, 480, 2160); c.FrameScale = Math.Clamp(c.FrameScale, 0.15, 1);
        c.Quality = c.Quality is >= 0 and <= 2 ? c.Quality : 1;
        foreach (var pr in Presets)
        {
            if (pr.ShortSide != 0) pr.ShortSide = Math.Clamp(pr.ShortSide, 480, 2160);
            if (pr.Quality is < 0 or > 2) pr.Quality = 1;
            pr.FramePanSeconds = FollowCore.CameraRig.ClampPanSeconds(pr.FramePanSeconds);
        }
        c.ZoomFactor = Math.Clamp(c.ZoomFactor, 1.1, 4); c.CursorScale = Math.Clamp(c.CursorScale, 0.5, 4); Countdown = Math.Clamp(Countdown, 0, 10);
        if (string.IsNullOrWhiteSpace(Folder)) Folder = new Settings().Folder;
        foreach (var (command, key) in DefaultKeys) if (!Hotkeys.ContainsKey(command)) Hotkeys[command] = new Hotkey { Key = key };
    }

    public void Save()
    {
        try { Directory.CreateDirectory(AppLog.Folder); File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, Json)); File.Move(FilePath + ".tmp", FilePath, true); }
        catch (Exception e) { AppLog.Write("Settings could not be saved: " + e.Message); }
    }
}
