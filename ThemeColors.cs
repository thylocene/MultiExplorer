using System.Drawing;

namespace MultiExplorer;

public enum ApplicationTheme
{
    Light,
    Dark,
}

internal static partial class ThemeManager
{
    internal static ApplicationTheme Current { get; private set; } = ApplicationTheme.Light;
    internal static bool IsDark => Current == ApplicationTheme.Dark;

    internal static Color Background => IsDark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
    internal static Color Surface    => IsDark ? Color.FromArgb(40, 40, 40) : Color.FromArgb(250, 250, 250);
    internal static Color NavigationSurface => IsDark
        ? Color.FromArgb(44, 48, 53) : Color.FromArgb(238, 242, 246);
    internal static Color Window     => IsDark ? Color.FromArgb(30, 30, 30) : Color.White;
    internal static Color Text       => IsDark ? Color.FromArgb(245, 245, 245) : Color.FromArgb(25, 25, 25);
    internal static Color MutedText  => IsDark ? Color.FromArgb(190, 190, 190) : Color.FromArgb(96, 96, 96);
    internal static Color DisabledText => IsDark ? Color.FromArgb(176, 176, 176) : SystemColors.GrayText;
    internal static Color CompressedItemText => IsDark
        ? Color.FromArgb(135, 206, 235) // #87CEEB
        : Color.FromArgb(0, 103, 146); // #006792

    internal static Color FileItemText(FileAttributes attributes) =>
        (attributes & FileAttributes.Compressed) != 0 ? CompressedItemText : Text;
    // Keep every dark-mode outline and separator on one neutral grey.  Native
    // ToolStrip rendering and inactive pane frames also consume this colour so
    // they do not fall back to the much brighter Windows border palette.
    internal static Color Border     => IsDark ? Color.FromArgb(105, 105, 105) : Color.FromArgb(190, 190, 190);
    internal static Color Hover      => IsDark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(224, 224, 224);
    // Keep selected dark-menu rows behind their light glyphs and labels.
    internal static Color MenuHighlight => IsDark
        ? Color.FromArgb(62, 62, 62)
        : Color.FromArgb(229, 243, 255); // #e5f3ff
    internal static Color MenuHighlightText => IsDark ? Text : Color.FromArgb(25, 25, 25);
    internal static Color Pressed    => IsDark ? Color.FromArgb(76, 76, 76) : Color.FromArgb(207, 207, 207);
    internal static Color Accent     => Color.FromArgb(0, 120, 212);
    internal static Color ActivePaneIndicator => IsDark
        ? Color.FromArgb(76, 175, 112) // #4CAF70
        : Color.FromArgb(46, 139, 87); // #2E8B57
    internal static Color ActiveTabBackground => Color.FromArgb(224, 255, 192);
    internal static Color ActiveTabText => Color.FromArgb(25, 25, 25);
    internal static Color ActiveSelection => Color.FromArgb(43, 136, 197); // #2B88C5
    internal static Color DetailsFolderIcon => IsDark
        ? Color.FromArgb(166, 212, 247)
        : Color.FromArgb(126, 189, 237);
    // The standard accent is intended primarily for filled controls.  Use a
    // lighter variant when it is rendered as foreground text on dark surfaces.
    internal static Color AccentText => IsDark ? Color.FromArgb(96, 205, 255) : Accent;
    internal static Color AccentHover => IsDark ? Color.FromArgb(48, 68, 84) : Color.FromArgb(222, 238, 250);
    // Selected items in a pane that does not own keyboard focus. Keep the
    // selection visible without competing with the active pane's indicator.
    internal static Color InactiveSelection => IsDark
        ? Color.FromArgb(65, 78, 91)
        : Color.FromArgb(213, 222, 231);
    internal static Color InactiveSelectionText => Text;
    internal static Color NavigationBorder => IsDark ? Border : Color.FromArgb(158, 158, 158);
    internal static Color Filter     => IsDark ? Color.FromArgb(55, 49, 28) : Color.FromArgb(255, 252, 224);
    internal static Color Error      => IsDark ? Color.FromArgb(255, 112, 112) : Color.Crimson;
    internal static Color Warning    => IsDark ? Color.FromArgb(255, 190, 80) : Color.DarkOrange;

    internal static ApplicationTheme Parse(string? value) =>
        Enum.TryParse(value, true, out ApplicationTheme result) ? result : ApplicationTheme.Light;

}
