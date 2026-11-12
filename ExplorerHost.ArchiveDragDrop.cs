using System.Runtime.InteropServices;

namespace MultiExplorer;

public sealed partial class ExplorerHost
{
    private ShellFileDropTarget? _navigationDropTarget;
    private IntPtr _navigationDropTargetWindow;

    internal void QueueArchiveDestinationRefresh()
    {
        if (_browserThread is not { } thread || IsNetworkPath(_currentPath)
            && _networkPathStatus != NetworkPathStatus.Available) return;
        thread.Post(() =>
        {
            if (ReferenceEquals(thread, _browserThread) && _browser is not null) RefreshShellView();
        });
    }

    private void QueueArchiveDrop(ArchiveDropEventArgs request) =>
        PostToUi(() => ArchiveDropRequested?.Invoke(this, request));

    private void InstallArchiveNavigationDropTarget()
    {
        if (_fileDropTarget is not { } fileTarget) return;
        IntPtr tree = FindDescendant(Handle, "SysTreeView32");
        if (tree == IntPtr.Zero || tree == _navigationDropTargetWindow) return;
        RemoveArchiveNavigationDropTarget();
        var target = new ShellFileDropTarget(
            GetArchiveNavigationDropDestination,
            fileTarget.StartOperation, archiveDrop: QueueArchiveDrop);
        NativeMethods.RevokeDragDrop(tree);
        int result = NativeMethods.RegisterDragDrop(tree, target);
        if (result < 0)
        {
            AppLog.Warn(null, nameof(InstallArchiveNavigationDropTarget),
                $"Could not enable navigation-folder drops (HRESULT 0x{result:X8}).");
            return;
        }
        _navigationDropTarget = target;
        _navigationDropTargetWindow = tree;
    }

    private void RemoveArchiveNavigationDropTarget()
    {
        if (_navigationDropTargetWindow != IntPtr.Zero)
            NativeMethods.RevokeDragDrop(_navigationDropTargetWindow);
        _navigationDropTargetWindow = IntPtr.Zero;
        _navigationDropTarget = null;
    }

    private string GetArchiveNavigationDropDestination(NativeMethods.POINTL point)
    {
        NativeMethods.INameSpaceTreeControl? tree = null;
        IntPtr itemPointer = IntPtr.Zero;
        NativeMethods.IShellItem? item = null;
        try
        {
            tree = TryGetNameSpaceTreeControl(_browser as NativeMethods.IComServiceProvider);
            var location = new NativeMethods.POINT(point.x, point.y);
            if (tree is not null && tree.HitTest(ref location, out itemPointer) >= 0
                && itemPointer != IntPtr.Zero)
            {
                item = (NativeMethods.IShellItem)Marshal.GetObjectForIUnknown(itemPointer);
                if (item.GetDisplayName(0x80058000 /* SIGDN_FILESYSPATH */, out string path) >= 0
                    && !string.IsNullOrWhiteSpace(path)) return path;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            AppLog.Debug(ex, nameof(GetArchiveNavigationDropDestination), "Could not resolve the navigation drop item through the Shell.");
        }
        finally
        {
            if (item is not null) Marshal.ReleaseComObject(item);
            if (itemPointer != IntPtr.Zero) Marshal.Release(itemPointer);
            if (tree is not null) Marshal.ReleaseComObject(tree);
        }
        return GetNavigationPathAtScreenPoint(new Point(point.x, point.y)) ?? string.Empty;
    }
}
