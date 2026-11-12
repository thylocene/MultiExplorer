namespace MultiExplorer;

/// <summary>Keeps closing viewer controllers owned until their cleanup has finished.</summary>
internal sealed class ViewerShutdownCoordinator
{
    private readonly object _gate = new();
    private readonly HashSet<FilePreviewController> _controllers = [];
    private Task? _shutdown;
    private bool _stopping;

    internal void Register(FilePreviewController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            _controllers.Add(controller);
        }
    }

    internal void Unregister(FilePreviewController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        lock (_gate) _controllers.Remove(controller);
    }

    internal Task ShutdownAsync()
    {
        lock (_gate)
        {
            if (_shutdown is not null) return _shutdown;
            _stopping = true;
            FilePreviewController[] controllers = [.. _controllers];
            _shutdown = Task.WhenAll(controllers.Select(controller => controller.DisposeAsync().AsTask()));
            return _shutdown;
        }
    }
}
