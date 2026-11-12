using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer;

internal enum ShellHistoryAction { Undo, Redo }

internal sealed record ShellHistoryCommandState(bool Available, string Text);

internal sealed record ShellHistoryState(ShellHistoryCommandState Undo, ShellHistoryCommandState Redo)
{
    internal static ShellHistoryState Unavailable { get; } = new(new(false, "Undo"), new(false, "Redo"));

    internal ShellHistoryCommandState GetCommand(ShellHistoryAction action) => action switch
    {
        ShellHistoryAction.Undo => Undo,
        ShellHistoryAction.Redo => Redo,
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };
}

internal static class ShellHistoryCommand
{
    // Read both actions from one menu snapshot, using canonical verbs instead of
    // localized labels. Re-query when invoked: other applications share this history.
    internal static (ShellHistoryState State, bool Invoked) ReadCommands(
        NativeMethods.IContextMenu context, IntPtr ownerWindow, ShellHistoryAction? execute = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (execute.HasValue) _ = ShellHistoryState.Unavailable.GetCommand(execute.Value);
        IntPtr menu = NativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero) throw new Win32Exception();
        IntPtr verb = Marshal.AllocHGlobal(512 * sizeof(char));
        try
        {
            Marshal.ThrowExceptionForHR(context.QueryContextMenu(menu, 0, 1, 0x7FFF, 0));
            ShellHistoryState state = ShellHistoryState.Unavailable;
            uint? executeId = null;
            var label = new StringBuilder(512);
            for (int index = 0; index < NativeMethods.GetMenuItemCount(menu); index++)
            {
                uint id = GetMenuItemID(menu, index);
                if (id is 0 or > 0x7FFF) continue;
                Marshal.WriteInt16(verb, 0);
                if (context.GetCommandString((UIntPtr)(id - 1), 4, IntPtr.Zero, verb, 512) < 0)
                    continue;
                string? canonicalVerb = Marshal.PtrToStringUni(verb);
                ShellHistoryAction? action = canonicalVerb switch
                {
                    _ when string.Equals(canonicalVerb, "undo", StringComparison.OrdinalIgnoreCase) => ShellHistoryAction.Undo,
                    _ when string.Equals(canonicalVerb, "redo", StringComparison.OrdinalIgnoreCase) => ShellHistoryAction.Redo,
                    _ => null,
                };
                if (!action.HasValue) continue;

                uint flags = GetMenuState(menu, (uint)index, NativeMethods.MF_BYPOSITION);
                bool available = flags != uint.MaxValue && (flags & 3) == 0;
                label.Clear();
                NativeMethods.GetMenuString(menu, (uint)index, label, label.Capacity, NativeMethods.MF_BYPOSITION);
                string text = label.ToString().Split('\t')[0].Replace("&", string.Empty).Trim();
                var command = new ShellHistoryCommandState(available, text.Length == 0 ? action.Value.ToString() : text);
                state = action == ShellHistoryAction.Undo ? state with { Undo = command } : state with { Redo = command };
                if (execute == action && available) executeId = id;
            }
            if (!executeId.HasValue) return (state, false);

            var invocation = new NativeMethods.CMINVOKECOMMANDINFO
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.CMINVOKECOMMANDINFO>(),
                fMask = 0x00004000 | 0x00000100, // Unicode, synchronous invocation.
                hwnd = ownerWindow,
                lpVerb = (IntPtr)(executeId.Value - 1), lpVerbW = (IntPtr)(executeId.Value - 1), nShow = 1,
            };
            Marshal.ThrowExceptionForHR(context.InvokeCommand(ref invocation));
            return (state, true);
        }
        finally
        {
            Marshal.FreeHGlobal(verb);
            NativeMethods.DestroyMenu(menu);
        }
    }

    [DllImport("user32.dll")] private static extern uint GetMenuItemID(IntPtr menu, int index);
    [DllImport("user32.dll")] private static extern uint GetMenuState(IntPtr menu, uint item, uint flags);
}
