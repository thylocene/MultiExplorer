using System.Diagnostics;

namespace MultiExplorer;

/// <summary>The application's own window; the separate helper supplies only its content.</summary>
internal sealed partial class BuiltInFileViewerForm : Form, IMessageFilter
{
    private string? _path;
    private Icon? _previewIcon;
    private bool _messageFilterRegistered;
    private bool _nativePreviewAllowed;
    internal event EventHandler? ViewportChanged;
    internal event EventHandler? BackRequested;
    internal event EventHandler? ForwardRequested;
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
        ClearImagePreview();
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
        SetLoading(false, "Esc closes this preview.");
    }

    internal void ShowRenderedPreview()
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(ShowRenderedPreview)); return; }
        _nativePreviewAllowed = false;
        ClearImagePreview();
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
        picImagePreview.Visible = true;
        picImagePreview.BringToFront();
        SetLoading(false, "Esc closes this preview.");
    }

    private void ClearImagePreview()
    {
        if (picImagePreview is null) return;
        picImagePreview.Visible = false;
        Image? image = picImagePreview.Image;
        picImagePreview.Image = null;
        image?.Dispose();
    }

    internal void SetNavigationState(bool canGoBack, bool canGoForward)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => SetNavigationState(canGoBack, canGoForward))); return; }
        btnBack.Enabled = canGoBack;
        btnForward.Enabled = canGoForward;
    }

    internal static Color ViewerBackground => ThemeManager.IsDark ? ThemeManager.Window : Color.FromArgb(250, 250, 250);
    internal static Color ViewerForeground => ThemeManager.IsDark ? ThemeManager.Text : Color.FromArgb(25, 25, 25);

    internal void ApplyTheme()
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(new Action(ApplyTheme)); return; }
        ThemeManager.ApplyViewerControls(this);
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
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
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
        if (IsDisposed || Disposing || !IsHandleCreated
            || message.Msg != 0x100 || ModifierKeys != Keys.None
            || message.WParam.ToInt64() != 0x1B
            || message.HWnd != Handle && !NativeMethods.IsChild(Handle, message.HWnd)) return false;
        if ((message.LParam.ToInt64() & (1L << 30)) == 0) Close();
        return true;
    }

    private void pnlPreview_Resize(object? sender, EventArgs e) => ViewportChanged?.Invoke(this, EventArgs.Empty);
    private void btnClose_Click(object? sender, EventArgs e) => Close();
    private void btnBack_Click(object? sender, EventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void btnForward_Click(object? sender, EventArgs e) => ForwardRequested?.Invoke(this, EventArgs.Empty);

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
