using System.Drawing;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MultiExplorer;

internal sealed partial class OperationProgressForm : OperationDialogForm
{
    private const int WmQueryEndSession = 0x0011;
    private const int WmEndSession = 0x0016;
    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;
    private const int WindowClientWidth = 560;
    private const int ExpandedRowHeight = 326;
    private const int MaximumVisibleRows = 3;

    private readonly FlowLayoutPanel _rowsPanel;
    private readonly Dictionary<Guid, OperationProgressRow> _rows = [];
    private readonly HashSet<Guid> _dismissedOperations = [];
    private OperationWindowPlacement? _placement;
    private Point _moveStartLocation;
    // Set once the user drags (or keyboard-moves) the window. From then on the
    // window keeps that position instead of re-centring on the main window.
    private bool _userPositioned;

    internal event EventHandler<Guid>? CancellationRequested;
    internal event EventHandler<Guid>? PauseRequested;
    internal event EventHandler<Guid>? ResumeRequested;
    internal event EventHandler? ShutdownRequested;

    internal OperationProgressForm()
    {
        InitializeComponent();
        Text = "0% complete";
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);

        _rowsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = ThemeManager.Background,
            Padding = Padding.Empty,
        };
        _rowsPanel.Resize += (_, _) => ResizeRows();

        Controls.Add(_rowsPanel);
        ClientSize = new Size(WindowClientWidth, ExpandedRowHeight);
    }

    protected override bool ShowWithoutActivation => true;

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmQueryEndSession)
        {
            ShutdownRequested?.Invoke(this, EventArgs.Empty);
            message.Result = (IntPtr)1;
            return;
        }

        if (message.Msg == WmEndSession && message.WParam != IntPtr.Zero)
        {
            ShutdownRequested?.Invoke(this, EventArgs.Empty);
            message.Result = IntPtr.Zero;
            return;
        }

        if (message.Msg == WmEnterSizeMove)
            _moveStartLocation = Location;
        else if (message.Msg == WmExitSizeMove && Location != _moveStartLocation)
            _userPositioned = true;

        base.WndProc(ref message);
    }

    internal void UpdateOperations(
        IReadOnlyList<FileOperationState> operations,
        OperationWindowPlacement? placement)
    {
        ArgumentNullException.ThrowIfNull(operations);
        int previousRowCount = _rows.Count;
        bool placementChanged = placement is not null
            && !ReferenceEquals(_placement, placement);
        if (placement is not null)
            _placement = placement;

        FileOperationState[] orderedOperations = operations
            .OrderBy(static state => state.CreatedUtc)
            .ThenBy(static state => state.Id)
            .ToArray();
        HashSet<Guid> activeIds = operations.Select(static state => state.Id).ToHashSet();
        foreach (Guid removedId in _rows.Keys.Where(id => !activeIds.Contains(id)).ToArray())
        {
            OperationProgressRow row = _rows[removedId];
            _rows.Remove(removedId);
            _rowsPanel.Controls.Remove(row);
            row.Dispose();
            _dismissedOperations.Remove(removedId);
        }

        bool addedOperation = false;
        for (int index = 0; index < orderedOperations.Length; index++)
        {
            FileOperationState state = orderedOperations[index];
            if (!_rows.TryGetValue(state.Id, out OperationProgressRow? row))
            {
                row = new OperationProgressRow(state.Id);
                row.CancellationRequested += OnRowCancellationRequested;
                row.PauseRequested += OnRowPauseRequested;
                row.ResumeRequested += OnRowResumeRequested;
                row.DetailsVisibilityChanged += OnRowDetailsVisibilityChanged;
                _rows.Add(state.Id, row);
                _rowsPanel.Controls.Add(row);
                addedOperation = true;
            }

            row.UpdateState(state);
            _rowsPanel.Controls.SetChildIndex(row, index);
        }

        UpdateWindowTitle(orderedOperations);
        if (operations.Count == 0)
        {
            Hide();
            WindowState = FormWindowState.Normal;
            _dismissedOperations.Clear();
            _placement = null;
            return;
        }

        if (_rows.Count != previousRowCount || placementChanged)
            UpdateWindowSizeAndPosition(reposition: true);
        if (addedOperation)
            _dismissedOperations.Clear();
        bool hasVisiblePopup = HasVisibleOwnedPopup();
        IntPtr confirmation = OperationConfirmationWindow.FindVisible();
        // A fast scan may open its dialog before the delayed progress window is
        // first shown. Wait until the choice is made instead of raising its owner.
        if (!Visible && !hasVisiblePopup && confirmation == IntPtr.Zero
            && operations.Any(state => !_dismissedOperations.Contains(state.Id)))
            ShowWithoutTakingFocus();
        else if (OperationWindowPromotionPolicy.ShouldReassertProgressWindow(
                     Visible, hasVisiblePopup))
            ReassertWindowOrder(confirmation);
    }

    internal void ShowFailure(
        FileOperationRequest request,
        FileOperationState state)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);

        if (request.WindowPlacement is not null)
        {
            _placement = request.WindowPlacement;
            UpdateWindowSizeAndPosition(reposition: true);
        }

        bool wasVisible = Visible;
        if (!wasVisible)
            ShowWithoutTakingFocus();
        try
        {
            MessageBox.Show(
                this,
                FileOperationFailurePresentation.CreateMessage(state, request),
                "File operation failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error,
                MessageBoxDefaultButton.Button1);
        }
        finally
        {
            if (!wasVisible)
                Hide();
        }
    }

    private void UpdateWindowTitle(IReadOnlyList<FileOperationState> operations)
    {
        if (operations.Count == 0)
        {
            Text = "File operations";
            return;
        }

        int percentage = (int)Math.Round(operations.Average(
            static state => OperationProgressMath.CalculatePercentage(state)));
        if (operations.Count == 1 && operations[0].Phase != FileOperationPhase.Transferring)
        {
            Text = operations[0].Phase switch
            {
                FileOperationPhase.Scanning => "Checking files and folders…",
                FileOperationPhase.AwaitingDecision => "Waiting for your choice…",
                FileOperationPhase.Finalizing => "Finishing folders…",
                _ => "Preparing to copy…",
            };
            return;
        }
        Text = operations.All(static state => state.Status == FileOperationStatus.Paused)
            ? $"Paused - {percentage}% complete"
            : $"{percentage}% complete";
    }

    private void ShowWithoutTakingFocus()
    {
        Show();
        ReassertWindowOrder(OperationConfirmationWindow.FindVisible(), positionInitially: true);
    }

    private void ReassertWindowOrder(IntPtr confirmation, bool positionInitially = false)
    {
        OperationWindowOrder.KeepAbove(Handle,
            OperationWindowOrder.FindOwner(_placement), positionInitially);
        // Deletion confirmations belong to the main process, so OwnedForms
        // cannot see them. Keep refreshing progress below those dialogs.
        if (confirmation != IntPtr.Zero)
            OperationWindowOrder.KeepBelow(Handle, confirmation);
    }

    private bool HasVisibleOwnedPopup()
    {
        // GetLastActivePopup can return the owner when a visible choice dialog
        // isn't active. Managed ownership tracks both of our decision dialogs.
        if (OwnedForms.Any(static form => form.Visible)) return true;
        IntPtr popup = GetLastActivePopup(Handle);
        return popup != IntPtr.Zero
            && popup != Handle
            && IsWindowVisible(popup);
    }

    private void OnRowCancellationRequested(object? sender, EventArgs e)
    {
        if (sender is OperationProgressRow row)
            CancellationRequested?.Invoke(this, row.OperationId);
    }

    private void OnRowPauseRequested(object? sender, EventArgs e)
    {
        if (sender is OperationProgressRow row)
            PauseRequested?.Invoke(this, row.OperationId);
    }

    private void OnRowResumeRequested(object? sender, EventArgs e)
    {
        if (sender is OperationProgressRow row)
            ResumeRequested?.Invoke(this, row.OperationId);
    }

    private void OnRowDetailsVisibilityChanged(object? sender, EventArgs e) =>
        UpdateWindowSizeAndPosition(reposition: false);

    private void UpdateWindowSizeAndPosition(bool reposition)
    {
        OperationProgressRow[] orderedRows = _rowsPanel.Controls
            .OfType<OperationProgressRow>()
            .Take(MaximumVisibleRows)
            .ToArray();
        int clientHeight = orderedRows.Length == 0
            ? LogicalToDeviceUnits(ExpandedRowHeight)
            : orderedRows.Sum(static row => row.Height);
        int nonClientHeight = Math.Max(0, Height - ClientSize.Height);
        if (_placement is { WorkAreaHeight: > 0 })
        {
            int maximumClientHeight = Math.Max(
                LogicalToDeviceUnits(124),
                _placement.WorkAreaHeight - nonClientHeight - LogicalToDeviceUnits(8));
            clientHeight = Math.Min(clientHeight, maximumClientHeight);
        }
        ClientSize = new Size(LogicalToDeviceUnits(WindowClientWidth), clientHeight);
        ResizeRows();

        if (_userPositioned)
            KeepUserPositionOnScreen();
        else if (reposition && _placement is not null
            && _placement.TryCalculateLocation(Width, Height, out int x, out int y))
            Location = new Point(x, y);
    }

    private void KeepUserPositionOnScreen()
    {
        // Resizing keeps the top-left corner. Only nudge the window back if the
        // new height (or a removed monitor) would leave part of it off screen.
        Rectangle workArea = Screen.FromRectangle(Bounds).WorkingArea;
        int x = Math.Clamp(Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
        int y = Math.Clamp(Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));
        if (x != Left || y != Top)
            Location = new Point(x, y);
    }

    private void ResizeRows()
    {
        bool requiresScrollBar = _rows.Values.Sum(static row => row.Height)
            > _rowsPanel.ClientSize.Height;
        int availableWidth = Math.Max(1, _rowsPanel.ClientSize.Width
            - (requiresScrollBar ? SystemInformation.VerticalScrollBarWidth : 0));
        foreach (OperationProgressRow row in _rows.Values)
            row.Width = availableWidth;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.WindowsShutDown)
        {
            ShutdownRequested?.Invoke(this, EventArgs.Empty);
            base.OnFormClosing(e);
            return;
        }

        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _dismissedOperations.UnionWith(_rows.Keys);
            Hide();
            return;
        }

        base.OnFormClosing(e);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetLastActivePopup(IntPtr owner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);
}

