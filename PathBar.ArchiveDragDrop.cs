using System.ComponentModel;

namespace MultiExplorer;

public sealed partial class PathBar
{
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string? ArchiveRootPath { get; set; }
    internal event EventHandler<ArchiveDropEventArgs>? ArchiveDropRequested;
    private long _nextDropScrollTick;

    internal string? GetArchiveDropDestination(Point location)
    {
        if (_editing || !_breadcrumbViewport.Contains(location)) return null;
        int index = HitTest(location);
        if (index < 0)
        {
            int separator = HitTestSep(location);
            if (separator >= 0) index = _seps[separator].SegIndex;
        }
        if (index < 0) return null;
        string folder = GetSegmentPath(index);
        return ArchiveRootPath is { } archive && folder.Length >= archive.Length ? null : folder;
    }

    private void OnArchiveDragOver(object? sender, DragEventArgs e)
    {
        e.Effect = DragDropEffects.None;
        if (ArchiveDragData.Read(e.Data) is null) return;
        if (_revealCurrentFolder) Refresh();
        Point location = PointToClient(new Point(e.X, e.Y));
        if (_breadcrumbViewport.Contains(location) && Environment.TickCount64 >= _nextDropScrollTick)
        {
            int edge = LogicalToDeviceUnits(20);
            int distance = location.X < _breadcrumbViewport.Left + edge ? -edge
                : location.X > _breadcrumbViewport.Right - edge ? edge : 0;
            if (distance != 0) ScrollBreadcrumbs(distance);
            _nextDropScrollTick = Environment.TickCount64 + 120;
        }
        if (GetArchiveDropDestination(location) is not { } destination) return;
        e.Effect = ArchiveDragData.ChooseEffect(e.AllowedEffect, e.KeyState, destination);
        _hovered = HitTest(location);
        _hoveredSep = -1;
        Invalidate();
    }

    private void OnArchiveDragLeave(object? sender, EventArgs e)
    {
        _hovered = -1;
        _nextDropScrollTick = 0;
        Invalidate();
    }

    private void OnArchiveDragDrop(object? sender, DragEventArgs e)
    {
        ArchiveDragSelection? selection = ArchiveDragData.Read(e.Data);
        string? destination = GetArchiveDropDestination(PointToClient(new Point(e.X, e.Y)));
        OnArchiveDragLeave(sender, EventArgs.Empty);
        e.Effect = selection is null || destination is null ? DragDropEffects.None
            : ArchiveDragData.ChooseEffect(e.AllowedEffect, e.KeyState, destination);
        if (e.Effect != DragDropEffects.None)
            ArchiveDropRequested?.Invoke(this, new(selection!, destination!));
    }
}
