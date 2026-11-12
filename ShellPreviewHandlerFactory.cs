using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace MultiExplorer;

internal interface IPreviewHandlerFactory
{
    NativeMethods.IPreviewHandler? Create(string filePath);
}

/// <summary>Activates and initializes the registered, isolated Shell preview server.</summary>
internal sealed class ShellPreviewHandlerFactory : IPreviewHandlerFactory
{
    private const string HandlerShellexKey = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    private readonly Func<string, Guid?> _findClsid;
    private readonly Func<Guid, uint, NativeMethods.IPreviewHandler> _activate;

    public ShellPreviewHandlerFactory() : this(FindPreviewHandlerClsid, ActivateHandler) { }

    internal ShellPreviewHandlerFactory(
        Func<string, Guid?> findClsid,
        Func<Guid, uint, NativeMethods.IPreviewHandler> activate)
    {
        ArgumentNullException.ThrowIfNull(findClsid);
        ArgumentNullException.ThrowIfNull(activate);
        _findClsid = findClsid;
        _activate = activate;
    }

    public NativeMethods.IPreviewHandler? Create(string filePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        if (_findClsid(filePath) is not { } clsid)
            return null;

        // Never allow in-process activation: preview DLLs belong in the
        // registered local server, normally the Windows prevhost surrogate.
        var handler = _activate(clsid, NativeMethods.CLSCTX_LOCAL_SERVER);
        var session = new PreviewHandlerSession(handler);
        try
        {
            if (handler is NativeMethods.IInitializeWithStream withStream)
            {
                const uint shareDenyNone = 0x40; // STGM_READ | STGM_SHARE_DENY_NONE
                int result = NativeMethods.SHCreateStreamOnFileEx(
                    filePath, shareDenyNone, 0, false, null, out IStream? stream);
                session.Stream = stream;
                Marshal.ThrowExceptionForHR(result);
                if (stream is null)
                    throw new COMException("The preview stream could not be opened.");
                Marshal.ThrowExceptionForHR(withStream.Initialize(stream, 0));
            }
            else if (handler is NativeMethods.IInitializeWithFile withFile)
            {
                Marshal.ThrowExceptionForHR(withFile.Initialize(filePath, 0));
            }
            else if (handler is NativeMethods.IInitializeWithItem withItem)
            {
                InitializeWithItem(withItem, filePath);
            }
            else
            {
                throw new NotSupportedException("The preview handler has no supported initialization interface.");
            }

            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static NativeMethods.IPreviewHandler ActivateHandler(Guid clsid, uint context)
    {
        Guid iid = typeof(NativeMethods.IPreviewHandler).GUID;
        int result = NativeMethods.CoCreateInstance(
            ref clsid, IntPtr.Zero, context, ref iid, out var handler);
        if (result < 0)
        {
            ReleaseComObject(handler);
            Marshal.ThrowExceptionForHR(result);
        }
        return handler ?? throw new COMException("The preview server did not return a handler.");
    }

    private static void InitializeWithItem(
        NativeMethods.IInitializeWithItem handler, string filePath)
    {
        Guid iid = typeof(NativeMethods.IShellItem).GUID;
        IntPtr itemPointer = IntPtr.Zero;
        object? item = null;
        try
        {
            Marshal.ThrowExceptionForHR(NativeMethods.SHCreateItemFromParsingName(
                filePath, IntPtr.Zero, ref iid, out itemPointer));
            if (itemPointer == IntPtr.Zero)
                throw new COMException("The preview item could not be opened.");
            item = Marshal.GetObjectForIUnknown(itemPointer);
            Marshal.ThrowExceptionForHR(handler.Initialize((NativeMethods.IShellItem)item, 0));
        }
        finally
        {
            ReleaseComObject(item);
            if (itemPointer != IntPtr.Zero)
                Marshal.Release(itemPointer);
        }
    }

    private static Guid? FindPreviewHandlerClsid(string filePath)
    {
        string extension = Path.GetExtension(filePath);
        if (string.IsNullOrEmpty(extension))
            return null;

        using var extensionHandler = Registry.ClassesRoot.OpenSubKey(
            $@"{extension}\shellex\{HandlerShellexKey}");
        if (extensionHandler?.GetValue(null) is string value && Guid.TryParse(value, out var clsid))
            return clsid;

        using var extensionKey = Registry.ClassesRoot.OpenSubKey(extension);
        if (extensionKey?.GetValue(null) is string { Length: > 0 } progId)
        {
            using var progIdHandler = Registry.ClassesRoot.OpenSubKey(
                $@"{progId}\shellex\{HandlerShellexKey}");
            if (progIdHandler?.GetValue(null) is string progIdValue
                && Guid.TryParse(progIdValue, out clsid))
                return clsid;
        }
        return null;
    }

    private static void ReleaseComObject(object? instance)
    {
        if (instance is null || !Marshal.IsComObject(instance))
            return;
        try
        {
            Marshal.ReleaseComObject(instance);
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            AppLog.Debug(ex, nameof(ShellPreviewHandlerFactory),
                "Could not release a preview COM resource.");
        }
    }

    private sealed class PreviewHandlerSession(NativeMethods.IPreviewHandler handler)
        : NativeMethods.IPreviewHandler, NativeMethods.IPreviewHandlerVisuals, IDisposable
    {
        private bool _unloaded;
        private bool _disposed;
        internal IStream? Stream { get; set; }

        public int SetWindow(IntPtr window, ref NativeMethods.RECT rect) => handler.SetWindow(window, ref rect);
        public int SetRect(ref NativeMethods.RECT rect) => handler.SetRect(ref rect);
        public int DoPreview() => handler.DoPreview();
        public int SetFocus() => handler.SetFocus();
        public int QueryFocus(out IntPtr window) => handler.QueryFocus(out window);
        public int TranslateAccelerator(ref NativeMethods.MSG message) => handler.TranslateAccelerator(ref message);

        public int Unload()
        {
            if (_unloaded)
                return 0;
            _unloaded = true;
            return handler.Unload();
        }

        public int SetBackgroundColor(int color) =>
            handler is NativeMethods.IPreviewHandlerVisuals visuals ? visuals.SetBackgroundColor(color) : 1;
        public int SetFont(IntPtr font) =>
            handler is NativeMethods.IPreviewHandlerVisuals visuals ? visuals.SetFont(font) : 1;
        public int SetTextColor(int color) =>
            handler is NativeMethods.IPreviewHandlerVisuals visuals ? visuals.SetTextColor(color) : 1;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            try
            {
                Marshal.ThrowExceptionForHR(Unload());
            }
            catch (Exception ex)
            {
                AppLog.Debug(ex, nameof(ShellPreviewHandlerFactory),
                    "The preview handler could not unload.");
            }
            finally
            {
                ReleaseComObject(handler);
                ReleaseComObject(Stream);
                Stream = null;
            }
        }
    }
}