internal sealed class OperationProgressRow : UserControl
{
    private const int ExpandedHeight = 326;
    private const int CollapsedHeight = 124;
    // Remaining time must ignore bursts caused by differently sized files. A
    // short window makes the estimate swing between very low and very high
    // values, so it uses a longer horizon than the live speed graph.
    private const long RemainingTimeStaleMilliseconds = 2_000;

    private readonly LinkLabel _summary;
    private readonly Label _percentage;
    private readonly OperationPerformanceGraph _performanceGraph;
    private readonly OperationPreparationProgress _preparationProgress;
    private readonly Label _currentItem;
    private readonly Label _timeRemaining;
    private readonly Label _itemsRemaining;
    private readonly OperationCommandButton _pause;
    private readonly OperationCommandButton _cancel;
    private readonly OperationDetailsSeparator _detailsSeparator;
    private readonly OperationDetailsToggle _detailsToggle;
    private readonly ThemedToolTip _toolTip = new();
    private readonly OperationRateAverage _rateAverage = new(
        TimeSpan.FromSeconds(2));
    private readonly OperationRateAverage _remainingTimeAverage = new(
        TimeSpan.FromSeconds(15));
    private readonly Func<long> _getTimestampMilliseconds;
    private long _lastRateTimestamp = -1;
    private double? _remainingTimeRate;
    private ulong _rateTotalWork;
    private bool _byteProgressIsEstimated = true;
    private ProgressMeasurement _measurementKind;
    private FileOperationStatus _lastStatus;
    private double _maximumDisplayedPercentage;
    private bool _wasPaused;
    private bool _expanded = true;
    private bool _preparing;

