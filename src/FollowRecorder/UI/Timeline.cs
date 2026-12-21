using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FollowCore;

namespace FollowRecorder.UI;

enum TrackKind { None, Segment, Zoom, Caption, Blur, Annotation, Freeze, AudioPoint }
readonly record struct TrackItem(TrackKind Kind, int Index) { public static readonly TrackItem None = new(TrackKind.None, -1); }

/// <summary>
/// Pro multi-track timeline: Track headers on the left, time running left-to-right.
/// Supports cuts, speed badges, click markers, bookmarks, zooms, captions, timed
/// privacy blurs, annotations, freeze-frame markers and volume keyframes. The axis
/// is recording (source) time; annotations and volume points live in output-main
/// time and are mapped onto the axis through the edit list (cuts + freezes).
/// </summary>
sealed class Timeline : FrameworkElement
{
    private const double HeaderWidth = 108, Ruler = 24, Strip = 58, Lane = 24, Gap = 5, VolLane = 36;
    // Lanes: 0 zoom, 1 captions, 2 blur/music, 3 annotations, then the volume keyframe lane.
    public const double TotalHeight = Ruler + Strip + Gap + (Lane + Gap) * 4 + VolLane + 8;

    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Pen Line = Pen(0x40, 0x4B, 0x60, 1);
    private static readonly Pen Select = Pen(0xFF, 0xFF, 0xFF, 2);
    private static readonly Pen Head = Pen(0xF4, 0x3F, 0x5E, 2);

    private static readonly Brush Back = Ui.Frozen(0x0F, 0x13, 0x1D);
    private static readonly Brush HeaderBg = Ui.Frozen(0x14, 0x19, 0x26);
    private static readonly Brush Track = Ui.Frozen(0x18, 0x1F, 0x2E);
    private static readonly Brush Kept = Ui.Frozen(0x1E, 0x3A, 0x6E);
    private static readonly Brush Wave = Ui.Frozen(0x38, 0xBD, 0xF8);
    private static readonly Brush Cut = Ui.Frozen(0x47, 0x55, 0x69);
    private static readonly Brush ZoomFill = Ui.Frozen(0x7C, 0x3A, 0xED);
    private static readonly Brush TextFill = Ui.Frozen(0x0D, 0x94, 0x88);
    private static readonly Brush BlurFill = Ui.Frozen(0xD9, 0x77, 0x06);
    private static readonly Brush ClickDot = Ui.Frozen(0xFB, 0xBF, 0x24);
    private static readonly Brush BookmarkPin = Ui.Frozen(0xF4, 0x3F, 0x5E);
    private static readonly Brush Dim = Ui.Frozen(0x94, 0xA3, 0xB8);

    private static Pen Pen(byte r, byte g, byte b, double w) { var p = new Pen(Ui.Frozen(r, g, b), w); p.Freeze(); return p; }

    public double Duration { get; init; }
    public EditState Edit { get; private set; } = new();
    /// <summary>Loudest sample of every 10 ms.</summary>
    public float[] Peaks { get; set; } = [];
    public IReadOnlyList<ClickSample> Clicks { get; set; } = [];
    public IReadOnlyList<BookmarkSample> Bookmarks { get; set; } = [];
    public TrackItem Selected { get; private set; } = TrackItem.None;
    public double Playhead { get; private set; }
    public event Action<double>? Seek;
    public event Action? SelectionChanged;
    public event Action<Action<EditState>, string>? Change;
    public event Action<double>? AddZoom;
    public event Action<int>? EditCaption;
    /// <summary>Raised when a block drag ends, so panels can refresh their numbers.</summary>
    public event Action? DragEnded;

    private double start, scale = -1; // seconds at left edge of track area, pixels per second
    private enum DragMode { None, Seek, Left, Right, Move, Pan }
    private DragMode drag; private double grabTime, grabStart, grabEnd; private int dragId; private Point grabPoint;
    private EditList map = new([]); // source <-> output-main mapping (cuts + freezes)
    private double grabOutStart, grabOutEnd; // annotation timing at grab, in output-main seconds

