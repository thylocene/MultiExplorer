using System.Diagnostics;

namespace MultiExplorer;

internal sealed partial class ArchiveExtractionProgressForm : OperationDialogForm, IProgress<ArchiveExtractionProgress>,
    IArchiveExtractionActivity, IProgress<ArchiveCreationProgress>
{
    private readonly Action _cancel;
    private readonly bool _compressing;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private ArchiveExtractionProgress? _pending;
    private ArchiveCreationProgress? _pendingCreation;
    private bool _finished;
    private bool _cancelling;
    private long _closeAt;
    internal event EventHandler<ArchiveExtractionProgress>? ProgressUpdated;
    internal event EventHandler<ArchiveCreationProgress>? CreationProgressUpdated;

    internal ArchiveExtractionProgressForm(string archive, string destination, Action cancel, bool compressing = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(cancel);
        _cancel = cancel;
        _compressing = compressing;
        InitializeComponent();
        lblSource.Text = "From: " + archive;
        lblDestination.Text = "To: " + destination;
        toolTip.SetToolTip(lblSource, archive);
        toolTip.SetToolTip(lblDestination, destination);
        if (compressing)
        {
            Text = "Creating archive";
            lblCurrent.Text = "Preparing archive…";
            lblCounts.Text = "Preparing files and folders…";
        }
        timerProgress.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_compressing) ArchiveWindowIdentity.Apply(Handle);
    }

    public void Report(ArchiveExtractionProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Volatile.Write(ref _pending, value);
    }

    void IProgress<ArchiveCreationProgress>.Report(ArchiveCreationProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Volatile.Write(ref _pendingCreation, value);
    }

    internal void SetDestination(string destination)
    {
        lblDestination.Text = "To: " + destination;
        toolTip.SetToolTip(lblDestination, destination);
    }

    internal void ShowReadingProgress(ArchiveLoadingProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (IsDisposed || Disposing || _cancelling || _finished) return;
        if (InvokeRequired) { BeginInvoke(() => ShowReadingProgress(progress)); return; }
        lblCurrent.Text = "Reading archive…";
        lblCounts.Text = $"{progress.EntriesRead:N0} entries read";
        prgExtraction.Style = ProgressBarStyle.Marquee;
    }

    public void FileStarted(string name, int completed, int total) =>
        Report(new(name, completed, total, IsFileInProgress: true));

    private void timerProgress_Tick(object? sender, EventArgs e)
    {
        if (_finished)
        {
            if (Environment.TickCount64 >= _closeAt) Close();
            return;
        }
        lblElapsed.Text = "Elapsed: " + _elapsed.Elapsed.ToString(@"hh\:mm\:ss");
        if (_compressing)
        {
            if (Interlocked.Exchange(ref _pendingCreation, null) is not { } creation) return;
            if (!_cancelling)
                lblCurrent.Text = creation.CurrentItem is { } item ? "Compressing: " + item : creation.Message;
            toolTip.SetToolTip(lblCurrent, lblCurrent.Text);
            lblCounts.Text = creation.Percentage is { } percentage ? $"{percentage}% complete" : creation.Message;
            prgExtraction.Style = creation.Percentage.HasValue ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
            prgExtraction.Value = Math.Clamp(creation.Percentage ?? 0, 0, 100) * prgExtraction.Maximum / 100;
            CreationProgressUpdated?.Invoke(this, creation);
            return;
        }
        if (Interlocked.Exchange(ref _pending, null) is not { } value) return;
        if (!_cancelling) lblCurrent.Text = "Extracting: " + value.Name;
        toolTip.SetToolTip(lblCurrent, value.Name);
        lblCounts.Text = $"{value.Completed:N0} of {value.Total:N0} items processed";
        prgExtraction.Style = value.IsFileInProgress && value.Completed == 0
            ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        prgExtraction.Value = value.Total <= 0 ? 0
            : (int)Math.Clamp((double)value.Completed / value.Total * prgExtraction.Maximum, 0, prgExtraction.Maximum);
        ProgressUpdated?.Invoke(this, value);
    }

    private void btnCancel_Click(object? sender, EventArgs e)
    {
        if (_finished) { Close(); return; }
        RequestCancellation();
    }

    private void RequestCancellation()
    {
        if (_cancelling) return;
        _cancelling = true;
        btnCancel.Enabled = false;
        lblCurrent.Text = _compressing ? "Cancelling compression…" : "Cancelling extraction…";
        _cancel();
    }

    private void ArchiveExtractionProgressForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_finished) return;
        RequestCancellation();
        e.Cancel = e.CloseReason == CloseReason.UserClosing;
    }

    internal void Complete(string summary, bool closeImmediately = false)
    {
        if (IsDisposed) return;
        _finished = true;
        Text = _compressing ? "Archive compression" : "Archive extraction";
        lblCurrent.Text = summary;
        lblCounts.Text = _compressing ? "The original files have been kept." : "Completed files have been kept in the destination.";
        prgExtraction.Style = ProgressBarStyle.Continuous;
        if (summary.StartsWith(_compressing ? "Created " : "Extracted ", StringComparison.Ordinal))
            prgExtraction.Value = prgExtraction.Maximum;
        btnCancel.Text = "Close";
        btnCancel.Enabled = true;
        _closeAt = Environment.TickCount64 + 700;
        if (closeImmediately) Close();
    }
}
