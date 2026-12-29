namespace MultiExplorer;

internal sealed partial class ArchiveCreateDialog : Form
{
    private readonly string[] _sources;
    private readonly IArchiveCreationService _service;
    private readonly ArchiveCreationPreferences? _preferences;
    private readonly ArchiveOperationManager? _archiveOperations;
    private CancellationTokenSource? _creationCancellation;
    private bool _initializing = true;
    private string _extension = ".zip";
    internal string? CreatedArchivePath { get; private set; }
    internal ArchiveCreationOptions Options => new((ArchiveCreationFormat)cmbFormat.SelectedIndex,
        (ArchiveCompressionMethod)cmbMethod.SelectedItem!, trkLevel.Value);

    internal ArchiveCreateDialog(IReadOnlyList<string> sources, IArchiveCreationService service,
        ArchiveCreationFormat format = ArchiveCreationFormat.Zip,
        ArchiveCreationPreferences? preferences = null, ArchiveOperationManager? archiveOperations = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(service);
        if (sources.Count == 0) throw new ArgumentException("Select at least one file or folder.", nameof(sources));
        _sources = sources.ToArray();
        _service = service;
        _preferences = preferences;
        _archiveOperations = archiveOperations;
        InitializeComponent();
        cmbFormat.SelectedIndex = (int)format;
        _extension = Options.Extension;
        _initializing = false;
        ThemeManager.ApplyTo(this);
    }

    private async void ArchiveCreateDialog_Shown(object? sender, EventArgs e)
    {
        try
        {
            ThemeManager.ApplyNativeWindow(Handle);
            SetBusy(true);
            using var cancellation = new CancellationTokenSource();
            _creationCancellation = cancellation;
            ArchiveCreationOptions options = Options;
            string? outputFolder = _preferences?.OutputFolder;
            bool appendDateTime = _preferences?.AppendDateTime ?? true;
            string destination = await Task.Run(() => ArchiveCreationService.SuggestDestination(
                _sources, options, cancellation.Token, outputFolder, appendDateTime: appendDateTime), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            txtDestination.Text = destination;
            txtDestination.SelectionStart = txtDestination.TextLength;
            txtDestination.SelectionLength = 0;
            _creationCancellation = null;
            SetBusy(false);
        }
        catch (OperationCanceledException) { CloseAfterCancellation(); }
        catch (Exception ex)
        {
            _creationCancellation = null;
            SetBusy(false);
            ShowError(ex);
        }
    }

    private void cmbFormat_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (cmbFormat.SelectedIndex < 0) return;
        UpdateMethods();
    }

    private void UpdateMethods()
    {
        ArchiveCreationFormat format = (ArchiveCreationFormat)cmbFormat.SelectedIndex;
        cmbMethod.BeginUpdate();
        try
        {
            cmbMethod.Items.Clear();
            foreach (ArchiveCompressionMethod method in ArchiveCreationOptions.Methods(format)) cmbMethod.Items.Add(method);
            cmbMethod.SelectedItem = ArchiveCreationOptions.Default(format).Method;
        }
        finally { cmbMethod.EndUpdate(); }
    }

    private void cmbMethod_Format(object? sender, ListControlConvertEventArgs e)
    {
        if (e.ListItem is ArchiveCompressionMethod.None) e.Value = "(None)";
        else if (e.ListItem is ArchiveCompressionMethod.XZ) e.Value = "xZ";
    }

    private void CompressionChanged(object? sender, EventArgs e)
    {
        if (cmbMethod.SelectedItem is not ArchiveCompressionMethod) return;
        ArchiveCreationOptions options = Options;
        trkLevel.Enabled = options.UsesLevel;
        lblLevelValue.Text = options.UsesLevel ? $"Level {trkLevel.Value} of 9" : "No compression";
        string extension = options.Extension;
        if (!_initializing && txtDestination.Text.EndsWith(_extension, StringComparison.OrdinalIgnoreCase))
            txtDestination.Text = txtDestination.Text[..^_extension.Length] + extension;
        _extension = extension;
    }