    public Timeline()
    {
        Height = TotalHeight; ClipToBounds = true; FlowDirection = FlowDirection.LeftToRight;
        Focusable = true; FocusVisualStyle = null;
        SizeChanged += (_, _) => Limit();
    }

    private double TrackWidth => Math.Max(40, ActualWidth - HeaderWidth);
    private double Fit => Duration > 0 && TrackWidth > 20 ? (TrackWidth - 20) / Duration : 50;

    private void Limit()
    {
        scale = Math.Clamp(scale < 0 ? Fit : scale, Fit, Math.Max(Fit, 420));
        start = Math.Clamp(start, -10 / scale, Math.Max(-10 / scale, Duration - (TrackWidth - 10) / scale));
        InvalidateVisual();
    }

    private double X(double t) => HeaderWidth + (t - start) * scale;
    private double T(double x) => Math.Clamp(start + (x - HeaderWidth) / scale, 0, Duration);

    public void Show(EditState state)
    {
        Edit = state;
        map = new EditList(state.Segments, state.Freezes);
        int count = Selected.Kind switch
        {
            TrackKind.Segment => state.Segments.Count,
            TrackKind.Zoom => state.Zooms.Count,
            TrackKind.Caption => state.Captions.Count,
            TrackKind.Blur => state.Blurs.Count,
            TrackKind.Annotation => state.Annotations.Count,
            TrackKind.Freeze => state.Freezes.Count,
            TrackKind.AudioPoint => state.AudioPoints.Count,
            _ => 0
        };
        if (Selected.Kind != TrackKind.None && Selected.Index >= count) SelectItem(TrackItem.None);
        InvalidateVisual();
    }

