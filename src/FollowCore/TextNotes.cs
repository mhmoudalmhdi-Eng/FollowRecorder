namespace FollowCore;

/// <summary>Pure logic behind the typed-text drawing tool: text direction, title lifetime, step numbering.</summary>
public static class TextNoteLogic
{
    /// <summary>True when the first strong character is Arabic/Hebrew, so the note reads right-to-left.</summary>
    public static bool IsRightToLeft(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
        {
            if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFD' or >= '\uFE70' and <= '\uFEFC') return true;
            if (char.IsLetter(c)) return false;
        }
        return false;
    }

    /// <summary>How long a big title stays: 0 means it stays until clicked away, otherwise 2–10 seconds.</summary>
    public static double ClampTitleSeconds(double seconds) =>
        seconds <= 0 ? 0 : Math.Clamp(seconds, 2, 10);

    /// <summary>Font sizes offered for typed notes, snapped to the nearest choice.</summary>
    public static readonly double[] FontSizes = [26, 38, 52];

    public static double SnapFontSize(double size) =>
        FontSizes.MinBy(s => Math.Abs(s - size));

    /// <summary>Renumber step items 1..n in their current order, so deleting one leaves no gap.</summary>
    public static void Renumber<T>(IReadOnlyList<T> items, Action<T, int> apply)
    {
        for (int i = 0; i < items.Count; i++) apply(items[i], i + 1);
    }
}
