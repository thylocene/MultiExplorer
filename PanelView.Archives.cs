using System.ComponentModel;

namespace MultiExplorer;

public sealed partial class PanelView
{
    private sealed record ArchiveSession(string HostFolder, ArchiveBrowserControl View);
    private readonly Dictionary<ExplorerHost, ArchiveSession> _archives = [];
    private bool _browseArchives;
    private ArchiveBrowserControl? ActiveArchive => ActiveHost is { } host
        && _archives.TryGetValue(host, out ArchiveSession? session) ? session.View : null;
    internal bool IsBrowsingArchive => ActiveArchive is not null;
    internal event EventHandler<ArchiveDropEventArgs>? ArchiveDropRequested;
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<IProgress<ArchiveDropUpdate>>? ArchiveExtractionObserverFactory { get; set; }

    private void OnArchiveDropRequested(object? sender, ArchiveDropEventArgs e)
    {
        if (ArchiveDropRequested is { } handler) handler(this, e);
        else TryExtractArchiveDrop(e);
    }

    internal bool TryExtractArchiveDrop(ArchiveDropEventArgs request) =>
        _archives.Values.Any(session => session.View.TryExtractDrop(request));

    internal void SetArchiveBrowsing(bool enabled)
    {
        _browseArchives = enabled;
        foreach (ExplorerHost host in _hosts) host.ArchiveBrowsingEnabled = enabled;
        if (!enabled)
            foreach (ExplorerHost host in _archives.Keys.ToArray()) CloseArchive(host);
    }

    private bool TryOpenArchive(string path)
    {
        if (!_browseArchives || !ArchiveCatalog.IsSupported(path) || Directory.Exists(path)) return false;
        if (ActiveHost is not { } host) return false;
        OnArchiveOpenRequested(host, path);
        return true;
    }

    private async void OnArchiveOpenRequested(object? sender, string path)
    {
        ArchiveBrowserControl? view = null;
        try
        {
            if (!_browseArchives || sender is not ExplorerHost host || !ReferenceEquals(host, ActiveHost)) return;
            CloseArchive(host, refresh: false);
            ClearFilter();
            _managedDetailsListView.CancelDirectoryLoad();
            view = new ArchiveBrowserControl(path, createExtractionUpdates: ArchiveExtractionObserverFactory);
            AttachArchive(host, new ArchiveSession(host.GetCurrentPath(), view));
            UpdateArchivePresentation();
            await view.LoadArchiveAsync();
        }
        catch (OperationCanceledException)
        {
            // A cancelled header-password prompt must restore the containing folder,
            // even if this tab has moved to the other pane while it was loading.
            if (view is { IsDisposed: false, Parent: PanelView owner })
                owner.OnArchiveCloseRequested(view, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, "Open archive");
            if (view is not null && !view.IsDisposed && view.Parent is PanelView owner
                && !owner.IsDisposed && !owner.Disposing)
            {
                MessageBox.Show(owner, ex.Message, "Unable to open archive", MessageBoxButtons.OK, MessageBoxIcon.Error);
                if (sender is ExplorerHost host) owner.CloseArchive(host);
            }
        }
    }

    private void AttachArchive(ExplorerHost host, ArchiveSession session)
    {
        _archives.Add(host, session);
        session.View.StateChanged += OnArchiveStateChanged;
        session.View.CloseRequested += OnArchiveCloseRequested;
        session.View.Enter += OnArchiveEntered;
        Controls.Add(session.View);
        PositionArchiveViews();
    }

    private ArchiveSession? DetachArchive(ExplorerHost host)
    {
        if (!_archives.Remove(host, out ArchiveSession? session)) return null;
        session.View.StateChanged -= OnArchiveStateChanged;
        session.View.CloseRequested -= OnArchiveCloseRequested;
        session.View.Enter -= OnArchiveEntered;
        Controls.Remove(session.View);
        if (ActiveArchive is null)
        {
            _content.Visible = true;
            _pathBar.ArchiveRootPath = null;
        }
        return session;
    }

    private void CloseArchive(ExplorerHost host, bool refresh = true)
    {
        ArchiveSession? session = DetachArchive(host);
        if (session is null) return;
        session.View.Dispose();
        if (refresh && ReferenceEquals(host, ActiveHost) && !IsDisposed && !Disposing)
        {
            _content.Visible = true;
            PollPath();
            RefreshManagedDetailsView(force: true);
            RefreshTabBar();
            FocusActiveFileView();
        }
    }

    private void OnArchiveEntered(object? sender, EventArgs e) => FocusReceived?.Invoke(this, EventArgs.Empty);
    private void OnArchiveStateChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, ActiveArchive)) UpdateArchivePresentation();
    }
    private void OnArchiveCloseRequested(object? sender, EventArgs e)
    {
        ExplorerHost? host = _archives.FirstOrDefault(pair => ReferenceEquals(pair.Value.View, sender)).Key;
        if (host is not null) CloseArchive(host);
    }

    private void UpdateArchivePresentation()
    {
        foreach ((ExplorerHost host, ArchiveSession session) in _archives)
        {
            session.View.Visible = ReferenceEquals(host, ActiveHost);
            session.View.SetInputFocus(_hasFocusIndicator && ReferenceEquals(host, ActiveHost));
        }
        _content.Visible = ActiveArchive is null;
        _pathBar.ArchiveRootPath = ActiveArchive?.ArchivePath;
        UpdateKeyboardTabStops();
        if (ActiveArchive is not { } view) return;
        view.BringToFront();
        _pathBar.SetPath(view.DisplayPath);
        _tabBar.UpdateLabel(_active, Path.GetFileName(view.ArchivePath), view.DisplayPath);
        RefreshCommandAvailability();
    }

    private bool TryHandleArchiveCommand(CommandBar.Cmd command)
    {
        if (ActiveArchive is not { } view) return false;
        if (!PaneCommandState.IsAllowedInArchive(command)) return true;
        switch (command)
        {
            case CommandBar.Cmd.GoToParent:
                view.GoUp();
                return true;
            case CommandBar.Cmd.Refresh:
                if (!view.IsBusy) OnArchiveOpenRequested(ActiveHost, view.ArchivePath);
                return true;
            case CommandBar.Cmd.SelectAll:
            case CommandBar.Cmd.SelectNone:
            case CommandBar.Cmd.InvertSelection:
                view.ChangeSelection(command);
                return true;
            default:
                return false;
        }
    }
}
