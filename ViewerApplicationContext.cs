namespace MultiExplorer;

/// <summary>Keeps the UI message loop alive for compression and viewer cleanup after the main window closes.</summary>
internal sealed class ViewerApplicationContext : ApplicationContext
{
    private readonly Func<Task> _shutdown;
    private bool _exiting;

    internal ViewerApplicationContext(MainForm mainForm)
        : this(mainForm, (mainForm ?? throw new ArgumentNullException(nameof(mainForm))).ShutdownForApplicationExitAsync) { }

    internal ViewerApplicationContext(Form mainForm, Func<Task> shutdown) : base(mainForm)
    {
        ArgumentNullException.ThrowIfNull(mainForm);
        ArgumentNullException.ThrowIfNull(shutdown);
        _shutdown = shutdown;
    }

    protected override void OnMainFormClosed(object? sender, EventArgs e)
    {
        if (_exiting) return;
        _exiting = true;
        _ = CompleteExitAsync(sender, e);
    }

    private async Task CompleteExitAsync(object? sender, EventArgs e)
    {
        try { await _shutdown(); }
        catch (Exception ex)
        { AppLog.Error(ex, nameof(ViewerApplicationContext), "Viewer cleanup failed during application exit."); }
        finally { base.OnMainFormClosed(sender, e); }
    }
}
