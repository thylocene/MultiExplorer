using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MultiExplorer;

internal static class ShellWebNavigation
{
    internal const string NetworkFolder = "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}";

    internal static string? GetTarget(string? path, Func<string, string?>? readPresentationUrl = null)
    {
        if (TryGetWebUrl(path) is { } direct) return direct;
        if (path is null || !path.StartsWith(NetworkFolder + "\\Provider\\", StringComparison.OrdinalIgnoreCase)) return null;
        return TryGetWebUrl((readPresentationUrl ?? ReadPresentationUrl)(path));
    }

    private static string? TryGetWebUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        ? uri.AbsoluteUri : null;

    internal static void Open(string url)
    {
        using Process? browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static string? ReadPresentationUrl(string path)
    {
        Guid interfaceId = typeof(NativeMethods.IPropertyStore).GUID;
        int result = NativeMethods.SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0,
            ref interfaceId, out IntPtr pointer);
        if (result < 0 || pointer == IntPtr.Zero) return null;
        NativeMethods.IPropertyStore? store = null;
        try
        {
            store = (NativeMethods.IPropertyStore)Marshal.GetObjectForIUnknown(pointer);
            var key = new NativeMethods.PROPERTYKEY
            {
                fmtid = new Guid("656A3BB3-ECC0-43FD-8477-4AE0404A96CD"),
                pid = 8198, // PKEY_Devices_PresentationUrl
            };
            int status = store.GetValue(ref key, out NativeMethods.PROPVARIANT value);
            try
            {
                return status >= 0 && value.vt is 8 or 31 && value.pointerValue != IntPtr.Zero
                    ? Marshal.PtrToStringUni(value.pointerValue) : null;
            }
            finally { NativeMethods.PropVariantClear(ref value); }
        }
        catch (COMException ex)
        {
            AppLog.Debug(ex, nameof(ShellWebNavigation), "Could not read the network device's presentation URL.");
            return null;
        }
        finally
        {
            if (store is not null) Marshal.ReleaseComObject(store);
            Marshal.Release(pointer);
        }
    }
}
