// GPL-3.0-or-later. Shared by the renderer's hook and routed keyboard handler.
using System.Windows.Input;

namespace MultiExplorer.ViewerHost;

internal static class PreviewKeyboardPolicy
{
    internal static bool IsCloseKey(Key key, ModifierKeys modifiers) =>
        key == Key.Escape && modifiers == ModifierKeys.None;
}
