using System.Windows;

namespace FollowRecorder;

/// <summary>Two languages, side by side at the place they are used, so a text can never be missing in one of them.</summary>
static class Loc
{
    public static bool Arabic { get; set; } = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
    public static string T(string en, string ar) => Arabic ? ar : en;
    public static FlowDirection Flow => Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}
