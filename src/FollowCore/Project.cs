using System.Text.Json;
using System.Text.Json.Serialization;

namespace FollowCore;

public enum WebcamShape { Circle, Rounded, Square }
public enum CanvasBackground { None, VioletIndigo, OceanTeal, WarmSunset, DarkCarbon, BlurredScreen, PearlLight }
public enum CaptionPreset { Classic, ReelsPop, GlassPill, NeonGlow }

public sealed class StudioCanvasStyle
{
    public CanvasBackground Background { get; set; } = CanvasBackground.None;
    /// <summary>Outer padding around the recording as a fraction of the short side.</summary>
    public double Padding { get; set; } = 0.08;
    /// <summary>Corner radius in pixels at 1080p short side.</summary>
    public double CornerRadius { get; set; } = 18;
    /// <summary>Drop shadow intensity from 0 to 1.</summary>
    public double Shadow { get; set; } = 0.72;
    public StudioCanvasStyle Clone() => (StudioCanvasStyle)MemberwiseClone();
}

public sealed class WatermarkStyle
{
    public bool Visible { get; set; }
    public string? ImagePath { get; set; }
    public double Opacity { get; set; } = 0.75;
    /// <summary>Height as a fraction of the video's short side.</summary>
    public double Size { get; set; } = 0.09;
    /// <summary>Position 0..1 across free margin.</summary>
    public double X { get; set; } = 0.96;
    public double Y { get; set; } = 0.05;
    public WatermarkStyle Clone() => (WatermarkStyle)MemberwiseClone();
}

public sealed class WebcamStyle
{
    public bool Visible { get; set; } = true;
    public WebcamShape Shape { get; set; } = WebcamShape.Circle;
    /// <summary>Diameter / height as a fraction of the video's short side.</summary>
    public double Size { get; set; } = 0.28;
    /// <summary>Centre as a fraction of the free area: 0,0 = top-left corner, 1,1 = bottom-right.</summary>
    public double X { get; set; } = 1;
    public double Y { get; set; } = 1;
    public bool Mirror { get; set; } = true;
    /// <summary>Gently shrink the webcam bubble when zoomed in so it stays out of the way.</summary>
    public bool AutoShrinkOnZoom { get; set; } = true;
    public WebcamStyle Clone() => (WebcamStyle)MemberwiseClone();
}

public sealed class CaptionStyle
{
    public bool Visible { get; set; } = true;
    /// <summary>Text height as a fraction of the video's short side.</summary>
    public double Size { get; set; } = 0.06;
    /// <summary>Vertical centre, 0 = top, 1 = bottom. Null chooses a place the apps do not cover.</summary>
    public double? Y { get; set; }
    /// <summary>Vertical videos: above the buttons of Reels and TikTok. Wide videos: near the bottom, above the shortcut badge.</summary>
    public double PlaceFor(double width, double height) => Y ?? (height > width ? 0.60 : 0.75);
    public string Color { get; set; } = "#FFFFFF";
    public bool Box { get; set; } = true;
    public CaptionPreset Preset { get; set; } = CaptionPreset.ReelsPop;
    public bool HighlightWord { get; set; } = true;
    public string HighlightColor { get; set; } = "#FFD93B";
    public string Font { get; set; } = "IBM Plex Sans Arabic";
    public CaptionStyle Clone() => (CaptionStyle)MemberwiseClone();
}

/// <summary>Every decision made in the editor. The recorded media is never modified.</summary>
public sealed class EditState
{
    public List<Segment> Segments { get; set; } = [];
    public int AspectW { get; set; } = 9;
    public int AspectH { get; set; } = 16;
    public double FrameScale { get; set; } = 1;
    public bool Follow { get; set; } = true;
    public double Smoothness { get; set; } = 1;
    /// <summary>Part of the frame kept free ahead of the mouse.</summary>
    public double EdgeMargin { get; set; } = CameraRig.DefaultMargin;
    /// <summary>Frame movement time (seconds, larger = calmer) the recording was made
    /// with, so preview/export match what was seen live. 0 = project recorded before
    /// 3.2.1, which keeps the old 0.22 s base in the editor.</summary>
    public double FramePanSeconds { get; set; }
    /// <summary>When true, forces pixel-exact 1:1 crop origin snapping while panning in Native mode.</summary>
    public bool CrispPan { get; set; }
    public List<ZoomRegion> Zooms { get; set; } = [];
    public List<BlurRegion> Blurs { get; set; } = [];
    public StudioCanvasStyle Canvas { get; set; } = new();
    public bool ShowCursor { get; set; } = true;
    public bool SmoothCursor { get; set; } = true;
    public double CursorScale { get; set; } = 1.4;
    public bool Halo { get; set; }
    public bool Ripple { get; set; } = true;
    public bool Keys { get; set; }
    public bool TactileKeys { get; set; } = true;
    public WebcamStyle Webcam { get; set; } = new();
    public List<Caption> Captions { get; set; } = [];
    public CaptionStyle CaptionStyle { get; set; } = new();
    public double MicVolume { get; set; } = 1;
    public double SystemVolume { get; set; } = 0.8;
    public bool CleanVoice { get; set; } = true;
    public VoicePreset VoicePreset { get; set; } = VoicePreset.Clean;
    public bool EvenLoudness { get; set; } = true;
    public string? MusicFile { get; set; }
    public double MusicVolume { get; set; } = 0.25;
    public bool MusicDucking { get; set; } = true;
    public WatermarkStyle Watermark { get; set; } = new();
    // 3.5.0 extras. Defaults keep projects saved before them loading
    // unchanged; times are output-main seconds (see EditExtras.cs).
    public List<AnnotationItem> Annotations { get; set; } = [];
    public List<FreezeRegion> Freezes { get; set; } = [];
    public List<VoiceoverTrack> Voiceovers { get; set; } = [];
    public List<AudioPoint> AudioPoints { get; set; } = [];
    public IntroOutroItem Intro { get; set; } = new();
    public IntroOutroItem Outro { get; set; } = new();
    /// <summary>Transition shown at each cut between kept segments.</summary>
    public TransitionKind CutTransition { get; set; } = TransitionKind.None;
    public double CutTransitionSeconds { get; set; } = 0.5;
    public double AudioFadeInSeconds { get; set; }
    public double AudioFadeOutSeconds { get; set; }
    public double MusicFadeInSeconds { get; set; }
    public double MusicFadeOutSeconds { get; set; }