    internal Guid OperationId { get; }
    internal event EventHandler? CancellationRequested;
    internal event EventHandler? PauseRequested;
    internal event EventHandler? ResumeRequested;
    internal event EventHandler? DetailsVisibilityChanged;

    internal OperationProgressRow(Guid operationId, Func<long>? getTimestampMilliseconds = null)
    {
        OperationId = operationId;
        _getTimestampMilliseconds = getTimestampMilliseconds ?? (static () => Environment.TickCount64);
        AutoScaleMode = AutoScaleMode.None;
        Height = ExpandedHeight;
        Margin = Padding.Empty;
        Padding = new Padding(34, 0, 34, 0);
        BackColor = ThemeManager.Background;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

        _summary = new LinkLabel
        {
            AutoEllipsis = true,
            LinkBehavior = LinkBehavior.NeverUnderline,
            LinkColor = ThemeManager.AccentText,
            ActiveLinkColor = ThemeManager.AccentText,
            VisitedLinkColor = ThemeManager.AccentText,
            UseMnemonic = false,
            Location = new Point(34, 14),
            Height = 21,
            TabStop = false,
        };
        _percentage = new Label
        {
            AutoEllipsis = true,
            UseMnemonic = false,
            Font = new Font("Segoe UI", 13F, FontStyle.Regular, GraphicsUnit.Point),
            Location = new Point(34, 40),
            Height = 31,
        };
        _performanceGraph = new OperationPerformanceGraph
        {
            Location = new Point(34, 77),
            Height = 101,
        };
        _preparationProgress = new OperationPreparationProgress
        {
            MarqueeAnimationSpeed = 30,
            AccessibleName = "Checking files and folders", Visible = false,
        };
        _currentItem = CreateDetailLabel(193);
        _timeRemaining = CreateDetailLabel(216);
        _itemsRemaining = CreateDetailLabel(239);

        _pause = new OperationCommandButton
        {
            Command = OperationCommandIcon.Pause,
            Size = new Size(30, 30),
            AccessibleName = "Pause operation",
        };
        _pause.Click += (_, _) =>
        {
            if (_lastStatus == FileOperationStatus.Paused)
                ResumeRequested?.Invoke(this, EventArgs.Empty);
            else
                PauseRequested?.Invoke(this, EventArgs.Empty);
        };
        _cancel = new OperationCommandButton
        {
            Command = OperationCommandIcon.Cancel,
            Size = new Size(30, 30),
            AccessibleName = "Cancel operation",
        };
        _cancel.Click += (_, _) => CancellationRequested?.Invoke(this, EventArgs.Empty);
        _toolTip.SetToolTip(_pause, "Pause operation");
        _toolTip.SetToolTip(_cancel, "Cancel operation");

        _detailsSeparator = new OperationDetailsSeparator
        {
            Location = new Point(0, 273),
            Height = 1,
        };
        _detailsToggle = new OperationDetailsToggle
        {
            Expanded = true,
            Location = new Point(34, 274),
            Height = 51,
        };
        _detailsToggle.Click += (_, _) => SetExpanded(!_expanded);

        Controls.AddRange([
            _summary,
            _percentage,
            _performanceGraph,
            _preparationProgress,
            _currentItem,
            _timeRemaining,
            _itemsRemaining,
            _pause,
            _cancel,
            _detailsSeparator,
            _detailsToggle,
        ]);
        Resize += (_, _) => LayoutControls();
        LayoutControls();
    }

    private static Label CreateDetailLabel(int top) => new()
    {
        AutoEllipsis = true,
        UseMnemonic = false,
        Location = new Point(34, top),
        Height = 21,
    };

    internal void UpdateState(FileOperationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        UpdateSummary(state);

        _maximumDisplayedPercentage = Math.Max(_maximumDisplayedPercentage,
            OperationProgressMath.CalculatePrecisePercentage(state));
        int percentage = (int)Math.Round(_maximumDisplayedPercentage);
        _percentage.Text = state.Status switch
        {
            FileOperationStatus.Paused => $"Paused - {percentage}% complete",
            FileOperationStatus.Cancelling => $"Cancelling - {percentage}% complete",
            _ when state.Phase == FileOperationPhase.Finalizing && !state.IsTerminal => "Finishing folders…",
            _ => $"{percentage}% complete",
        };
        _preparing = !state.IsTerminal && state.Phase is FileOperationPhase.Scanning
            or FileOperationPhase.AwaitingDecision or FileOperationPhase.Preparing;
        _performanceGraph.Visible = _expanded && !_preparing;
        _preparationProgress.Visible = _expanded && _preparing;
        if (_preparing)
        {
            _percentage.Text = state.Status == FileOperationStatus.Cancelling
                ? "Cancelling…" : state.Status == FileOperationStatus.Paused
                ? "Paused" : state.Phase switch
                {
                    FileOperationPhase.Scanning => "Checking files and folders…",
                    FileOperationPhase.AwaitingDecision => "Waiting for your choice…",
                    _ => "Preparing to copy…",
                };
            _preparationProgress.MarqueeAnimationSpeed =
                state.Phase == FileOperationPhase.AwaitingDecision
                || state.Status == FileOperationStatus.Paused ? 0 : 30;
        }
        _performanceGraph.SetCompletionPercentage(_maximumDisplayedPercentage,
            animate: !state.IsTerminal && state.Status != FileOperationStatus.Paused);

        string currentItem = string.IsNullOrWhiteSpace(state.CurrentItem)
            ? "Preparing…"
            : Path.GetFileName(state.CurrentItem);
        _currentItem.Text = $"Name: {currentItem}";
        _toolTip.SetToolTip(_currentItem, state.CurrentItem);

        if (_preparing)
        {
            ResetRateAverage();
            _timeRemaining.Text = state.Phase == FileOperationPhase.Preparing
                ? "Preparing the selected items…"
                : $"Checked: {state.ScannedFiles:N0} files and {state.ScannedFolders:N0} folders";
            _itemsRemaining.Text = state.Phase == FileOperationPhase.Preparing
                ? "Copying has not started yet."
                : state.Kind == FileOperationKind.DeletePermanently
                ? "Deletion has not started yet."
                : $"Conflicts found: {state.Conflicts:N0}";
        }
        else
        {
            UpdatePerformance(state);
            UpdateRemainingDetails(state);
        }

        _cancel.Enabled = state.Status is FileOperationStatus.Queued
            or FileOperationStatus.Running or FileOperationStatus.Paused;
        _pause.Enabled = state.Status == FileOperationStatus.Paused
            || !_preparing && state.Status == FileOperationStatus.Running;
        bool paused = state.Status == FileOperationStatus.Paused;
        _pause.Command = paused
            ? OperationCommandIcon.Resume
            : OperationCommandIcon.Pause;
        _pause.AccessibleName = paused ? "Resume operation" : "Pause operation";
        _toolTip.SetToolTip(_pause, paused ? "Resume operation" : "Pause operation");
        _lastStatus = state.Status;
    }

