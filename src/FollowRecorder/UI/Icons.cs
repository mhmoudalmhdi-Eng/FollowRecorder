using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace FollowRecorder.UI;

/// <summary>Crisp vector icons (24x24 Lucide-style viewBox) so every control looks modern and uniform.</summary>
static class Icons
{
    public static Path Svg(string data, double size = 16, Brush? stroke = null, double strokeWidth = 1.8)
    {
        var p = new Path
        {
            Data = Geometry.Parse(data),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Stroke = stroke ?? Theme.Current.TextPrimaryBrush,
            StrokeThickness = strokeWidth,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight
        };
        return p;
    }

    public static UIElement SvgView(string data, double size = 16, Brush? stroke = null, double strokeWidth = 1.8) =>
        new Viewbox
        {
            Width = size,
            Height = size,
            FlowDirection = FlowDirection.LeftToRight,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Canvas
            {
                Width = 24,
                Height = 24,
                Children =
                {
                    new Path
                    {
                        Data = Geometry.Parse(data),
                        Stroke = stroke ?? Theme.Current.TextPrimaryBrush,
                        StrokeThickness = strokeWidth,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round
                    }
                }
            }
        };

    public const string RecordCircle = "M12 12 m-9 0 a9 9 0 1 0 18 0 a9 9 0 1 0 -18 0 M12 12 m-3.5 0 a3.5 3.5 0 1 0 7 0 a3.5 3.5 0 1 0 -7 0";
    public const string Video = "M15 10l4.553-2.276A1 1 0 0 1 21 8.618v6.764a1 1 0 0 1-1.447.894L15 14v-4z M3 8a2 2 0 0 1 2-2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8z";
    public const string Library = "M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6z";
    public const string Camera = "M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z M12 13 m-4 0 a4 4 0 1 0 8 0 a4 4 0 1 0 -8 0";
    public const string Settings = "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z";
    public const string Monitor = "M2 5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5z M8 21h8 M12 18v3";
    public const string AppWindow = "M3 5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5z M3 9h18 M7 6h.01 M10 6h.01";
    public const string Mic = "M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3z M19 10v2a7 7 0 0 1-14 0v-2 M12 19v3 M8 22h8";
    public const string MicOff = "M1 1l22 22 M9 9v3a3 3 0 0 0 5.12 2.12 M15 9.34V5a3 3 0 0 0-5.94-.6 M17 16.95A7 7 0 0 1 5 12v-2 M12 19v3 M8 22h8";
    public const string Volume = "M11 5L6 9H2v6h4l5 4V5z M15.54 8.46a5 5 0 0 1 0 7.07 M19.07 4.93a10 10 0 0 1 0 14.14";
    public const string ZoomIn = "M11 11 m-7 0 a7 7 0 1 0 14 0 a7 7 0 1 0 -14 0 M21 21l-4.35-4.35 M11 8v6 M8 11h6";
    public const string ZoomOut = "M11 11 m-7 0 a7 7 0 1 0 14 0 a7 7 0 1 0 -14 0 M21 21l-4.35-4.35 M8 11h6";
    public const string Play = "M6 4l14 8-14 8V4z";
    public const string Pause = "M6 4h4v16H6z M14 4h4v16h-4z";
    public const string Stop = "M5 5h14v14H5z";
    public const string Eye = "M1 12s4-7 11-7 11 7 11 7-4 7-11 7-11-7-11-7z M12 12 m-3 0 a3 3 0 1 0 6 0 a3 3 0 1 0 -6 0";
    public const string EyeOff = "M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94 M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19 M1 1l22 22";
    public const string Scissors = "M6 6 m-3 0 a3 3 0 1 0 6 0 a3 3 0 1 0 -6 0 M6 18 m-3 0 a3 3 0 1 0 6 0 a3 3 0 1 0 -6 0 M20 4L8.12 15.88 M14.47 14.48L20 20 M8.12 8.12L12 12";
    public const string Trash = "M3 6h18 M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2";
    public const string Undo = "M3 7v6h6 M21 17a9 9 0 0 0-9-9 9 9 0 0 0-6 2.3L3 13";
    public const string Redo = "M21 7v6h-6 M3 17a9 9 0 0 1 9-9 9 9 0 0 1 6 2.3l3 2.7";
    public const string Export = "M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4 M17 8l-5-5-5 5 M12 3v12";
    public const string Pen = "M12 20h9 M16.5 3.5a2.12 2.12 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z";
    public const string Highlighter = "M9 11l-6 6v3h9l3-3 M22 12l-4.6 4.6a2 2 0 0 1-2.8 0l-5.2-5.2a2 2 0 0 1 0-2.8L14 4";
    public const string Laser = "M12 2v4 M12 18v4 M4.93 4.93l2.83 2.83 M16.24 16.24l2.83 2.83 M2 12h4 M18 12h4 M4.93 19.07l2.83-2.83 M16.24 7.76l2.83-2.83 M12 12 m-2 0 a2 2 0 1 0 4 0 a2 2 0 1 0 -4 0";
    public const string ArrowUpRight = "M7 17L17 7 M7 7h10v10";
    public const string Rect = "M4 4h16v16H4z";
    public const string Circle = "M12 12 m-9 0 a9 9 0 1 0 18 0 a9 9 0 1 0 -18 0";
    public const string BlurDrop = "M12 2.69l5.66 5.66a8 8 0 1 1-11.31 0z";
    public const string Freeze = "M12 2v20 M2 12h20 M4.93 4.93l14.14 14.14 M19.07 4.93L4.93 19.07";
    public const string Restart = "M3 12a9 9 0 1 0 3-6.7L3 8 M3 3v5h5";
    public const string Bookmark = "M19 21l-7-5-7 5V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z";
    public const string Copy = "M9 9h10a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H9a2 2 0 0 1-2-2V11a2 2 0 0 1 2-2z M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1";
    public const string Folder = "M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z";
    public const string Keyboard = "M2 6a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V6z M6 10h.01 M10 10h.01 M14 10h.01 M18 10h.01 M8 14h8";
    public const string Sparkles = "M12 3l1.8 4.8L18.5 9.5l-4.7 1.7L12 16l-1.8-4.8L5.5 9.5l4.7-1.7L12 3z M19 15l.9 2.1L22 18l-2.1.9L19 21l-.9-2.1L16 18l2.1-.9L19 15z";
    public const string Captions = "M3 5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5z M7 10h4 M7 14h6 M15 10h2 M15 14h2";
    public const string Palette = "M12 2a10 10 0 0 0 0 20c1.1 0 2-.9 2-2 0-.5-.2-1-.5-1.3-.3-.4-.5-.8-.5-1.3 0-1.1.9-2 2-2h2.4A4.6 4.6 0 0 0 22 10.8C22 5.9 17.5 2 12 2z M7.5 11.5 m-1 0 a1 1 0 1 0 2 0 a1 1 0 1 0 -2 0 M10.5 7.5 m-1 0 a1 1 0 1 0 2 0 a1 1 0 1 0 -2 0 M15.5 7.5 m-1 0 a1 1 0 1 0 2 0 a1 1 0 1 0 -2 0";
    public const string Music = "M9 18V5l12-2v13 M9 18 m-3 0 a3 3 0 1 0 6 0 a3 3 0 1 0 -6 0 M21 16 m-3 0 a3 3 0 1 0 6 0 a3 3 0 1 0 -6 0";
    public const string Image = "M3 5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5z M8.5 8.5 m-1.5 0 a1.5 1.5 0 1 0 3 0 a1.5 1.5 0 1 0 -3 0 M21 15l-5-5L5 21";
    public const string Search = "M11 11 m-7 0 a7 7 0 1 0 14 0 a7 7 0 1 0 -14 0 M21 21l-4.35-4.35";
    public const string Refresh = "M23 4v6h-6 M1 20v-6h6 M3.51 9a9 9 0 0 1 14.85-3.36L23 10 M1 14l4.64 4.36A9 9 0 0 0 20.49 15";
    public const string Plus = "M12 5v14 M5 12h14";
    public const string Check = "M20 6L9 17l-5-5";
    public const string Info = "M12 12 m-9 0 a9 9 0 1 0 18 0 a9 9 0 1 0 -18 0 M12 16v-4 M12 8h.01";
    public const string Sliders = "M4 21v-7 M4 10V3 M12 21v-9 M12 8V3 M20 21v-5 M20 12V3 M1 14h6 M9 8h6 M17 16h6";
    public const string Sun = "M12 12 m-4 0 a4 4 0 1 0 8 0 a4 4 0 1 0 -8 0 M12 2v2 M12 20v2 M4.93 4.93l1.41 1.41 M17.66 17.66l1.41 1.41 M2 12h2 M20 12h2 M6.34 17.66l-1.41 1.41 M19.07 4.93l-1.41 1.41";
    public const string Moon = "M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z";
    public const string Minimize = "M5 12h14";
    public const string Maximize = "M5 5h14v14H5z";
    public const string Close = "M18 6L6 18 M6 6l12 12";
    public const string ChevronDown = "M6 9l6 6 6-6";
    public const string ChevronUp = "M18 15l-6-6-6 6";
    public const string ChevronLeft = "M15 18l-6-6 6-6";
    public const string ChevronRight = "M9 18l6-6-6-6";
    public const string Frame = "M4 8V6a2 2 0 0 1 2-2h2 M16 4h2a2 2 0 0 1 2 2v2 M20 16v2a2 2 0 0 1-2 2h-2 M8 20H6a2 2 0 0 1-2-2v-2";
    public const string Speed = "M13 2L3 14h9l-1 8 10-12h-9l1-8z";
    public const string TextT = "M4 7V4h16v3 M9 20h6 M12 4v16";
    public const string Pin = "M12 17v5 M9 11V6a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v5l2 3v2H7v-2l2-3z";
    public const string FileText = "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M16 13H8 M16 17H8 M10 9H8";
    public const string FloatingPod = "M4 14h16a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2v-3a2 2 0 0 1 2-2z M8 4h8a2 2 0 0 1 2 2v5H6V6a2 2 0 0 1 2-2z";
}