    private void btnBrowse_Click(object? sender, EventArgs e)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Choose archive destination",
            FileName = txtDestination.Text,
            Filter = $"Archive (*{Options.Extension})|*{Options.Extension}|All files (*.*)|*.*",
            DefaultExt = Options.Extension.TrimStart('.'),
            AddExtension = true,
            CheckPathExists = false, // Creation also makes missing destination folders.
            OverwritePrompt = false, // Ask once when Create is pressed.
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) txtDestination.Text = dialog.FileName;
    }

    private async void btnCreate_Click(object? sender, EventArgs e)
    {
        try { await CreateArchiveAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task CreateArchiveAsync()
    {
        if (_archiveOperations is { AcceptingNewOperations: false }) { CloseAfterCancellation(); return; }
        if (_creationCancellation is not null) return;
        string destination = txtDestination.Text.Trim();
        if (!Path.IsPathFullyQualified(destination))
        {
            MessageBox.Show(this, "Enter a full destination path including the archive filename.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            txtDestination.Focus();
            return;
        }
        ArchiveCreationOptions options = Options;
        if (!destination.EndsWith(options.Extension, StringComparison.OrdinalIgnoreCase))
        {
            // Keep the extension consistent with the selected container/filter.
            destination += options.Extension;
            txtDestination.Text = destination;
        }
        SetBusy(true);
        using var cancellation = new CancellationTokenSource();
        _creationCancellation = cancellation;
        using var operation = _archiveOperations?.Start("Compressing: " + destination, cancellation.Cancel);
        try
        {
            bool overwrite = await Task.Run(() => File.Exists(destination), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (overwrite)
            {
                RestoreForDecision();
                if (MessageBox.Show(this, $"Replace the existing archive?\n\n{destination}", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2,
                    dangerResult: DialogResult.Yes) != DialogResult.Yes) return;
            }
            var progress = new ArchiveCreationUiProgress(this, update =>
            {
                if (!IsDisposed && !Disposing && ReferenceEquals(_creationCancellation, cancellation)
                    && !cancellation.IsCancellationRequested)
                    ApplyCreationProgress(update);
            });
            var errors = await _service.CreateAsync(_sources, destination, options, overwrite, progress, cancellation.Token);
            if (errors?.HasErrors == true)
            {
                AppLog.Debug(null, "Create archive", errors.GetDetailsForLog());
                ShowErrorSummary(errors);
                return;
            }
            CreatedArchivePath = destination;
            _preferences?.RememberDestination(destination);
            _creationCancellation = null;
            DialogResult = DialogResult.OK;
            if (!Modal) Close();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { CloseAfterCancellation(); }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _creationCancellation = null;
            if (!IsDisposed && !Disposing) SetBusy(false);
        }
    }

    private void ApplyCreationProgress(ArchiveCreationProgress update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (InvokeRequired)
        {
            BeginInvoke((MethodInvoker)(() => ApplyCreationProgress(update)));
            return;
        }

        lblStatus.Text = update.Message;
        bool determinate = update.Percentage.HasValue;
        prgCreation.MarqueeAnimationSpeed = determinate ? 0 : 30;
        prgCreation.Style = determinate ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
        prgCreation.Value = Math.Clamp(update.Percentage ?? 0, prgCreation.Minimum, prgCreation.Maximum);
        lblProgress.Text = determinate ? $"{prgCreation.Value}% complete" : string.Empty;
        lblProgress.Visible = determinate;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ArchiveWindowIdentity.Apply(Handle);
    }

    private void SetBusy(bool busy)
    {
        // Disabling the container makes Windows paint every child label with
        // system disabled colours, which are unreadable on a dark background.
        // Keep labels and the read-only destination in the normal theme.
        txtDestination.ReadOnly = busy;
        btnBrowse.Enabled = !busy;
        cmbFormat.Enabled = !busy;
        cmbMethod.Enabled = !busy;
        trkLevel.Enabled = !busy && Options.UsesLevel;
        btnCreate.Enabled = !busy && (_archiveOperations?.AcceptingNewOperations ?? true);
        btnCancel.Enabled = true;
        lblStatus.Text = busy ? "Preparing archive…" : string.Empty;
        lblProgress.Text = string.Empty;
        lblProgress.Visible = false;
        prgCreation.Visible = busy;
        prgCreation.Style = ProgressBarStyle.Marquee;
        prgCreation.Value = prgCreation.Minimum;
        prgCreation.MarqueeAnimationSpeed = busy ? 30 : 0;
    }

    private void btnCancel_Click(object? sender, EventArgs e)
    {
        if (_creationCancellation is null) { CloseAfterCancellation(); return; }
        _creationCancellation.Cancel();
        btnCancel.Enabled = false;
        lblStatus.Text = "Cancelling…";
    }

    internal void MainWindowClosed(ArchiveOperationManager operations)
    {
        if (!ReferenceEquals(_archiveOperations, operations)) return;
        btnCreate.Enabled = false;
        if (_creationCancellation is null) CloseAfterCancellation();
    }

    private void ArchiveCreateDialog_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_creationCancellation is null) return;
        e.Cancel = true;
        btnCancel_Click(sender, EventArgs.Empty);
    }

    private void CloseAfterCancellation()
    {
        _creationCancellation = null;
        DialogResult = DialogResult.Cancel;
        if (!Modal) Close();
    }

    private void ShowError(Exception ex)
    {
        AppLog.Warn(ex, "Create archive");
        if (!IsDisposed && !Disposing)
        {
            RestoreForDecision();
            MessageBox.Show(this, ex.Message, "Unable to create archive", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowErrorSummary(OperationErrorAggregator errors)
    {
        if (!IsDisposed && !Disposing)
        {
            RestoreForDecision();
            using var summaryForm = new OperationErrorSummaryForm(
                errors,
                "Archive creation",
                () => AppLog.OpenLogFile());
            
            summaryForm.ShowDialog(this);
        }
    }

    private void RestoreForDecision()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
    }
}