    [JsonIgnore] public AspectRatio Aspect => new(Math.Max(1, AspectW), Math.Max(1, AspectH));

    public EditState Clone()
    {
        // Null-guarded throughout: a project file with explicit nulls (or
        // one saved before a field existed) must not crash undo.
        var copy = (EditState)MemberwiseClone();
        copy.Segments = Segments == null ? [] : [.. Segments];
        copy.Zooms = CloneAll(Zooms, z => z.Clone());
        copy.Blurs = CloneAll(Blurs, b => b.Clone());
        copy.Captions = CloneAll(Captions, c => c.Clone());
        copy.Canvas = Canvas?.Clone() ?? new();
        copy.Webcam = Webcam?.Clone() ?? new();
        copy.CaptionStyle = CaptionStyle?.Clone() ?? new();
        copy.Watermark = Watermark?.Clone() ?? new();
        copy.Annotations = CloneAll(Annotations, a => a.Clone());
        copy.Freezes = CloneAll(Freezes, f => f.Clone());
        copy.Voiceovers = CloneAll(Voiceovers, v => v.Clone());
        copy.AudioPoints = CloneAll(AudioPoints, p => p.Clone());
        copy.Intro = Intro?.Clone() ?? new();
        copy.Outro = Outro?.Clone() ?? new();
        return copy;
    }

    private static List<T> CloneAll<T>(List<T>? list, Func<T, T> clone) where T : class =>
        list == null ? [] : list.Where(item => item != null).Select(clone).ToList();
}

public sealed record CursorShapeInfo(int Id, string File, int HotX, int HotY);

/// <summary>A recording that can be re-framed and edited later. Stored as a folder with project.json.</summary>
public sealed class RecordingProject
{
    public const string FileName = "project.json";
    public const string Extension = ".followproj";

    public int Version { get; set; } = 2;
    public string Name { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    /// <summary>False while recording; a project found on disk with false was interrupted.</summary>
    public bool Complete { get; set; }
    public string ScreenFile { get; set; } = "screen.mp4";
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; } = 30;
    public double Duration { get; set; }
    public string? MicFile { get; set; }
    public string? SystemFile { get; set; }
    public string? WebcamFile { get; set; }
    public string? EventsFile { get; set; } = "events.json";
    /// <summary>False for imported videos, where the cursor is already part of the picture.</summary>
    public bool SeparateCursor { get; set; } = true;
    public List<CursorShapeInfo> CursorShapes { get; set; } = [];
    public EditState Edit { get; set; } = new();

    [JsonIgnore] public string Folder { get; set; } = "";
    [JsonIgnore] public RecordedEvents Events { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new()
    { WriteIndented = true, Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly JsonSerializerOptions Compact = new();

    public string PathOf(string file) => Path.IsPathRooted(file) ? file : Path.Combine(Folder, file);

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        string target = Path.Combine(Folder, FileName), temp = target + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, target, true); // never leaves a half-written project behind
    }

    public void SaveEvents()
    {
        EventsFile ??= "events.json";
        string target = PathOf(EventsFile), temp = target + ".tmp";
        using (var stream = File.Create(temp)) JsonSerializer.Serialize(stream, Events, Compact);
        File.Move(temp, target, true);
    }

    public static RecordingProject Load(string folder)
    {
        var project = JsonSerializer.Deserialize<RecordingProject>(File.ReadAllText(Path.Combine(folder, FileName)), Json)
            ?? throw new InvalidDataException("Empty project file.");
        project.Folder = folder;
        project.Edit ??= new(); // explicit null in the file must not crash the editor
        if (project.EventsFile != null && File.Exists(project.PathOf(project.EventsFile)))
        {
            using var stream = File.OpenRead(project.PathOf(project.EventsFile));
            project.Events = JsonSerializer.Deserialize<RecordedEvents>(stream, Compact) ?? new();
        }
        return project;
    }
}
