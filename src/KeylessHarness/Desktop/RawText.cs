using Avalonia.Controls;
using Avalonia.Media;
using static KeylessHarness.Desktop.UiKit;

namespace KeylessHarness.Desktop;

/// <summary>
/// Text that is data, not program text: a project name, a path, a file name, a title, an agent's name.
/// <see cref="UiKit.T"/> runs its text through <see cref="Loc.T"/>, so a name that happens to be a dictionary key
/// would be shown translated. <see cref="Raw"/> builds the same TextBlock without that, and tags it
/// (<see cref="Loc.RawTag"/>) so that <see cref="Loc.Walk"/> leaves it alone as well.
/// </summary>
public static class RawText
{
    /// <summary>The TextBlock of <see cref="UiKit.T"/> (same font, size, trimming), holding <paramref name="text"/> exactly as given.</summary>
    public static TextBlock Raw(string text, double size = 13, IBrush fg = null, FontWeight weight = FontWeight.Normal, bool wrap = false)
    {
        var t = T("", size, fg, weight, wrap);
        t.Text = text ?? "";
        t.Tag = Loc.RawTag;
        return t;
    }

    /// <summary>A <see cref="UiKit.Pill"/> whose text is data (a project name): the same pill, never translated.</summary>
    public static Border RawPill(string text, IBrush fg = null, IBrush bg = null)
    {
        var pill = Pill("", fg, bg);
        if (pill.Child is TextBlock t) { t.Text = text ?? ""; t.Tag = Loc.RawTag; }
        else pill.Child = Raw(text, 11, fg ?? Text2, FontWeight.Medium);
        return pill;
    }
}