    private void UpdateSummary(FileOperationState state)
    {
        string action = state.Kind switch
        {
            FileOperationKind.Copy => "Copying",
            FileOperationKind.Move => "Moving",
            FileOperationKind.Delete => "Deleting",
            FileOperationKind.DeletePermanently => "Permanently deleting",
            _ => "Processing",
        };
        if (state.Kind == FileOperationKind.Copy && state.Phase is FileOperationPhase.Scanning
            or FileOperationPhase.AwaitingDecision or FileOperationPhase.Preparing)
            action = "Preparing to copy";
        string source = state.SourceDisplayName ?? "selected location";
        string count = state.TotalItems.ToString("N0", CultureInfo.CurrentCulture);
        string itemWord = state.TotalItems == 1 ? "item" : "items";
        string qualifier = state.ItemCountIsComplete ? string.Empty : "selected ";
        string prefix = $"{action} {count} {qualifier}{itemWord} from ";
        string destination = state.DestinationDisplayName ?? string.Empty;
        string suffix = state.Kind is FileOperationKind.Copy or FileOperationKind.Move
            && destination.Length > 0
                ? $" to {destination}"
                : string.Empty;

        _summary.Text = prefix + source + suffix;
        _summary.Links.Clear();
        _summary.Links.Add(prefix.Length, source.Length);
        if (suffix.Length > 0)
        {
            int destinationStart = prefix.Length + source.Length + 4;
            _summary.Links.Add(destinationStart, destination.Length);
        }
    }

    private void UpdatePerformance(FileOperationState state)
    {
        ProgressMeasurement measurementKind = state.Phase != FileOperationPhase.Finalizing && state.TotalBytes > 0
            && state.Kind is FileOperationKind.Copy or FileOperationKind.Move
                ? ProgressMeasurement.Bytes
                : ProgressMeasurement.Items;
        double measurement = measurementKind switch
        {
            ProgressMeasurement.Bytes => state.BytesCompleted,
            _ => OperationProgressMath.GetCompletedItemsForRate(state),
        };

        if (measurementKind != _measurementKind
            || measurementKind == ProgressMeasurement.Bytes
                && _byteProgressIsEstimated != state.ByteProgressIsEstimated)
        {
            ResetRateAverage();
            _measurementKind = measurementKind;
            _performanceGraph.ResetRates();
        }
        else if (measurementKind == ProgressMeasurement.Bytes && state.ByteProgressIsEstimated
            && _rateTotalWork > 0 && _rateTotalWork != state.TotalWork)
        {
            // A revised Shell workload can change estimated bytes without
            // transferring data. Start a fresh rate window for the new scale.
            ResetRateAverage();
        }
        _rateTotalWork = state.TotalWork;
        _byteProgressIsEstimated = state.ByteProgressIsEstimated;

        long now = _getTimestampMilliseconds();
        if (state.Status == FileOperationStatus.Paused)
        {
            _wasPaused = true;
            ResetRateAverage();
            _measurementKind = measurementKind;
            _performanceGraph.SetPaused(true);
            return;
        }

        if (_wasPaused)
        {
            _wasPaused = false;
            ResetRateAverage();
            _measurementKind = measurementKind;
            _performanceGraph.SetRate(0);
        }

        _performanceGraph.SetPaused(false);
        long timestamp = state.ProgressTimestampMilliseconds > 0
            ? Math.Min(now, state.ProgressTimestampMilliseconds) : now;
        if (timestamp >= _lastRateTimestamp)
        {
            _rateAverage.AddSample(timestamp, measurement);
            _remainingTimeAverage.AddSample(timestamp, measurement);
            _lastRateTimestamp = timestamp;
        }
        double? averageRate = _rateAverage.GetRate(now);
        _remainingTimeRate = _remainingTimeAverage.GetRate(
            now, minimumElapsedMilliseconds: 1_000);
        if (averageRate is null)
        {
            _performanceGraph.SetRate(0);
            _performanceGraph.SetRateText("Speed: Calculating…");
            return;
        }

        _performanceGraph.SetRate(averageRate.Value);
        _performanceGraph.SetRateText(measurementKind switch
        {
            ProgressMeasurement.Bytes => state.ByteProgressIsEstimated
                ? $"Speed: About {FormatByteRate(averageRate.Value)}"
                : $"Speed: {FormatByteRate(averageRate.Value)}",
            _ when state.Phase == FileOperationPhase.Finalizing => $"Speed: {averageRate.Value:0} folders/s",
            _ => $"Speed: {averageRate.Value:0} items/s",
        });
    }

    private void ResetRateAverage()
    {
        _rateAverage.Reset();
        _remainingTimeAverage.Reset();
        _lastRateTimestamp = -1;
        _remainingTimeRate = null;
    }

