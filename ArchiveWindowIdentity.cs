using System.Runtime.InteropServices;

namespace MultiExplorer;

internal static class ArchiveWindowIdentity
{
    internal const string ApplicationUserModelId = "MultiExplorer.ArchiveCreation";

    internal static Icon? CreateIcon()
    {
        using Stream? stream = typeof(ArchiveWindowIdentity).Assembly
            .GetManifestResourceStream("MultiExplorer.ArchiveCreation.ico");
        if (stream is null) return null;
        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    }

    internal static void Apply(IntPtr window)
    {
        Guid interfaceId = typeof(NativeMethods.IPropertyStore).GUID;
        int result = SHGetPropertyStoreForWindow(window, ref interfaceId, out var store);
        if (result < 0)
        {
            AppLog.Warn(null, nameof(ArchiveWindowIdentity), $"Could not set the archive taskbar identity (0x{result:X8}).");
            return;
        }
        var key = new NativeMethods.PROPERTYKEY
        {
            fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5,
        };
        var value = new NativeMethods.PROPVARIANT
        {
            vt = 31, pointerValue = Marshal.StringToCoTaskMemUni(ApplicationUserModelId),
        };
        try
        {
            result = store.SetValue(ref key, ref value);
            if (result >= 0) result = store.Commit();
            if (result < 0)
                AppLog.Warn(null, nameof(ArchiveWindowIdentity), $"Could not save the archive taskbar identity (0x{result:X8}).");
        }
        finally
        {
            NativeMethods.PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out NativeMethods.IPropertyStore store);
}