    public void SelectItem(TrackItem item)
    {
        if (item == Selected) return;
        Selected = item;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void MoveHead(double t, bool keepVisible)
    {
        Playhead = t;
        double x = X(t);
        if (keepVisible && drag == DragMode.None && (x > ActualWidth - 30 || x < HeaderWidth))
        {
            start = t - 40 / scale;
            Limit();
        }
        InvalidateVisual();
    }

    public void ZoomBy(double factor, double? atX = null)
    {
        double x = Math.Max(HeaderWidth, atX ?? X(Playhead));
        double t = start + (x - HeaderWidth) / scale;
        scale = Math.Clamp(scale * factor, Fit, Math.Max(Fit, 420));
        start = t - (x - HeaderWidth) / scale;
        Limit();
    }

    // ---- drawing ---------------------------------------------------------------------------------------------

    private static double LaneY(int lane) => Ruler + Strip + Gap + lane * (Lane + Gap);
    private static double VolY => LaneY(4);
    /// <summary>Volume 0..2 mapped onto the volume lane (1 = the dashed middle line).</summary>
    private static double VolPointY(double volume) => VolY + VolLane - 4 - Math.Clamp(volume, 0, 2) / 2 * (VolLane - 8);
    private static double VolumeAtY(double y) => Math.Clamp((VolY + VolLane - 4 - y) / (VolLane - 8) * 2, 0, 2);

    private FormattedText Words(string s, double size, Brush brush, double max, FlowDirection? forcedFlow = null) =>
        new(s, CultureInfo.CurrentUICulture, forcedFlow ?? (Engine.Compositor.IsRightToLeft(s) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight),
            Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(1, max), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        dc.DrawRectangle(Back, null, new Rect(0, 0, w, ActualHeight));
        if (w < HeaderWidth + 20 || Duration <= 0) return;
        if (scale < 0) Limit();

        // Clip track area to the right of HeaderWidth
        dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth, 0, Math.Max(1, w - HeaderWidth), ActualHeight)));

        double step = new[] { .1, .5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 }.First(s => s * scale >= 74 || s == 3600);
        for (double t = Math.Max(0, Math.Floor(start / step) * step); t <= Math.Min(Duration, start + TrackWidth / scale); t += step)
        {
            double tx = X(t);
            dc.DrawLine(Line, new Point(tx, 15), new Point(tx, Ruler - 2));
            dc.DrawText(Words(Ui.Time(t + 1e-6, step < 1), 10.5, Dim, 70, FlowDirection.LeftToRight), new Point(tx + 4, 3));
        }

        double left = Math.Max(HeaderWidth, X(0)), right = Math.Min(w, X(Duration));
        if (right > left)
        {
            dc.DrawRectangle(Track, null, new Rect(left, Ruler, right - left, Strip));
            for (int i = 0; i < 4; i++) dc.DrawRectangle(Track, null, new Rect(left, LaneY(i), right - left, Lane));
            dc.DrawRectangle(Track, null, new Rect(left, VolY, right - left, VolLane));

            for (int i = 0; i < Edit.Segments.Count; i++)
            {
                var s = Edit.Segments[i];
                double a = X(s.Start), b = X(s.End);
                if (b < HeaderWidth || a > w) continue;
                var segRect = new Rect(a + .5, Ruler + 1, Math.Max(2, b - a - 1), Strip - 2);
                dc.DrawRoundedRectangle(Kept, Selected == new TrackItem(TrackKind.Segment, i) ? Select : null, segRect, 6, 6);
                if (Math.Abs(s.EffectiveSpeed - 1.0) > 0.05 && segRect.Width > 32)
                    dc.DrawText(Words($"{s.EffectiveSpeed:0.#}x", 10.5, ClickDot, 40, FlowDirection.LeftToRight), new Point(a + 6, Ruler + 4));
            }

            DrawWave(dc, left, right);

            // Click markers on top of Track 1
            foreach (var click in Clicks)
            {
                double cx = X(click.T);
                if (cx < left || cx > right) continue;
                dc.DrawEllipse(ClickDot, null, new Point(cx, Ruler + 7), 2.5, 2.5);
            }
            // Bookmark pins
            foreach (var bm in Bookmarks)
            {
                double bx = X(bm.T);
                if (bx < left || bx > right) continue;
                dc.DrawLine(new Pen(BookmarkPin, 1.5), new Point(bx, Ruler), new Point(bx, Ruler + Strip));
                dc.DrawEllipse(BookmarkPin, null, new Point(bx, Ruler + 4), 4, 4);
            }

            if (Edit.Zooms.Count == 0)
                dc.DrawText(Words(Loc.T("Double-click to add a zoom", "انقر نقرًا مزدوجًا لإضافة تكبير"), 11, Dim, 260), new Point(Math.Max(HeaderWidth + 8, left + 8), LaneY(0) + 4));
            for (int i = 0; i < Edit.Zooms.Count; i++)
                Block(dc, i, TrackKind.Zoom, 0, Edit.Zooms[i].Start, Edit.Zooms[i].End, ZoomFill, $"×{Edit.Zooms[i].Factor:0.0}" + (Edit.Zooms[i].FocusX != null ? " 📌" : ""));

            for (int i = 0; i < Edit.Captions.Count; i++)
                Block(dc, i, TrackKind.Caption, 1, Edit.Captions[i].Start, Edit.Captions[i].End, TextFill, Edit.Captions[i].Text);

            if (Edit.Blurs.Count == 0 && string.IsNullOrEmpty(Edit.MusicFile))
                dc.DrawText(Words(Loc.T("Timed blur & music track", "التمويه المؤقت والموسيقى"), 10.5, Dim, 260), new Point(Math.Max(HeaderWidth + 8, left + 8), LaneY(2) + 4));
            for (int i = 0; i < Edit.Blurs.Count; i++)
                Block(dc, i, TrackKind.Blur, 2, Edit.Blurs[i].Start, Edit.Blurs[i].End, BlurFill, Loc.T("Blur", "تمويه"));

            // Freeze frames: an ice-blue flag on the video strip at the held source moment.
            var freezeBrush = Theme.Current.WaveCyanBrush;
            for (int i = 0; i < Edit.Freezes.Count; i++)
            {
                var f = Edit.Freezes[i]; double fx = X(f.SourceTime);
                if (fx < HeaderWidth - 30 || fx > w) continue;
                bool on = Selected == new TrackItem(TrackKind.Freeze, i);
                dc.DrawLine(new Pen(freezeBrush, on ? 3 : 2), new Point(fx, Ruler), new Point(fx, Ruler + Strip));
                string label = $"❄ +{f.EffectiveDuration:0.#}s";
                var words = Words(label, 10.5, Theme.Current.TextPrimaryBrush, 64, FlowDirection.LeftToRight);
                double fw = Math.Min(64, words.Width + 10);
                var flag = new Rect(Math.Min(fx, w - fw), Ruler + 2, fw, 16);
                dc.DrawRoundedRectangle(Theme.Current.BrushOf(Theme.Current.WaveCyan, on ? 0.85 : 0.55), on ? Select : null, flag, 4, 4);
                dc.PushClip(new RectangleGeometry(flag));
                dc.DrawText(words, new Point(flag.X + 5, Ruler + 3.5));
                dc.Pop();
            }

            if (Edit.Annotations.Count == 0)
                dc.DrawText(Words(Loc.T("Arrows, boxes and notes", "أسهم ومربعات وملاحظات"), 10.5, Dim, 260), new Point(Math.Max(HeaderWidth + 8, left + 8), LaneY(3) + 4));
            for (int i = 0; i < Edit.Annotations.Count; i++)
            {
                var a = Edit.Annotations[i]; var (from, to) = RangeOf(new TrackItem(TrackKind.Annotation, i));
                string text = a.Kind == AnnotationKind.StepBadge ? $"#{a.StepNumber}"
                    : !string.IsNullOrWhiteSpace(a.Text) ? a.Text!
                    : a.Kind.ToString();
                Block(dc, i, TrackKind.Annotation, 3, from, to, Theme.Current.GoldBrush, text, Theme.Current.GoldTextBrush);
            }

            DrawVolume(dc, left, right);
        }

        double px = X(Playhead);
        if (px >= HeaderWidth - 8 && px <= w + 8)
        {
            dc.DrawLine(Head, new Point(px, 12), new Point(px, ActualHeight));
            dc.DrawGeometry(Head.Brush, null, new PathGeometry([new PathFigure(new Point(px - 6, 2), [new LineSegment(new Point(px + 6, 2), false), new LineSegment(new Point(px, 13), false)], true)]));
        }
        dc.Pop();

        // Draw Track Headers on the left
        dc.DrawRectangle(HeaderBg, null, new Rect(0, 0, HeaderWidth, ActualHeight));
        dc.DrawLine(Line, new Point(HeaderWidth, 0), new Point(HeaderWidth, ActualHeight));

        void DrawHeader(double y, double h, string label, Brush dotBrush)
        {
            dc.DrawEllipse(dotBrush, null, new Point(14, y + h / 2), 4, 4);
            dc.DrawText(Words(label, 11.5, Dim, HeaderWidth - 26), new Point(24, y + (h - 15) / 2));
        }
        DrawHeader(Ruler, Strip, Loc.T("Video & Audio", "الفيديو والصوت"), Wave);
        DrawHeader(LaneY(0), Lane, Loc.T("Zoom", "التكبير"), ZoomFill);
        DrawHeader(LaneY(1), Lane, Loc.T("Captions", "الترجمة"), TextFill);
        DrawHeader(LaneY(2), Lane, Loc.T("Blur / Audio", "تمويه وموسيقى"), BlurFill);
        DrawHeader(LaneY(3), Lane, Loc.T("Annotations", "التعليقات"), Theme.Current.GoldBrush);
        DrawHeader(VolY, VolLane, Loc.T("Volume", "مستوى الصوت"), Theme.Current.SuccessBrush);
    }

    private void DrawWave(DrawingContext dc, double left, double right)
    {
        if (Peaks.Length == 0) return;
        double middle = Ruler + Strip / 2, half = Strip / 2 - 7;
        var kept = new StreamGeometry(); var removed = new StreamGeometry();
        using (var k = kept.Open()) using (var r = removed.Open())
            for (double x = Math.Floor(left); x < right; x += 2)
            {
                double t = start + (x - HeaderWidth) / scale;
                int a = (int)(t * 100), b = Math.Max(a + 1, (int)((t + 2 / scale) * 100));
                float p = 0; for (int i = Math.Max(0, a); i < b && i < Peaks.Length; i++) p = Math.Max(p, Peaks[i]);
                double h = Math.Max(.7, half * Math.Pow(Math.Min(1, p), .6));
                bool inside = false; foreach (var s in Edit.Segments) if (t >= s.Start && t < s.End) { inside = true; break; }
                var c = inside ? k : r; c.BeginFigure(new Point(x + .5, middle - h), false, false); c.LineTo(new Point(x + .5, middle + h), true, false);
            }
        kept.Freeze(); removed.Freeze();
        dc.DrawGeometry(null, new Pen(Wave, 1.3), kept);
        dc.DrawGeometry(null, new Pen(Cut, 1.2), removed);
    }

    /// <summary>Volume keyframe graph over the (already drawn) waveform strip's lane.</summary>
    private void DrawVolume(DrawingContext dc, double left, double right)
    {
        double midY = VolPointY(1);
        var mid = new Pen(Dim, 1) { DashStyle = DashStyles.Dash };
        dc.DrawLine(mid, new Point(left, midY), new Point(right, midY));
        if (Edit.AudioPoints.Count == 0)
        {
            dc.DrawText(Words(Loc.T("Volume points", "نقاط مستوى الصوت"), 10.5, Dim, 260), new Point(Math.Max(HeaderWidth + 8, left + 8), VolY + 4));
            return;
        }
        var brush = Theme.Current.SuccessBrush;
        var pts = Edit.AudioPoints.Select((pt, i) => (I: i, X: X(map.ToSource(pt.Time)), Y: VolPointY(pt.Volume))).OrderBy(q => q.X).ToList();
        var line = new StreamGeometry();
        using (var c = line.Open())
        {
            c.BeginFigure(new Point(left, pts[0].Y), false, false);
            foreach (var q in pts) c.LineTo(new Point(q.X, q.Y), true, false);
            c.LineTo(new Point(right, pts[^1].Y), true, false);
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(brush, 2), line);
        foreach (var q in pts)
        {
            if (q.X < HeaderWidth - 8 || q.X > ActualWidth + 8) continue;
            bool on = Selected == new TrackItem(TrackKind.AudioPoint, q.I);
            dc.DrawEllipse(on ? Theme.Current.TextPrimaryBrush : brush, on ? Select : null, new Point(q.X, q.Y), on ? 6 : 5, on ? 6 : 5);
        }
    }

    private void Block(DrawingContext dc, int i, TrackKind kind, int lane, double from, double to, Brush fill, string text, Brush? ink = null)
    {
        double a = X(from), b = X(to); if (b < HeaderWidth || a > ActualWidth) return;
        var r = new Rect(a, LaneY(lane) + 1, Math.Max(3, b - a), Lane - 2);
        dc.DrawRoundedRectangle(fill, Selected == new TrackItem(kind, i) ? Select : null, r, 5, 5);
        if (r.Width > 26)
        {
            dc.PushClip(new RectangleGeometry(r));
            dc.DrawText(Words(text.ReplaceLineEndings(" "), 11, ink ?? Brushes.White, r.Width - 10), new Point(a + 5, LaneY(lane) + 3));
            dc.Pop();
        }
    }

    // ---- mouse -----------------------------------------------------------------------------------------------

    private (double Start, double End) RangeOf(TrackItem i) => i.Kind switch
    {
        TrackKind.Segment => (Edit.Segments[i.Index].Start, Edit.Segments[i.Index].End),
        TrackKind.Zoom => (Edit.Zooms[i.Index].Start, Edit.Zooms[i.Index].End),
        TrackKind.Caption => (Edit.Captions[i.Index].Start, Edit.Captions[i.Index].End),
        TrackKind.Blur => (Edit.Blurs[i.Index].Start, Edit.Blurs[i.Index].End),
        // Annotations are timed in output-main seconds; show them on the source axis.
        TrackKind.Annotation => AnnotationRange(i.Index),
        TrackKind.Freeze => (Edit.Freezes[i.Index].SourceTime, Edit.Freezes[i.Index].SourceTime),
        TrackKind.AudioPoint => AudioPointRange(i.Index),
        _ => (0, 0)
    };

    private (double Start, double End) AnnotationRange(int i)
    {
        var a = Edit.Annotations[i];
        double from = map.ToSource(a.Start), to = map.ToSource(a.End);
        return (from, Math.Max(to, from + 0.05)); // a note inside a freeze still needs a visible bar
    }

    private (double Start, double End) AudioPointRange(int i)
    {
        double t = map.ToSource(Edit.AudioPoints[i].Time);
        return (t, t);
    }

    private (TrackItem Item, DragMode Part) Hit(Point p)
    {
        if (p.X < HeaderWidth) return (TrackItem.None, DragMode.None);
        // Freeze flags sit on top of the video strip.
        if (p.Y >= Ruler && p.Y < Ruler + Strip)
            for (int i = Edit.Freezes.Count - 1; i >= 0; i--)
                if (Math.Abs(p.X - X(Edit.Freezes[i].SourceTime)) <= 6) return (new TrackItem(TrackKind.Freeze, i), DragMode.Move);
        // Volume keyframe dots.
        if (p.Y >= VolY && p.Y < VolY + VolLane)
        {
            for (int i = Edit.AudioPoints.Count - 1; i >= 0; i--)
            {
                double dx = p.X - X(map.ToSource(Edit.AudioPoints[i].Time)), dy = p.Y - VolPointY(Edit.AudioPoints[i].Volume);
                if (dx * dx + dy * dy <= 81) return (new TrackItem(TrackKind.AudioPoint, i), DragMode.Move);
            }
            return (TrackItem.None, DragMode.None);
        }
        var (kind, count) = p.Y < Ruler ? (TrackKind.None, 0)
            : p.Y < Ruler + Strip ? (TrackKind.Segment, Edit.Segments.Count)
            : p.Y < LaneY(1) ? (TrackKind.Zoom, Edit.Zooms.Count)
            : p.Y < LaneY(2) ? (TrackKind.Caption, Edit.Captions.Count)
            : p.Y < LaneY(3) ? (TrackKind.Blur, Edit.Blurs.Count)
            : (TrackKind.Annotation, Edit.Annotations.Count);

        IEnumerable<int> order = Enumerable.Range(0, count);
        if (Selected.Kind == kind && Selected.Index < count) order = order.Prepend(Selected.Index);
        foreach (int i in order)
        {
            var item = new TrackItem(kind, i); var (a, b) = RangeOf(item);
            double x1 = X(a), x2 = X(b), edge = Math.Min(7, (x2 - x1) / 4);
            if (p.X < x1 - 4 || p.X > x2 + 4) continue;
            if (p.X <= x1 + edge) return (item, DragMode.Left);
            if (p.X >= x2 - edge) return (item, DragMode.Right);
            if (p.X >= x1 && p.X <= x2) return (item, DragMode.Move);
        }
        return (TrackItem.None, DragMode.None);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus(); var p = e.GetPosition(this); if (p.X < HeaderWidth) return;
        var (item, part) = Hit(p); e.Handled = true;
        if (e.ClickCount == 2)
        {
            if (item.Kind == TrackKind.Caption) EditCaption?.Invoke(item.Index);
            else if (item.Kind == TrackKind.None && p.Y >= LaneY(0) && p.Y < LaneY(1)) AddZoom?.Invoke(T(p.X));
            return;
        }
        CaptureMouse(); SelectItem(item);
        if (item.Kind == TrackKind.None || (item.Kind == TrackKind.Segment && part == DragMode.Move))
        {
            drag = DragMode.Seek; Seek?.Invoke(T(p.X)); return;
        }
        drag = part; dragId++; (grabStart, grabEnd) = RangeOf(item); grabTime = start + (p.X - HeaderWidth) / scale;
        if (item.Kind == TrackKind.Annotation) (grabOutStart, grabOutEnd) = (Edit.Annotations[item.Index].Start, Edit.Annotations[item.Index].End);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle) { drag = DragMode.Pan; grabPoint = e.GetPosition(this); grabTime = start; CaptureMouse(); }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (drag == DragMode.None)
        {
            var (item, part) = Hit(p);
            Cursor = part is DragMode.Left or DragMode.Right ? Cursors.SizeWE : part == DragMode.Move && item.Kind != TrackKind.Segment ? Cursors.Hand : Cursors.Arrow;
            return;
        }
        if (drag == DragMode.Pan) { start = grabTime - (p.X - grabPoint.X) / scale; Limit(); return; }
        if (drag == DragMode.Seek) { Seek?.Invoke(T(p.X)); return; }

        double d = start + (p.X - HeaderWidth) / scale - grabTime;
        var mode = drag; var target = Selected; string key = $"drag{dragId}";
        if (target.Kind == TrackKind.None) return;
        if (target.Kind != TrackKind.AudioPoint && Math.Abs(d * scale) < 2 && grabStart == RangeOf(target).Start && grabEnd == RangeOf(target).End) return;

        if (target.Kind == TrackKind.Segment)
        {
            bool first = mode == DragMode.Left; double t = first ? grabStart + d : grabEnd + d;
            Change?.Invoke(s => s.Segments = [.. new EditList(s.Segments).MoveEdge(target.Index, first, t, Duration).Segments], key);
            Seek?.Invoke(Math.Clamp(first ? t : t - .04, 0, Duration));
            return;
        }

        if (target.Kind == TrackKind.Freeze)
        {
            double t = Math.Clamp(grabStart + d, 0, Duration);
            Change?.Invoke(s => { if (target.Index < s.Freezes.Count) s.Freezes[target.Index].SourceTime = t; }, key);
            return;
        }
        if (target.Kind == TrackKind.AudioPoint)
        {
            double t = map.ToOutput(T(p.X)), v = Math.Round(VolumeAtY(p.Y), 2);
            Change?.Invoke(s => { if (target.Index < s.AudioPoints.Count) { s.AudioPoints[target.Index].Time = t; s.AudioPoints[target.Index].Volume = v; } }, key);
            return;
        }
        if (target.Kind == TrackKind.Annotation)
        {
            double length = Math.Max(.2, grabOutEnd - grabOutStart), aOut = grabOutStart, bOut = grabOutEnd;
            if (mode == DragMode.Move) { aOut = Math.Clamp(map.ToOutput(Math.Clamp(grabStart + d, 0, Duration)), 0, Math.Max(0, map.Duration - length)); bOut = aOut + length; }
            else if (mode == DragMode.Left) aOut = Math.Clamp(map.ToOutput(Math.Clamp(grabStart + d, 0, Duration)), 0, grabOutEnd - .2);
            else bOut = Math.Clamp(map.ToOutput(Math.Clamp(grabEnd + d, 0, Duration)), grabOutStart + .2, map.Duration);
            Change?.Invoke(s => { if (target.Index < s.Annotations.Count) { s.Annotations[target.Index].Start = aOut; s.Annotations[target.Index].End = bOut; } }, key);
            return;
        }

        double min = target.Kind == TrackKind.Zoom ? .4 : .2, a = grabStart, b = grabEnd;
        if (mode == DragMode.Move) { a = Math.Clamp(grabStart + d, 0, Math.Max(0, Duration - (grabEnd - grabStart))); b = a + grabEnd - grabStart; }
        else if (mode == DragMode.Left) a = Math.Clamp(grabStart + d, 0, grabEnd - min);
        else b = Math.Clamp(grabEnd + d, grabStart + min, Duration);

        Change?.Invoke(s =>
        {
            if (target.Kind == TrackKind.Zoom) { var z = s.Zooms[target.Index]; (z.Start, z.End) = (a, b); }
            else if (target.Kind == TrackKind.Caption) { var c = s.Captions[target.Index]; (c.Start, c.End) = (a, b); }
            else if (target.Kind == TrackKind.Blur) { var bl = s.Blurs[target.Index]; (bl.Start, bl.End) = (a, b); }
        }, key);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (drag != DragMode.None)
        {
            bool wasItem = drag is DragMode.Left or DragMode.Right or DragMode.Move;
            drag = DragMode.None; ReleaseMouseCapture();
            if (wasItem) DragEnded?.Invoke();
        }
        base.OnMouseUp(e);
    }
    protected override void OnLostMouseCapture(MouseEventArgs e) { drag = DragMode.None; base.OnLostMouseCapture(e); }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control) ZoomBy(e.Delta > 0 ? 1.25 : .8, e.GetPosition(this).X);
        else { start -= e.Delta / scale * .7; Limit(); }
        e.Handled = true;
    }
}
