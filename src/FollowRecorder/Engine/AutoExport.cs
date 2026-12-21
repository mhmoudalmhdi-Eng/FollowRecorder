using FollowCore;

namespace FollowRecorder.Engine;

/// <summary>
/// 4.0: every recording is a lossless project; this decides the finished MP4 made from it right after
/// stopping, so the user still gets a ready video by default and keeps the project for editing.
/// </summary>
static class AutoExport
{
    /// <summary>The MP4 for a just-recorded project: its own frame shape and look, the chosen size, rate and quality.</summary>
    public static ExportOptions OptionsFor(RecordingProject project, string folder, int shortSide, int fps, VideoCodec codec, int quality)
    {
        var e = project.Edit;
        var aspect = e.AspectW > 0 && e.AspectH > 0 ? new AspectRatio(e.AspectW, e.AspectH) : Reduce(project.Width, project.Height);
        // 4:4:4 needs FFmpeg; without it the MP4 is made with H.264 so it always plays and uploads.
        if (codec == VideoCodec.Hevc444 && !Ffmpeg444.Available) codec = VideoCodec.H264;
        string name = string.Join("_", project.Name.Split(Path.GetInvalidFileNameChars()));
        string path = Recorder.FreeName(Path.Combine(folder, name + ".mp4"));
        return new ExportOptions(path, aspect, shortSide, Math.Clamp(fps, 15, 60), codec, Math.Clamp(quality, 0, 2));
    }

    private static AspectRatio Reduce(int w, int h)
    {
        int a = Math.Max(1, w), b = Math.Max(1, h);
        while (b != 0) (a, b) = (b, a % b);
        return new AspectRatio(Math.Max(1, w) / a, Math.Max(1, h) / a);
    }
}
