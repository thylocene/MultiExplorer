using System.ComponentModel;
using System.Text;

namespace MultiExplorer;

internal static class ArchiveCompressionMenu
{
    internal const uint ZipCommand = 0xE110;
    internal const uint SevenZipCommand = 0xE111;
    internal const uint TarCommand = 0xE112;
    internal const uint OptionsCommand = 0xE113;

    internal static void AddTo(IntPtr menu)
    {
        if (menu == IntPtr.Zero) throw new ArgumentException("A menu handle is required.", nameof(menu));
        var label = new StringBuilder(256);
        for (int position = NativeMethods.GetMenuItemCount(menu) - 1; position >= 0; position--)
        {
            label.Clear();
            NativeMethods.GetMenuString(menu, (uint)position, label, label.Capacity, NativeMethods.MF_BYPOSITION);
            if (ShellContextMenu.NormalizeMenuLabel(label.ToString()).Equals("Compress to", StringComparison.OrdinalIgnoreCase))
                NativeMethods.DeleteMenu(menu, (uint)position, NativeMethods.MF_BYPOSITION);
        }
        IntPtr submenu = NativeMethods.CreatePopupMenu();
        if (submenu == IntPtr.Zero) throw new Win32Exception();
        bool attached = false;
        try
        {
            if (!NativeMethods.AppendMenu(submenu, NativeMethods.MF_STRING, ZipCommand, "ZIP File")
                || !NativeMethods.AppendMenu(submenu, NativeMethods.MF_STRING, SevenZipCommand, "7z File")
                || !NativeMethods.AppendMenu(submenu, NativeMethods.MF_STRING, TarCommand, "TAR File")
                || !NativeMethods.AppendMenu(submenu, NativeMethods.MF_STRING, OptionsCommand, "Additional options…")
                || !NativeMethods.AppendMenu(menu, 0x0010 /* MF_POPUP */, (nuint)submenu, "Compress to…"))
                throw new Win32Exception();
            attached = true; // The root menu now owns (and destroys) the submenu.
        }
        finally { if (!attached) NativeMethods.DestroyMenu(submenu); }
    }

    internal static bool TryResolve(uint command, out ArchiveCreationFormat format, out bool additionalOptions)
    {
        format = command switch
        {
            SevenZipCommand => ArchiveCreationFormat.SevenZip,
            TarCommand => ArchiveCreationFormat.Tar,
            _ => ArchiveCreationFormat.Zip,
        };
        additionalOptions = command == OptionsCommand;
        return command is ZipCommand or SevenZipCommand or TarCommand or OptionsCommand;
    }
}
