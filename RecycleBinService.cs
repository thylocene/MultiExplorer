using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>
/// The Recycle Bin commands the address bar offers. Sending items to the
/// Recycle Bin already runs through <see cref="FileOperationKind.Delete"/>;
/// this service adds the Windows File Explorer commands for the Bin itself.
/// </summary>
internal static class RecycleBinService
{
    /// <summary>The Shell namespace path of the Recycle Bin folder.</summary>
    internal const string NamespacePath =
        "::{645FF040-5081-101B-9F08-00AA002F954E}";

    // Canonical verb of the Recycle Bin item "Restore" command. The displayed
    // label is localised, so the canonical name is the only stable identifier.
    private const string RestoreVerb = "undelete";

    /// <summary>S_FALSE: Windows reports a cancelled prompt with this value.</summary>
    private const int OperationCancelled = 1;

    /// <summary>Reads how many items the Recycle Bin holds across all drives.</summary>
    internal static bool TryGetItemCount(out long itemCount)
    {
        var info = new NativeMethods.SHQUERYRBINFO
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>(),
        };
        if (NativeMethods.SHQueryRecycleBin(null, ref info) < 0)
        {
            itemCount = 0;
            return false;
        }

        itemCount = info.i64NumItems;
        return true;
    }

    /// <summary>
    /// Empties the Recycle Bin. Windows shows its own confirmation prompt and
    /// progress UI, as it does for File Explorer's Bin commands, so a prompt the
    /// user cancels is reported as a completed command.
    /// </summary>
    internal static bool TryEmpty(IntPtr ownerWindow, out string? failureReason)
    {
        failureReason = null;
        int result = NativeMethods.SHEmptyRecycleBin(ownerWindow, null, 0);
        if (result == OperationCancelled) return true;
        if (result < 0)
        {
            failureReason =
                $"Windows returned 0x{result:X8} while emptying the Recycle Bin.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Returns every item in the Recycle Bin to its original location. The shell
    /// folder extension performs the restore, so name conflicts and long
    /// operations use the same prompts and progress UI as File Explorer.
    /// </summary>
    internal static bool TryRestoreAll(IntPtr ownerWindow, out string? failureReason)
    {
        failureReason = null;
        if (!TryBindRecycleBinFolder(out NativeMethods.IShellFolder? folder,
                out IntPtr absolutePidl))
        {
            failureReason = "The Recycle Bin folder could not be opened.";
            return false;
        }

        var childPidls = new List<IntPtr>();
        NativeMethods.IContextMenu? contextMenu = null;
        try
        {
            if (!TryEnumerateItems(folder!, childPidls) || childPidls.Count == 0)
            {
                failureReason = "The Recycle Bin is empty.";
                return false;
            }

            contextMenu = PanelView.CreateItemContextMenu(folder!, ownerWindow,
                childPidls, allowSingleItemFallback: false);
            if (contextMenu is null)
            {
                failureReason =
                    "Windows did not expose the Recycle Bin's Restore command.";
                return false;
            }

            if (!ShellContextMenu.TryHandleCanonicalShellCommand(contextMenu,
                    ownerWindow, RestoreVerb, Cursor.Position))
            {
                failureReason =
                    "Windows did not offer a Restore command for the Recycle Bin contents.";
                return false;
            }

            return true;
        }
        finally
        {
            if (contextMenu is not null) Marshal.ReleaseComObject(contextMenu);
            foreach (IntPtr childPidl in childPidls)
                NativeMethods.CoTaskMemFree(childPidl);
            if (absolutePidl != IntPtr.Zero)
                NativeMethods.CoTaskMemFree(absolutePidl);
            if (folder is not null) Marshal.ReleaseComObject(folder);
        }
    }

    private static bool TryBindRecycleBinFolder(
        out NativeMethods.IShellFolder? folder, out IntPtr absolutePidl)
    {
        folder = null;
        absolutePidl = IntPtr.Zero;
        if (NativeMethods.SHParseDisplayName(NamespacePath, IntPtr.Zero,
                out absolutePidl, 0, out _) < 0
            || absolutePidl == IntPtr.Zero)
        {
            return false;
        }

        var iidFolder = typeof(NativeMethods.IShellFolder).GUID;
        // The child PIDL points into absolutePidl, so only absolutePidl is freed.
        if (NativeMethods.SHBindToParent(absolutePidl, ref iidFolder,
                out IntPtr parentPointer, out IntPtr childPidl) < 0
            || parentPointer == IntPtr.Zero)
        {
            return false;
        }

        var parent = (NativeMethods.IShellFolder)
            Marshal.GetObjectForIUnknown(parentPointer);
        Marshal.Release(parentPointer);
        try
        {
            if (parent.BindToObject(childPidl, IntPtr.Zero, ref iidFolder,
                    out IntPtr folderPointer) < 0
                || folderPointer == IntPtr.Zero)
            {
                return false;
            }

            folder = (NativeMethods.IShellFolder)
                Marshal.GetObjectForIUnknown(folderPointer);
            Marshal.Release(folderPointer);
            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(parent);
        }
    }

    private static bool TryEnumerateItems(NativeMethods.IShellFolder folder,
        List<IntPtr> childPidls)
    {
        if (folder.EnumObjects(IntPtr.Zero,
                NativeMethods.SHCONTF_FOLDERS | NativeMethods.SHCONTF_NONFOLDERS,
                out IntPtr enumPointer) < 0
            || enumPointer == IntPtr.Zero)
        {
            return false;
        }

        var enumerator = (NativeMethods.IEnumIDList)
            Marshal.GetObjectForIUnknown(enumPointer);
        Marshal.Release(enumPointer);
        try
        {
            while (enumerator.Next(1, out IntPtr childPidl, out uint fetched) == 0
                   && fetched == 1 && childPidl != IntPtr.Zero)
            {
                childPidls.Add(childPidl);
            }

            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }
}