    private void UpdateRemainingDetails(FileOperationState state)
    {
        int? remainingItems = OperationProgressMath.GetRemainingItemCount(state);
        ulong? estimatedRemainingItems =
            OperationProgressMath.EstimateRemainingPermanentDeleteItems(state);
        ulong remainingBytes = state.TotalBytes > state.BytesCompleted
            ? state.TotalBytes - state.BytesCompleted
            : 0;

        _itemsRemaining.Text = remainingItems is int count
            ? (state.Phase == FileOperationPhase.Finalizing ? "Folders remaining: " : "Items remaining: ")
                + count.ToString("N0", CultureInfo.CurrentCulture)
                + (state.TotalBytes > 0 && state.Phase != FileOperationPhase.Finalizing
                    ? $" ({(state.ByteProgressIsEstimated ? "about " : string.Empty)}{FormatByteSize(remainingBytes)})"
                    : string.Empty)
            : estimatedRemainingItems is ulong estimate
                ? $"Items remaining: About {estimate.ToString("N0", CultureInfo.CurrentCulture)}"
            : state.ProcessedItems > 0
                ? $"Items remaining: Calculating… ({state.ProcessedItems.ToString("N0", CultureInfo.CurrentCulture)} deleted)"
            : "Items remaining: Calculating…";

        if (state.Status == FileOperationStatus.Paused
            && !string.IsNullOrEmpty(_timeRemaining.Text)
            && !_timeRemaining.Text.EndsWith("Calculating…", StringComparison.Ordinal))
            return;

        double? rate = _lastRateTimestamp >= 0
            && _getTimestampMilliseconds() - _lastRateTimestamp
                <= RemainingTimeStaleMilliseconds
                ? _remainingTimeRate : null;
        double? remainingWork = _measurementKind switch
        {
            ProgressMeasurement.Bytes when remainingBytes > 0 => remainingBytes,
            ProgressMeasurement.Items when remainingItems is > 0 => remainingItems.Value,
            ProgressMeasurement.Items when estimatedRemainingItems is > 0 =>
                estimatedRemainingItems.Value,
            _ => null,
        };
        _timeRemaining.Text = state.Status == FileOperationStatus.Completed
            ? "Time remaining: About 0 seconds"
            : remainingWork is > 0 && rate is > 0.01
                ? $"Time remaining: {FormatRemainingTime(remainingWork.Value / rate.Value)}"
                : "Time remaining: Calculating…";
    }

    private static string FormatRemainingTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            return "Calculating…";
        if (seconds < 60)
            return $"About {Math.Max(1, (int)Math.Ceiling(seconds))} seconds";
        if (seconds < 3600)
            return $"About {Math.Max(1, (int)Math.Ceiling(seconds / 60))} minutes";

        int hours = Math.Max(1, (int)Math.Floor(seconds / 3600));
        int minutes = (int)Math.Ceiling(seconds % 3600 / 60);
        return minutes == 0
            ? $"About {hours} {(hours == 1 ? "hour" : "hours")}" 
            : $"About {hours} {(hours == 1 ? "hour" : "hours")} and {minutes} minutes";
    }

    private static string FormatByteRate(double bytesPerSecond)
    {
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s", "TB/s"];
        int unitIndex = 0;
        while (bytesPerSecond >= 1024 && unitIndex < units.Length - 1)
        {
            bytesPerSecond /= 1024;
            unitIndex++;
        }

        string format = bytesPerSecond >= 10 ? "0" : "0.0";
        return $"{bytesPerSecond.ToString(format, CultureInfo.CurrentCulture)} {units[unitIndex]}";
    }

    private static string FormatByteSize(ulong bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        string format = unitIndex == 0 || value >= 10 ? "0" : "0.0";
        return $"{value.ToString(format, CultureInfo.CurrentCulture)} {units[unitIndex]}";
    }

    private void SetExpanded(bool expanded)
    {
        if (_expanded == expanded)
            return;

        _expanded = expanded;
        _performanceGraph.Visible = expanded && !_preparing;
        _preparationProgress.Visible = expanded && _preparing;
        _currentItem.Visible = expanded;
        _timeRemaining.Visible = expanded;
        _itemsRemaining.Visible = expanded;
        _detailsToggle.Expanded = expanded;
        LayoutControls();
        DetailsVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LayoutControls()
    {
        int horizontalInset = ScaleLogical(34);
        Padding = new Padding(horizontalInset, 0, horizontalInset, 0);
        int contentWidth = Math.Max(1, ClientSize.Width - Padding.Horizontal);
        int buttonSize = ScaleLogical(30);
        int buttonTop = ScaleLogical(38);
        _cancel.SetBounds(
            ClientSize.Width - Padding.Right - buttonSize,
            buttonTop,
            buttonSize,
            buttonSize);
        _pause.SetBounds(
            _cancel.Left - buttonSize - ScaleLogical(8),
            buttonTop,
            buttonSize,
            buttonSize);
        _summary.SetBounds(
            Padding.Left, ScaleLogical(14), contentWidth, ScaleLogical(21));
        _percentage.SetBounds(
            Padding.Left,
            ScaleLogical(40),
            Math.Max(1, _pause.Left - Padding.Left - ScaleLogical(8)),
            ScaleLogical(31));
        _performanceGraph.SetBounds(
            Padding.Left, ScaleLogical(77), contentWidth, ScaleLogical(101));
        _preparationProgress.SetBounds(
            Padding.Left, ScaleLogical(111), contentWidth, ScaleLogical(22));
        _currentItem.SetBounds(
            Padding.Left, ScaleLogical(193), contentWidth, ScaleLogical(21));
        _timeRemaining.SetBounds(
            Padding.Left, ScaleLogical(216), contentWidth, ScaleLogical(21));
        _itemsRemaining.SetBounds(
            Padding.Left, ScaleLogical(239), contentWidth, ScaleLogical(21));

        int separatorTop = ScaleLogical(_expanded ? 273 : 75);
        _detailsSeparator.SetBounds(
            0, separatorTop, ClientSize.Width, Math.Max(1, ScaleLogical(1)));
        _detailsToggle.SetBounds(
            Padding.Left,
            ScaleLogical(_expanded ? 274 : 76),
            contentWidth,
            ScaleLogical(_expanded ? 51 : 47));
        Height = ScaleLogical(_expanded ? ExpandedHeight : CollapsedHeight);
    }

    private int ScaleLogical(int value) =>
        (int)Math.Round(value * DeviceDpi / 96D);

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LayoutControls();
        DetailsVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _toolTip.Dispose();
        base.Dispose(disposing);
    }

    private enum ProgressMeasurement
    {
        Items,
        Bytes,
    }
}

