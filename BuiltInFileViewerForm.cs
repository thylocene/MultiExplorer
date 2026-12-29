using System.Diagnostics;

namespace MultiExplorer;

/// <summary>The application's own window; the separate helper supplies only its content.</summary>
internal sealed partial class BuiltInFileViewerForm : Form, IMessageFilter
{
    private string? _path;
    private Icon? _previewIcon;
    private bool _messageFilterRegistered;
    private bool _nativePreviewAllowed;
    private bool _hasPreviousFile;
    private bool _hasNextFile;
    private int _lastLoggedHoverState = -1;
    private bool _imageZoomAvailable;
    private bool _imageCopyAvailable;
    private bool _imageInfoAvailable;
    private bool _suppressZoomNotification;
    internal event EventHandler? ViewportChanged;
    internal event EventHandler? PreviousFileRequested;
    internal event EventHandler? NextFileRequested;
    internal event EventHandler<int>? ZoomRequested;
    internal event EventHandler<string>? ImageActionRequested;
    internal nint PreviewHandle => pnlPreview.Handle;
    internal Size ViewportSize => pnlPreview.ClientSize;
    internal bool IsLoading => spnLoading.Active;
    internal bool HasTextPreview => rtbTextPreview.Visible;
    internal bool HasImagePreview => picImagePreview.Visible;
    internal bool HasNativePreview => HasTextPreview || HasImagePreview;

    internal BuiltInFileViewerForm(Control owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        InitializeComponent();
        if (owner.FindForm()?.Icon is { } icon)
        {
            _previewIcon = (Icon)icon.Clone();
            Icon = _previewIcon;
        }
        ApplyTheme();
    }

