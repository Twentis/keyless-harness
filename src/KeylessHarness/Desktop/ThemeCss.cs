using System.Text.RegularExpressions;

namespace KeylessHarness.Desktop;

/// <summary>
/// The custom CSS of the settings holds a generated /* @palette */ block (the six colour boxes write it) and the user's own rules.
/// The palette block is painted over the theme preset, so it must go when another preset is picked - otherwise the old colours win
/// and the preset seems to do nothing.
/// </summary>
public static class ThemeCss
{
    static readonly Regex PaletteBlock = new(@"/\* @palette \*/[\s\S]*?/\* @/palette \*/\s*");

    /// <summary>The css without its generated palette block.</summary>
    public static string StripPalette(string css) => PaletteBlock.Replace(css ?? "", "");

    /// <summary>The css to keep after a theme preset is picked: the palette block of the previous look is dropped, the user's own rules stay.</summary>
    public static string ForPickedPreset(string css)
    {
        if (string.IsNullOrEmpty(css) || !PaletteBlock.IsMatch(css)) return css ?? "";
        return StripPalette(css).Trim();
    }

    /// <summary>The css with a fresh palette block (the given :root lines) in front of <paramref name="cssWithoutPalette"/>.</summary>
    public static string WithPalette(string cssWithoutPalette, IReadOnlyList<string> lines) =>
        "/* @palette */\n:root {\n" + string.Join("\n", lines) + "\n}\n/* @/palette */\n" + (cssWithoutPalette ?? "").TrimStart();
}