internal enum OperationCommandIcon
{
    Pause,
    Resume,
    Cancel,
}

internal sealed class OperationCommandButton : Control
{
    private OperationCommandIcon _command;
    private bool _hovered;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal OperationCommandIcon Command
    {
        get => _command;
        set
        {
            if (_command == value)
                return;
            _command = value;
            Invalidate();
        }
    }

    internal OperationCommandButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable
                 | ControlStyles.UserPaint, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_hovered && Enabled)
        {
            using var hover = new SolidBrush(ThemeManager.Hover);
            e.Graphics.FillRectangle(hover, ClientRectangle);
        }

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Color color = Enabled ? ThemeManager.Text : ThemeManager.MutedText;
        float scale = DeviceDpi / 96F;
        float centerX = ClientSize.Width / 2F;
        float centerY = ClientSize.Height / 2F;
        using var pen = new Pen(color, Math.Max(1.5F, 1.5F * scale))
        {
            StartCap = LineCap.Square,
            EndCap = LineCap.Square,
        };
        using var brush = new SolidBrush(color);

        switch (Command)
        {
            case OperationCommandIcon.Pause:
                float barWidth = Math.Max(2F, 2.5F * scale);
                float barHeight = 12F * scale;
                float gap = 3F * scale;
                e.Graphics.FillRectangle(brush,
                    centerX - gap - barWidth, centerY - barHeight / 2, barWidth, barHeight);
                e.Graphics.FillRectangle(brush,
                    centerX + gap, centerY - barHeight / 2, barWidth, barHeight);
                break;
            case OperationCommandIcon.Resume:
                float halfHeight = 7F * scale;
                PointF[] triangle =
                [
                    new(centerX - 4F * scale, centerY - halfHeight),
                    new(centerX - 4F * scale, centerY + halfHeight),
                    new(centerX + 7F * scale, centerY),
                ];
                e.Graphics.FillPolygon(brush, triangle);
                break;
            case OperationCommandIcon.Cancel:
                float radius = 5.5F * scale;
                e.Graphics.DrawLine(pen,
                    centerX - radius, centerY - radius, centerX + radius, centerY + radius);
                e.Graphics.DrawLine(pen,
                    centerX + radius, centerY - radius, centerX - radius, centerY + radius);
                break;
        }

        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), ForeColor, BackColor);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
            Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
        }
    }
}

internal sealed class OperationDetailsToggle : Control
{
    private bool _expanded;
    private bool _hovered;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value)
                return;
            _expanded = value;
            AccessibleName = value ? "Fewer details" : "More details";
            Invalidate();
        }
    }

    internal OperationDetailsToggle()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable
                 | ControlStyles.UserPaint, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_hovered)
        {
            using var hover = new SolidBrush(ThemeManager.Hover);
            e.Graphics.FillRectangle(hover, ClientRectangle);
        }

        float scale = DeviceDpi / 96F;
        float left = 7F * scale;
        float centerY = ClientSize.Height / 2F;
        float halfWidth = 5F * scale;
        float halfHeight = 3F * scale;
        PointF[] chevron = Expanded
            ?
            [
                new(left, centerY + halfHeight),
                new(left + halfWidth, centerY - halfHeight),
                new(left + halfWidth * 2, centerY + halfHeight),
            ]
            :
            [
                new(left, centerY - halfHeight),
                new(left + halfWidth, centerY + halfHeight),
                new(left + halfWidth * 2, centerY - halfHeight),
            ];
        using var pen = new Pen(ThemeManager.MutedText, Math.Max(1F, scale));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen, chevron);

        int textLeft = (int)Math.Round(29F * scale);
        TextRenderer.DrawText(
            e.Graphics,
            Expanded ? "Fewer details" : "More details",
            Font,
            new Rectangle(textLeft, 0, Math.Max(1, Width - textLeft), Height),
            ThemeManager.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), ForeColor, BackColor);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
            Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
        }
    }
}

internal sealed class OperationPerformanceGraph : Control
{
    private const int AnimationIntervalMilliseconds = 15;
    private const int HistoryIntervalMilliseconds = 50;
    private const double AnimationResponseMilliseconds = 180;
    private const double ProgressResponseMilliseconds = 90;
    private const double ScaleResponseMilliseconds = 250;
    private const double ScaleHeadroom = 1.15;
    private const float HistoryCurveTension = 0.15F;
    private readonly OperationGraphHistory _history = new();
    private readonly OperationGraphSample[] _sampleBuffer = new OperationGraphSample[OperationGraphHistory.MaximumBuckets + 3];
    private readonly PointF[] _pointBuffer = new PointF[OperationGraphHistory.MaximumBuckets + 3];
    private readonly PointF[] _fillBuffer = new PointF[4];
    private readonly GraphicsPath _historyPath = new();
    private readonly System.Windows.Forms.Timer _animationTimer;
    private double _displayMaximum = 1;
    private double _targetValue;
    private double _displayedValue;
    private double _rateVelocity;
    private double _peakValue;
    private string _rateText = "Speed: Calculating…";
    private long _lastAnimationTick;
    private double _completionPercentage;
    private double _targetCompletionPercentage;
    private double _completionVelocity;
    private double _historySampleElapsed;
    private bool _paused;

    internal double DisplayedRate => _displayedValue;