    internal void SetFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _nativePreviewAllowed = true;
        SetPreviousFileAvailable(false);
        SetNextFileAvailable(false);
        ClearImagePreview();
        SetZoomControlsVisible(false);
        tipImageInfo.Hide(btnImageInfo);
        rtbTextPreview.Visible = false;
        if (rtbTextPreview.IsHandleCreated)
        {
            rtbTextPreview.Clear();
            rtbTextPreview.SelectionLength = 0;
        }
        _path = path;
        lblFileName.Text = Path.GetFileName(path);
        Text = $"MultiExplorer - Built-in viewer - {lblFileName.Text}";
        SetLoading(true, "Loading preview.");
        pnlPreview.Focus();
    }

    internal void SetStatus(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => SetStatus(text))); return; }
        lblStatus.Text = text;
    }

    internal void SetLoading(bool loading, string? status = null)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => SetLoading(loading, status))); return; }
        bool showIndicator = loading && !HasNativePreview;
        spnLoading.Active = showIndicator;
        tlpLoading.Visible = showIndicator;
        if (showIndicator) tlpLoading.BringToFront();
        if (status is not null)
        {
            lblStatus.Text = status;
            if (loading) lblLoading.Text = status;
        }
    }

    internal void ShowTextPreview(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => ShowTextPreview(text))); return; }
        rtbTextPreview.Text = text;
        rtbTextPreview.Visible = true;
        rtbTextPreview.BringToFront();
        SetZoomControlsVisible(false);
        SetLoading(false, "Esc closes this preview.");
    }

    internal void SetImageZoomAvailable(bool available, bool copy = false, bool info = false)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => SetImageZoomAvailable(available, copy, info))); return; }
        _imageZoomAvailable = available;
        _imageCopyAvailable = copy;
        _imageInfoAvailable = info;
        SetZoomControlsVisible(available || HasImagePreview);
    }

    internal void SetImageZoomAvailability(bool available)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => SetImageZoomAvailability(available))); return; }
        _imageZoomAvailable = available;
        SetZoomControlsVisible(available || HasImagePreview);
    }

    internal void ShowImageInfo(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsDisposed || Disposing || string.IsNullOrWhiteSpace(text)) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => ShowImageInfo(text))); return; }
        tipImageInfo.ToolTipTitle = "Image information";
        tipImageInfo.IsBalloon = false;
        tipImageInfo.Show(text, btnImageInfo, 0, btnImageInfo.Height + 4);
    }

    internal void DisplayZoomPercent(int percent)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => DisplayZoomPercent(percent))); return; }
        percent = Math.Clamp(percent, trkZoom.Minimum, trkZoom.Maximum);
        _suppressZoomNotification = true;
        try
        {
            trkZoom.Value = percent;
            btnZoomLevel.Text = $"{percent}% \u25BE";
        }
        finally { _suppressZoomNotification = false; }
    }

    internal void ShowRenderedPreview()
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(ShowRenderedPreview)); return; }
        _nativePreviewAllowed = false;
        ClearImagePreview();
        SetZoomControlsVisible(_imageZoomAvailable);
        if (!HasTextPreview) return;
        // Do not replace text while the user is selecting or copying it.
        if (rtbTextPreview.SelectionLength > 0) return;
        bool hadFocus = rtbTextPreview.Focused;
        rtbTextPreview.Visible = false;
        rtbTextPreview.Clear();
        if (hadFocus) pnlPreview.Focus();
    }

    /// <summary>Takes ownership of the decoded image.</summary>
    internal void ShowImagePreview(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (IsDisposed || Disposing) { image.Dispose(); return; }
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => ShowImagePreview(image))); }
            catch (InvalidOperationException) { image.Dispose(); throw; }
            return;
        }
        if (!_nativePreviewAllowed) { image.Dispose(); return; }
        ClearImagePreview();
        picImagePreview.Image = image;
        SetZoomPercent(100);
        SetZoomControlsVisible(true);
        picImagePreview.Visible = true;
        picImagePreview.BringToFront();
        SetLoading(false, $"{lblFileName.Text} — {image.Width} x {image.Height}");
    }

    private void ClearImagePreview()
    {
        if (picImagePreview is null) return;
        picImagePreview.Visible = false;
        Image? image = picImagePreview.Image;
        picImagePreview.Image = null;
        image?.Dispose();
    }

    internal void SetNextFileAvailable(bool available)
    {
        _hasNextFile = available;
        btnNextFile.Enabled = available;
        if (!available) btnNextFile.Visible = false;
    }

    internal void SetPreviousFileAvailable(bool available)
    {
        _hasPreviousFile = available;
        btnPreviousFile.Enabled = available;
        if (!available) btnPreviousFile.Visible = false;
    }

    private void SetZoomControlsVisible(bool visible)
    {
        btnZoomLevel.Visible = visible;
        btnZoomOut.Visible = visible;
        btnZoomIn.Visible = visible;
        trkZoom.Visible = visible;
        btnImageCopy.Visible = visible && _imageCopyAvailable;
        btnImageInfo.Visible = visible && _imageInfoAvailable;
        if (!btnImageInfo.Visible) tipImageInfo.Hide(btnImageInfo);
    }

    internal static Color ViewerBackground => ThemeManager.IsDark ? ThemeManager.Window : Color.FromArgb(250, 250, 250);
    internal static Color ViewerForeground => ThemeManager.IsDark ? ThemeManager.Text : Color.FromArgb(25, 25, 25);

    internal void ApplyTheme()
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(ApplyTheme)); return; }
        ThemeManager.ApplyViewerControls(this);
        ThemeManager.ApplyToolStrip(cmsZoomLevel);
        btnZoomLevel.Font = SystemFonts.MessageBoxFont ?? Font;
        tlpNavigation.BackColor = ThemeManager.Surface;
        lblStatus.ForeColor = ThemeManager.Text;
        lblStatus.BackColor = ThemeManager.Surface;
        ApplyPreviewPalette(pnlPreview);
        ApplyPreviewPalette(rtbTextPreview);
        ApplyPreviewPalette(picImagePreview);
        Invalidate(true);
    }

    private static void ApplyPreviewPalette(Control control)
    {
        control.BackColor = ViewerBackground;
        control.ForeColor = ViewerForeground;
        foreach (Control child in control.Controls) ApplyPreviewPalette(child);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTheme();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Start on the preview surface without giving a button initial focus.
        pnlPreview.Focus();
        if (!_messageFilterRegistered)
        {
            Application.AddMessageFilter(this);
            _messageFilterRegistered = true;
        }
        tmrNavigationHover.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        tmrNavigationHover.Stop();
        RemoveMessageFilter();
        base.OnFormClosed(e);
    }

    private void RemoveMessageFilter()
    {
        if (!_messageFilterRegistered) return;
        Application.RemoveMessageFilter(this);
        _messageFilterRegistered = false;
    }

    public bool PreFilterMessage(ref Message message)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return false;
        bool isViewerChild = message.HWnd == Handle || NativeMethods.IsChild(Handle, message.HWnd);
        if (message.Msg == 0x200)
        {
            if (isViewerChild) UpdateHoverNavigation(Control.MousePosition);
            else HideHoverNavigation();
            return false;
        }
        if (message.Msg != 0x100 || ModifierKeys != Keys.None
            || message.WParam.ToInt64() != 0x1B
            || !isViewerChild) return false;
        if ((message.LParam.ToInt64() & (1L << 30)) == 0) Close();
        return true;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        HideHoverNavigation();
        base.OnDeactivate(e);
    }

    private void UpdateHoverNavigation(Point screenPosition)
    {
        Point point = pnlPreviewContainer.PointToClient(screenPosition);
        bool inside = pnlPreviewContainer.ClientRectangle.Contains(point);
        int centerY = pnlPreviewContainer.ClientSize.Height / 2;
        bool centered = inside && Math.Abs(point.Y - centerY) <= Math.Max(70, centerY / 3);
        int edgeWidth = Math.Min(120, Math.Max(82, pnlPreviewContainer.ClientSize.Width / 12));
        bool showPrevious = centered && point.X <= edgeWidth;
        bool showNext = centered && point.X >= pnlPreviewContainer.ClientSize.Width - edgeWidth;
        int hoverState = (showPrevious ? 1 : 0) | (showNext ? 2 : 0);
        if (hoverState != _lastLoggedHoverState)
        {
            _lastLoggedHoverState = hoverState;
            AppLog.Debug(nameof(BuiltInFileViewerForm),
                $"Navigation hover state={hoverState}; available previous={_hasPreviousFile}, next={_hasNextFile}; " +
                $"preview point=({point.X},{point.Y}), size={pnlPreviewContainer.ClientSize.Width}x{pnlPreviewContainer.ClientSize.Height}.");
        }
        btnPreviousFile.Visible = showPrevious && _hasPreviousFile;
        btnNextFile.Visible = showNext && _hasNextFile;
        const int scrollbarInset = 24;
        btnPreviousFile.Location = new Point(scrollbarInset + 1,
            Math.Max(0, (pnlPreviewContainer.ClientSize.Height - btnPreviousFile.Height) / 2));
        btnNextFile.Location = new Point(
            pnlPreviewContainer.ClientSize.Width - btnNextFile.Width - scrollbarInset - 1,
            Math.Max(0, (pnlPreviewContainer.ClientSize.Height - btnNextFile.Height) / 2));
        if (btnPreviousFile.Visible) btnPreviousFile.BringToFront();
        if (btnNextFile.Visible) btnNextFile.BringToFront();
    }

    private void HideHoverNavigation()
    {
        btnPreviousFile.Visible = false;
        btnNextFile.Visible = false;
    }

    private void tmrNavigationHover_Tick(object? sender, EventArgs e)
    {
        if (!Visible || IsDisposed || Disposing) return;
        UpdateHoverNavigation(Control.MousePosition);
    }

    private void pnlPreview_Resize(object? sender, EventArgs e) => ViewportChanged?.Invoke(this, EventArgs.Empty);
    private void pnlPreviewContainer_Resize(object? sender, EventArgs e)
    {
        const int scrollbarInset = 24;
        btnPreviousFile.Location = new Point(scrollbarInset + 1,
            Math.Max(0, (pnlPreviewContainer.ClientSize.Height - btnPreviousFile.Height) / 2));
        btnNextFile.Location = new Point(
            pnlPreviewContainer.ClientSize.Width - btnNextFile.Width - scrollbarInset - 1,
            Math.Max(0, (pnlPreviewContainer.ClientSize.Height - btnNextFile.Height) / 2));
    }
    private void btnClose_Click(object? sender, EventArgs e) => Close();
    private void btnPreviousFile_Click(object? sender, EventArgs e) => PreviousFileRequested?.Invoke(this, EventArgs.Empty);
    private void btnNextFile_Click(object? sender, EventArgs e) => NextFileRequested?.Invoke(this, EventArgs.Empty);

    private void trkZoom_ValueChanged(object? sender, EventArgs e)
    {
        ApplyZoomPercent(trkZoom.Value, notify: !_suppressZoomNotification);
    }

    private void btnZoomOut_Click(object? sender, EventArgs e) => StepZoom(-10);
    private void btnZoomIn_Click(object? sender, EventArgs e) => StepZoom(10);
    private void btnZoomLevel_Click(object? sender, EventArgs e) => cmsZoomLevel.Show(btnZoomLevel, 0, btnZoomLevel.Height);
    private void btnImageCopy_Click(object? sender, EventArgs e) => ImageActionRequested?.Invoke(this, "copy");
    private void btnImageInfo_Click(object? sender, EventArgs e) => ImageActionRequested?.Invoke(this, "info");

    private void BuildZoomLevelMenu()
    {
        cmsZoomLevel.Items.Clear();
        foreach (int percent in new[] { 10, 25, 50, 75, 100, 125, 150, 200, 300, 400, 600, 800 })
        {
            var item = new ToolStripMenuItem($"{percent}%") { Tag = percent };
            item.Click += (_, _) => SetZoomPercent(percent);
            cmsZoomLevel.Items.Add(item);
        }
        ThemeManager.ApplyToolStrip(cmsZoomLevel);
    }

    private void StepZoom(int delta)
    {
        int next = Math.Clamp((int)Math.Round(trkZoom.Value / 10d) * 10 + delta, trkZoom.Minimum, trkZoom.Maximum);
        SetZoomPercent(next);
    }

    private void SetZoomPercent(int percent)
    {
        percent = Math.Clamp(percent, trkZoom.Minimum, trkZoom.Maximum);
        if (trkZoom.Value != percent)
        {
            trkZoom.Value = percent;
            return;
        }
        ApplyZoomPercent(percent);
    }

    private void ApplyZoomPercent(int percent, bool notify = true)
    {
        picImagePreview.Zoom = percent / 100d;
        btnZoomLevel.Text = $"{percent}% \u25BE";
        if (notify) ZoomRequested?.Invoke(this, percent);
    }

    private void btnOpen_Click(object? sender, EventArgs e)
    {
        if (_path is null) return;
        try { using Process? launched = Process.Start(FileLaunch.CreateStartInfo(_path)); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            SetStatus("Could not open the file: " + ex.Message);
            AppLog.Warn(ex, nameof(BuiltInFileViewerForm), "Could not open the previewed file.");
        }
    }
}
