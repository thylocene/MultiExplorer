using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer;

public enum ApplicationTheme
{
    Light,
    Dark,
}

internal static partial class ThemeManager
{
    private static bool _highContrast = SystemInformation.HighContrast;
    internal static void RefreshSystemPalette() => _highContrast = SystemInformation.HighContrast;
    internal static ApplicationTheme Current { get; private set; } = ApplicationTheme.Light;
    internal static bool IsDark => Current == ApplicationTheme.Dark;

    internal static Color Background => _highContrast ? SystemColors.Control
        : IsDark ? Color.FromArgb(39, 45, 54) : Color.White;
    internal static Color Surface => _highContrast ? SystemColors.Control
        : IsDark ? Color.FromArgb(40, 47, 57) : Color.White;
    // Track and corner fill behind the custom file-list scrollbars.
    internal static Color ScrollBarTrack => _highContrast || IsDark
        ? Surface : Color.FromArgb(240, 240, 240);
    internal static Color NavigationSurface => Background;
    // One light canvas joins navigation, file views and pane headers.
    internal static Color NavigationPane => _highContrast ? SystemColors.Window
        : IsDark ? Color.FromArgb(36, 42, 50) : Window;
    internal static Color Window => _highContrast ? SystemColors.Window
        : IsDark ? Color.FromArgb(30, 35, 43) : Color.White;
    internal static Color CommandBarBackground => _highContrast || IsDark
        ? Window : Color.FromArgb(233, 243, 252); // #e9f3fc
    internal static Color ApplicationMenuBackground => _highContrast ? SystemColors.ButtonFace
        : IsDark ? Background : Color.FromArgb(203, 223, 242); // #cbdff2
    internal static Color ApplicationMenuHover => _highContrast || IsDark
        ? Hover : Color.FromArgb(185, 211, 235);
    internal static Color ApplicationMenuPressed => _highContrast || IsDark
        ? Pressed : Color.FromArgb(167, 198, 227);
    internal static Color Text => _highContrast ? SystemColors.WindowText
        : IsDark ? Color.FromArgb(231, 236, 243) : Color.FromArgb(28, 36, 47);
    internal static Color MutedText => _highContrast ? SystemColors.WindowText
        : IsDark ? Color.FromArgb(165, 176, 191) : Color.FromArgb(78, 92, 109);
    internal static Color DisabledText => IsDark ? Color.FromArgb(176, 176, 176) : SystemColors.GrayText;
    internal static Color CompressedItemText => IsDark
        ? Color.FromArgb(135, 206, 235) // #87CEEB
        : Color.FromArgb(0, 103, 146); // #006792

    internal static Color FileItemText(FileAttributes attributes) =>
        (attributes & FileAttributes.Compressed) != 0 ? CompressedItemText : Text;
    // Quiet structural edges are separate from the blue keyboard/focus cues.
    internal static Color Border => _highContrast ? SystemColors.WindowText
        : IsDark ? Color.FromArgb(54, 62, 73) : Color.FromArgb(195, 204, 215);
    // Push-button outlines sit closer to the button fill than structural edges.
    internal static Color ButtonBorder => _highContrast ? SystemColors.ControlText
        : IsDark ? Color.FromArgb(70, 80, 94) : Color.FromArgb(214, 220, 228);
    // A softened accent marks the default (Enter) button without a heavy frame.
    internal static Color DefaultButtonBorder => _highContrast ? SystemColors.Highlight
        : IsDark ? Color.FromArgb(40, 94, 138) : Color.FromArgb(102, 164, 212);
    // Filled treatment for buttons that confirm irreversible actions.
    internal static Color DangerButton => Color.FromArgb(240, 122, 140); // #f07a8c
    internal static Color DangerButtonHover => Color.FromArgb(244, 141, 156);
    internal static Color DangerButtonPressed => Color.FromArgb(217, 103, 122);
    internal static Color DangerButtonText => Color.Black;
    internal static Color Hover => _highContrast ? SystemColors.ControlLight
        : IsDark ? Color.FromArgb(48, 57, 70) : Color.FromArgb(237, 240, 245);
    // Keep selected dark-menu rows behind their light glyphs and labels.
    internal static Color MenuHighlight => IsDark
        ? Color.FromArgb(48, 57, 70) : Color.FromArgb(237, 240, 245);
    internal static Color MenuHighlightText => Text;
    internal static Color Pressed => IsDark ? Color.FromArgb(59, 69, 83) : Color.FromArgb(224, 230, 238);
    internal static Color Accent => _highContrast ? SystemColors.Highlight
        : IsDark ? Color.FromArgb(40, 126, 192) : Color.FromArgb(0, 103, 184);
    internal static Color ActivePaneIndicator => AccentText;
    // Rounded outline around the explorer pane that owns input focus.
    internal static Color ActivePaneBorder => _highContrast ? SystemColors.Highlight
        : Color.FromArgb(251, 146, 60); // #fb923c
    internal static Color ActiveTabBackground => _highContrast || IsDark
        ? Window : Color.FromArgb(233, 243, 252);
    internal static Color ActiveTabText => Text;
    internal static Color ActiveSelection => _highContrast ? SystemColors.Highlight
        : IsDark ? Color.FromArgb(32, 50, 65) : Color.FromArgb(210, 229, 246);
    internal static Color ActiveSelectionText => _highContrast ? SystemColors.HighlightText : Text;
    internal static Color DetailsFolderIcon => IsDark
        ? Color.FromArgb(215, 183, 103) : Color.FromArgb(183, 137, 40);
    // The standard accent is intended primarily for filled controls.  Use a
    // lighter variant when it is rendered as foreground text on dark surfaces.
    internal static Color AccentText => _highContrast ? SystemColors.Highlight
        : IsDark ? Color.FromArgb(117, 185, 237) : Accent;
    internal static Color AccentHover => Hover;
    // Selected items in a pane that does not own keyboard focus. Keep the
    // selection visible without competing with the active pane's indicator.
    internal static Color InactiveSelection => _highContrast ? SystemColors.Control
        : IsDark ? Color.FromArgb(46, 54, 64) : Color.FromArgb(225, 231, 238);
    internal static Color InactiveSelectionText => Text;
    internal static Color NavigationBorder => Border;
    internal static Color Filter     => IsDark ? Color.FromArgb(55, 49, 28) : Color.FromArgb(255, 252, 224);
    internal static Color Error      => IsDark ? Color.FromArgb(255, 112, 112) : Color.Crimson;
    internal static Color Warning    => IsDark ? Color.FromArgb(255, 190, 80) : Color.DarkOrange;

    internal static ApplicationTheme Parse(string? value) =>
        Enum.TryParse(value, true, out ApplicationTheme result) ? result : ApplicationTheme.Light;

}