    internal OperationPerformanceGraph()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw
                 | ControlStyles.UserPaint, true);
        BackColor = ThemeManager.Background;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        TabStop = false;
        _animationTimer = new System.Windows.Forms.Timer
        {
            Interval = AnimationIntervalMilliseconds,
        };
        _animationTimer.Tick += OnAnimationTick;
        UpdateAnimationTimer();
    }

    internal void SetCompletionPercentage(double percentage, bool animate = true)
    {
        if (!double.IsFinite(percentage)) return;
        percentage = Math.Clamp(percentage, 0, 100);
        _targetCompletionPercentage = percentage;
        if (!animate || _paused || !Visible)
        {
            _completionPercentage = percentage;
            _completionVelocity = 0;
            Invalidate();
        }
    }

    internal void SetRateText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.Equals(_rateText, text, StringComparison.Ordinal))
            return;
        _rateText = text;
        Invalidate();
    }

    internal void SetRate(double value) =>
        _targetValue = Math.Max(0, value);

    internal void ResetRates()
    {
        _history.Clear();
        _displayMaximum = 1;
        _targetValue = 0;
        _displayedValue = 0;
        _rateVelocity = 0;
        _peakValue = 0;
        _rateText = "Speed: Calculating…";
        _historySampleElapsed = 0;
        _lastAnimationTick = Stopwatch.GetTimestamp();
        Invalidate();
    }

    internal void SetPaused(bool paused)
    {
        if (_paused == paused)
            return;
        _paused = paused;
        _lastAnimationTick = Stopwatch.GetTimestamp();
        UpdateAnimationTimer();
        Invalidate();
    }

    private void UpdateAnimationTimer()
    {
        if (_animationTimer is not { } timer) return;
        timer.Enabled = !_paused && Visible && IsHandleCreated;
        _lastAnimationTick = Stopwatch.GetTimestamp();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        UpdateAnimationTimer();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateAnimationTimer();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _animationTimer.Stop();
        base.OnHandleDestroyed(e);
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastAnimationTick == 0)
        {
            _lastAnimationTick = now;
            return;
        }

        double elapsedMilliseconds = Stopwatch.GetElapsedTime(_lastAnimationTick, now).TotalMilliseconds;
        _lastAnimationTick = now;
        AdvanceAnimation(elapsedMilliseconds);
    }

    internal void AdvanceAnimation(double elapsedMilliseconds)
    {
        if (_paused || !Visible || !double.IsFinite(elapsedMilliseconds) || elapsedMilliseconds <= 0)
            return;

        // Critically damped motion keeps velocity continuous as new progress
        // reports arrive. The background and history share this exact position.
        double difference = _completionPercentage - _targetCompletionPercentage;
        double change = _completionVelocity + difference / ProgressResponseMilliseconds;
        double decay = Math.Exp(-elapsedMilliseconds / ProgressResponseMilliseconds);
        _completionPercentage = Math.Clamp(_targetCompletionPercentage
            + (difference + change * elapsedMilliseconds) * decay, 0, 100);
        _completionVelocity = (_completionVelocity
            - change * elapsedMilliseconds / ProgressResponseMilliseconds) * decay;

        // Two cascaded time filters preserve velocity when a worker report
        // changes the target. Evaluate the same motion at history boundaries
        // so dropped frames cannot introduce corners or invented samples.
        double previousValue = _displayedValue;
        double rateDifference = previousValue - _targetValue;
        double rateChange = _rateVelocity + rateDifference / AnimationResponseMilliseconds;
        double RateAt(double milliseconds) => Math.Max(0, _targetValue
            + (rateDifference + rateChange * milliseconds)
                * Math.Exp(-milliseconds / AnimationResponseMilliseconds));
        _displayedValue = RateAt(elapsedMilliseconds);
        _rateVelocity = (_rateVelocity - rateChange * elapsedMilliseconds / AnimationResponseMilliseconds)
            * Math.Exp(-elapsedMilliseconds / AnimationResponseMilliseconds);

        if (_history.IsEmpty && _displayedValue <= 0)
        {
            Invalidate();
            return;
        }

        if (_history.IsEmpty)
            _history.Add(previousValue, 0);
        // Store at a fixed cadence, independently of frame delivery. The live
        // endpoint is drawn between stored samples, so it never waits for one.
        if (elapsedMilliseconds > 1_000)
        {
            // A blocked UI has no intermediate observations. Keep its elapsed
            // span without trying to replay an unbounded backlog of frames.
            _history.Add(_displayedValue, (long)Math.Round(_historySampleElapsed + elapsedMilliseconds));
            _historySampleElapsed = 0;
        }
        else
        {
            double offset = HistoryIntervalMilliseconds - _historySampleElapsed;
            while (offset <= elapsedMilliseconds)
            {
                double sample = RateAt(offset);
                _history.Add(sample, HistoryIntervalMilliseconds);
                _peakValue = Math.Max(_peakValue, sample);
                offset += HistoryIntervalMilliseconds;
            }
            _historySampleElapsed = elapsedMilliseconds - offset + HistoryIntervalMilliseconds;
        }
        // Leave room above peaks and grow the axis gradually rather than
        // snapping the entire history to a new height on each faster report.
        // Retain old peaks even after history buckets have been compacted.
        _peakValue = Math.Max(_peakValue, _displayedValue);
        double targetMaximum = Math.Max(1, _peakValue * ScaleHeadroom);
        _displayMaximum = Math.Max(_peakValue, _displayMaximum
            + (targetMaximum - _displayMaximum)
                * (1 - Math.Exp(-elapsedMilliseconds / ScaleResponseMilliseconds)));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Rectangle borderBounds = ClientRectangle;
        if (borderBounds.Width <= 2 || borderBounds.Height <= 2)
            return;
        borderBounds.Width--;
        borderBounds.Height--;
        Rectangle graphBounds = Rectangle.Inflate(borderBounds, -1, -1);

        Color gridColor = ThemeManager.IsDark
            ? (_paused ? Color.FromArgb(90, 83, 40) : Color.FromArgb(57, 79, 60))
            : (_paused ? Color.FromArgb(229, 220, 169) : Color.FromArgb(205, 232, 210));
        Color completionColor = ThemeManager.IsDark
            ? (_paused ? Color.FromArgb(62, 57, 32) : Color.FromArgb(36, 63, 40))
            : (_paused ? Color.FromArgb(247, 235, 153) : Color.FromArgb(183, 231, 173));
        Color graphColor = ThemeManager.IsDark
            ? (_paused ? Color.FromArgb(120, 103, 29) : Color.FromArgb(45, 118, 64))
            : (_paused ? Color.FromArgb(184, 157, 0) : Color.FromArgb(0, 181, 42));

        RectangleF completionBounds = graphBounds;
        completionBounds.Width = (float)(graphBounds.Width * _completionPercentage / 100D);
        if (completionBounds.Width > 0)
        {
            using var completionBrush = new SolidBrush(completionColor);
            GraphicsState state = e.Graphics.Save();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.SetClip(graphBounds);
            e.Graphics.FillRectangle(completionBrush, completionBounds);
            e.Graphics.Restore(state);
        }

        using (var gridPen = new Pen(gridColor, 1F))
        {
            for (int line = 1; line < 10; line++)
            {
                int x = graphBounds.Left + graphBounds.Width * line / 10;
                e.Graphics.DrawLine(gridPen, x, graphBounds.Top, x, graphBounds.Bottom);
            }
            for (int line = 1; line < 6; line++)
            {
                int y = graphBounds.Top + graphBounds.Height * line / 6;
                e.Graphics.DrawLine(gridPen, graphBounds.Left, y, graphBounds.Right, y);
            }
        }

        DrawHistory(e.Graphics, completionBounds, graphColor);
        if (!_paused)
            DrawCurrentRateGuide(e.Graphics, graphBounds);

        using var borderPen = new Pen(ThemeManager.Border, 1F);
        e.Graphics.DrawRectangle(borderPen, borderBounds);
    }

    private void DrawHistory(Graphics graphics, RectangleF bounds, Color graphColor)
    {
        if (_history.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        GraphicsState state = graphics.Save();
        graphics.SetClip(bounds);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int count = _history.CopySamples(_sampleBuffer);
        if (_historySampleElapsed > 0)
        {
            _sampleBuffer[count] = new OperationGraphSample(_displayedValue,
                _sampleBuffer[count - 1].ElapsedMilliseconds + _historySampleElapsed);
            count++;
        }
        double duration = _sampleBuffer[count - 1].ElapsedMilliseconds;
        // Rates are already smoothed in time. A second filter by sample count
        // changes its effective width abruptly whenever history compacts.
        PointF[] points = _pointBuffer;
        for (int index = 0; index < count; index++)
        {
            // Use elapsed positions so compacted intervals and the newest,
            // partially filled interval retain their share of the full history.
            float x = bounds.Left + (duration > 0
                ? (float)(_sampleBuffer[index].ElapsedMilliseconds / duration * bounds.Width)
                : 0);
            float normalized = (float)Math.Clamp(
                _sampleBuffer[index].Rate / _displayMaximum, 0, 1);
            float y = bounds.Bottom - normalized * Math.Max(1, bounds.Height - 1);
            points[index] = new PointF(x, y);
        }

        if (count == 1)
        {
            using var pointBrush = new SolidBrush(graphColor);
            graphics.FillRectangle(pointBrush, bounds.Left, points[0].Y,
                bounds.Width, bounds.Bottom - points[0].Y);
        }
        else
        {
            using var fillBrush = new SolidBrush(graphColor);
            if (count == 2)
            {
                _fillBuffer[0] = points[0];
                _fillBuffer[1] = points[1];
                _fillBuffer[2] = new(points[1].X, bounds.Bottom);
                _fillBuffer[3] = new(points[0].X, bounds.Bottom);
                graphics.FillPolygon(fillBrush, _fillBuffer);
            }
            else
            {
                GraphicsPath path = _historyPath;
                path.Reset();
                path.AddLine(points[0].X, bounds.Bottom, points[0].X, points[0].Y);
                path.AddCurve(points, 0, count - 1, HistoryCurveTension);
                path.AddLine(points[count - 1].X, points[count - 1].Y, points[count - 1].X, bounds.Bottom);
                path.CloseFigure();
                graphics.FillPath(fillBrush, path);
            }
        }
        graphics.Restore(state);
    }

    private void DrawCurrentRateGuide(Graphics graphics, Rectangle bounds)
    {
        float normalized = (float)Math.Clamp(
            _displayedValue / _displayMaximum, 0, 1);
        float lineY = bounds.Bottom - normalized * Math.Max(1, bounds.Height - 1);
        using var guidePen = new Pen(ThemeManager.MutedText, 1F);
        GraphicsState state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.DrawLine(guidePen, bounds.Left, lineY, bounds.Right, lineY);
        graphics.Restore(state);

        Size textSize = TextRenderer.MeasureText(
            _rateText, Font, Size.Empty, TextFormatFlags.NoPadding);
        int horizontalPadding = Math.Max(3, (int)Math.Round(DeviceDpi / 96F * 4));
        int captionWidth = Math.Min(
            bounds.Width,
            Math.Max(textSize.Width + horizontalPadding * 2,
                (int)Math.Round(DeviceDpi / 96F * 160)));
        int captionHeight = Math.Min(bounds.Height, textSize.Height + 2);
        int captionTop = Math.Clamp(
            (int)Math.Round(lineY) - captionHeight, bounds.Top, bounds.Bottom - captionHeight);
        var captionBounds = new Rectangle(
            bounds.Right - captionWidth, captionTop, captionWidth, captionHeight);
        TextRenderer.DrawText(
            graphics,
            _rateText,
            Font,
            new Rectangle(
                captionBounds.Left,
                captionBounds.Top,
                Math.Max(1, captionBounds.Width - horizontalPadding),
                captionBounds.Height),
            ThemeManager.Text,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animationTimer.Stop();
            _animationTimer.Tick -= OnAnimationTick;
            _animationTimer.Dispose();
            _historyPath.Dispose();
        }
        base.Dispose(disposing);
    }
}
