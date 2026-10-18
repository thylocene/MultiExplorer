using System;
using System.Buffers;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>
/// Right-side panel that hosts a Windows shell IPreviewHandler for the selected file.
/// The preview handler CLSID is looked up from the HKCR per-extension shellex key.
/// </summary>
internal sealed class PreviewPane : Panel
{
    private NativeMethods.IPreviewHandler? _handler;
    private readonly IPreviewHandlerFactory _handlerFactory;
    private string?                        _currentPath;
    private long                           _previewGeneration;
    private bool                           _previewUnavailable;
    private bool                           _handlerLoading;
    private int                            _contentInsetLeft;
    private readonly Panel                 _handlerHost;
    private readonly RichTextBox           _textPreview;
    private readonly Font                  _textPreviewFont = new(
        "Consolas", 10f, FontStyle.Regular, GraphicsUnit.Point);
    private CancellationTokenSource?       _textPreviewCancellation;
    private bool                           _textPreviewLoadComplete;
    private TextFileStamp?                 _textPreviewStamp;
    private bool                           _textPreviewFailed;

    private const int MaxTextPreviewCharacters = 500_000;
    private const uint EmGetFirstVisibleLine = 0x00CE;
    private const uint EmLineScroll = 0x00B6;

    private readonly record struct TextFileStamp(long Length, DateTime LastWriteUtc, DateTime CreationUtc);
    private sealed record TextPreviewContent(TextFileStamp Stamp, string Text);
    
    // OPTIMIZATION #6: Memory pooling for preview buffers
    private IMemoryOwner<byte>? _previewBufferPool;
    private const int MaxPreviewBufferSize = 5_000_000; // 5 MB

    private readonly Font _placeholderFont = new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
    public PreviewPane() : this(new ShellPreviewHandlerFactory()) { }

    internal PreviewPane(IPreviewHandlerFactory handlerFactory)
    {
        ArgumentNullException.ThrowIfNull(handlerFactory);
        _handlerFactory = handlerFactory;
        // Keep native preview-handler windows inside their own managed host. The
        // resize grip occupies the separate inset to its left, so a handler can
        // never cover the grip when SetRect runs after a drag.
        _handlerHost = new Panel
        {
            BackColor = ThemeManager.Window,
            TabStop = false,
        };
        _handlerHost.Paint += OnHandlerHostPaint;
        _textPreview = new RichTextBox
        {
            BackColor = ThemeManager.Window,
            ForeColor = ThemeManager.Text,
            Font = _textPreviewFont,
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill,
            ReadOnly = true,
            DetectUrls = false,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            TabStop = true,
            AccessibleName = "File preview",
            Visible = false,
        };
        _handlerHost.Controls.Add(_textPreview);
        Controls.Add(_handlerHost);

        Width       = AppSettings.DefaultPreviewPaneWidth;
        BackColor   = ThemeManager.Window;
        BorderStyle = BorderStyle.None;
    }

    internal int ContentWidth => Math.Max(0, ClientSize.Width - _contentInsetLeft);

    internal int ContentInsetLeft => _contentInsetLeft;

    internal void SetContentInsetLeft(int inset)
    {
        int constrainedInset = Math.Clamp(inset, 0, ClientSize.Width);
        if (_contentInsetLeft == constrainedInset)
            return;

        _contentInsetLeft = constrainedInset;
        LayoutHandlerHost();
        UpdateHandlerRect();
        BringManagedOverlaysToFront();
        _handlerHost.Invalidate();
    }

    /// <summary>Previews the given file path, or clears the preview if path is null/empty.</summary>
    public void Preview(string? filePath)
    {
        // Selection polling must not repeatedly activate a failing handler. A
        // changed selection or closing/reopening the pane starts a new attempt.
        if (!string.IsNullOrEmpty(filePath)
            && string.Equals(filePath, _currentPath, StringComparison.OrdinalIgnoreCase)
            && (_handler is not null
                || _previewUnavailable
                || _handlerLoading
                || _textPreview.Visible
                    && (_textPreviewLoadComplete
                        || _textPreviewCancellation is
                            { IsCancellationRequested: false })))
        {
            // Selection polling also checks the selected text file for edits.
            // Keep the current preview visible while checking metadata off-thread.
            if (_textPreview.Visible && _textPreviewLoadComplete
                && _textPreviewCancellation is null)
                StartTextPreviewLoad(filePath, onlyIfChanged: true);
            return;
        }

        _currentPath = filePath;
        long generation = ++_previewGeneration;
        _previewUnavailable = false;
        _handlerLoading = false;

        CancelTextPreview();
        _textPreview.Visible = false;
        _textPreviewLoadComplete = false;
        _textPreviewStamp = null;
        _textPreviewFailed = false;
        ReleaseHandler();
        if (generation != _previewGeneration)
            return;

        // Clear requests must release resources even after the window handle
        // disappears (for example when the parent pane is closed or recreated).
        if (string.IsNullOrEmpty(filePath) || !IsHandleCreated
            || IsDisposed || Disposing || !Visible || !File.Exists(filePath))
        {
            _currentPath = null;
            _handlerHost.Invalidate();
            return;
        }

        if (IsPlainTextFile(filePath))
        {
            _textPreview.Text = "Loading preview…";
            _textPreview.Visible = true;
            _textPreview.BringToFront();
            StartTextPreviewLoad(filePath, onlyIfChanged: false);
            return;
        }

        NativeMethods.IPreviewHandler? pendingHandler = null;
        _handlerLoading = true;
        try
        {
            pendingHandler = _handlerFactory.Create(filePath);
            if (!IsCurrentPreview(generation))
                return;
            if (pendingHandler is null)
            {
                _previewUnavailable = true;
                _handlerHost.Invalidate();
                return;
            }
            _handlerHost.CreateControl();
            var rc = HandlerRect();
            Marshal.ThrowExceptionForHR(pendingHandler.SetWindow(_handlerHost.Handle, ref rc));
            if (!IsCurrentPreview(generation)) return;
            Marshal.ThrowExceptionForHR(pendingHandler.SetRect(ref rc));
            if (!IsCurrentPreview(generation)) return;
            ApplyHandlerVisuals(pendingHandler);
            if (!IsCurrentPreview(generation)) return;
            Marshal.ThrowExceptionForHR(pendingHandler.DoPreview());
            if (!IsCurrentPreview(generation)) return;
            BringManagedOverlaysToFront();
            ThemeManager.ApplyNativeWindow(Handle);
            // Some handlers create their child window in DoPreview and discard
            // the colors supplied before that call. Apply them once more after
            // the native preview window exists.
            ApplyHandlerVisuals(pendingHandler);
            if (!IsCurrentPreview(generation)) return;
            _handler = pendingHandler;
            pendingHandler = null;
            _handlerHost.Invalidate();
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(Preview), Path.GetFileName(filePath ?? ""));
            if (IsCurrentPreview(generation))
            {
                _previewUnavailable = true;
                _handlerHost.Invalidate();
            }
        }
        finally
        {
            if (generation == _previewGeneration)
                _handlerLoading = false;
            ReleaseHandler(pendingHandler);
        }
    }

    private bool IsCurrentPreview(long generation) =>
        generation == _previewGeneration && !IsDisposed && !Disposing
        && IsHandleCreated && Visible;

    internal void ApplyTheme()
    {
        BackColor = ThemeManager.Window;
        ForeColor = ThemeManager.Text;
        _handlerHost.BackColor = ThemeManager.Window;
        _handlerHost.ForeColor = ThemeManager.Text;
        _textPreview.BackColor = ThemeManager.Window;
        _textPreview.ForeColor = ThemeManager.Text;
        BringManagedOverlaysToFront();
        if (IsHandleCreated)
            ThemeManager.ApplyNativeWindow(Handle);
        if (_handler is not null && _currentPath is { } path)
        {
            // A live handler may retain the palette it used when its child
            // window was first created. Recreate it after a theme change.
            long generation = _previewGeneration;
            ReleaseHandler();
            if (generation == _previewGeneration)
                Preview(path);
        }
        _textPreview.BackColor = ThemeManager.Window;
        _textPreview.ForeColor = ThemeManager.Text;
        _handlerHost.Invalidate();
    }

    private static bool IsPlainTextFile(string path) =>
        Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase);

    private void StartTextPreviewLoad(string path, bool onlyIfChanged)
    {
        var cancellation = new CancellationTokenSource();
        _textPreviewCancellation = cancellation;
        _ = LoadTextPreviewAsync(path, cancellation, onlyIfChanged);
    }

    private async Task LoadTextPreviewAsync(
        string path, CancellationTokenSource cancellation, bool onlyIfChanged)
    {
        CancellationToken token = cancellation.Token;
        TextFileStamp? previousStamp = onlyIfChanged ? _textPreviewStamp : null;
        try
        {
            // Metadata queries and opening a file can block on network folders.
            TextPreviewContent? content = await Task.Run(
                () => ReadTextPreviewAsync(path, previousStamp, token), token);
            if (IsDisposed || Disposing || !Visible || token.IsCancellationRequested
                || !ReferenceEquals(_textPreviewCancellation, cancellation)
                || !string.Equals(_currentPath, path,
                    StringComparison.OrdinalIgnoreCase))
                return;

            if (content is null)
                return;

            SetTextPreviewContent(content.Text, preservePosition: onlyIfChanged);
            _textPreviewStamp = content.Stamp;
            _textPreviewFailed = false;
            _textPreviewLoadComplete = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A new selection superseded this preview.
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            if (!IsDisposed && !Disposing
                && ReferenceEquals(_textPreviewCancellation, cancellation))
            {
                if (!_textPreviewFailed)
                    AppLog.Warn(ex, nameof(LoadTextPreviewAsync),
                        $"Could not preview '{Path.GetFileName(path)}'.");
                _textPreview.Text = "Preview unavailable";
                _textPreviewStamp = null;
                _textPreviewFailed = true;
                _textPreviewLoadComplete = true;
            }
        }
        finally
        {
            if (ReferenceEquals(_textPreviewCancellation, cancellation))
                _textPreviewCancellation = null;
            cancellation.Dispose();
        }
    }

    private static async Task<TextPreviewContent?> ReadTextPreviewAsync(
        string path, TextFileStamp? previousStamp, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        // Capture before reading: an edit during the read triggers another load
        // on the next poll instead of marking potentially partial text current.
        var stamp = new TextFileStamp(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
        if (stamp == previousStamp)
            return null;

        await using var stream = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096, leaveOpen: true);
        char[] buffer = new char[MaxTextPreviewCharacters + 1];
        int count = await reader.ReadBlockAsync(buffer.AsMemory(), token).ConfigureAwait(false);
        string text = count > MaxTextPreviewCharacters
            ? new string(buffer, 0, MaxTextPreviewCharacters)
                + Environment.NewLine + "… Preview truncated."
            : new string(buffer, 0, count);
        return new TextPreviewContent(stamp, text);
    }

    private void SetTextPreviewContent(string text, bool preservePosition)
    {
        if (_textPreview.Text == text)
            return;

        int selectionStart = _textPreview.SelectionStart;
        int selectionLength = _textPreview.SelectionLength;
        int firstLine = preservePosition
            ? (int)NativeMethods.SendMessageI(_textPreview.Handle, EmGetFirstVisibleLine, 0, 0)
            : 0;
        _textPreview.Text = text;
        if (!preservePosition)
            return;

        selectionStart = Math.Min(selectionStart, _textPreview.TextLength);
        _textPreview.Select(selectionStart,
            Math.Min(selectionLength, _textPreview.TextLength - selectionStart));
        int currentLine = (int)NativeMethods.SendMessageI(
            _textPreview.Handle, EmGetFirstVisibleLine, 0, 0);
        NativeMethods.SendMessageI(_textPreview.Handle, EmLineScroll, 0, firstLine - currentLine);
    }

    private void CancelTextPreview()
    {
        _textPreviewCancellation?.Cancel();
        _textPreviewCancellation = null;
    }

    private static void ApplyHandlerVisuals(NativeMethods.IPreviewHandler handler)
    {
        if (handler is not NativeMethods.IPreviewHandlerVisuals visuals)
            return;

        try
        {
            Marshal.ThrowExceptionForHR(visuals.SetBackgroundColor(ColorTranslator.ToWin32(ThemeManager.Window)));
            Marshal.ThrowExceptionForHR(visuals.SetTextColor(ColorTranslator.ToWin32(ThemeManager.Text)));
        }
        catch (COMException ex)
        {
            AppLog.Debug(ex, nameof(ApplyHandlerVisuals),
                "The preview handler did not accept host colours.");
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutHandlerHost();
        UpdateHandlerRect();
        _handlerHost.Invalidate();
        BringManagedOverlaysToFront();
    }

    private void UpdateHandlerRect()
    {
        if (_handler is not { } handler)
            return;
        try
        {
            var rect = HandlerRect();
            Marshal.ThrowExceptionForHR(handler.SetRect(ref rect));
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(UpdateHandlerRect), "Could not resize the preview.");
            if (ReferenceEquals(_handler, handler))
            {
                _previewUnavailable = true;
                ReleaseHandler();
            }
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible && _handlerHost is not null)
            Preview(null);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        // Release only the native preview handler here. The placeholder font is a
        // long-lived resource: WinForms recreates control handles on DPI changes
        // and reparenting, after which the host's Paint event still needs it.
        // Font disposal belongs in Dispose, which runs once at end of life.
        Preview(null);
        base.OnHandleDestroyed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Preview(null);
            _placeholderFont.Dispose();
            _textPreviewFont.Dispose();
            // OPTIMIZATION #6: Cleanup pooled memory
            _previewBufferPool?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnHandlerHostPaint(object? sender, PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_handler != null || _textPreview.Visible) return;

        string msg = _previewUnavailable ? "Preview unavailable"
            : string.IsNullOrEmpty(_currentPath) || !File.Exists(_currentPath)
            ? "No preview available"
            : "Loading preview…";

        // TextRenderer uses GDI/ClearType — sharper and heavier than DrawString's GDI+.
        TextRenderer.DrawText(
            e.Graphics, msg, _placeholderFont, _handlerHost.ClientRectangle,
            ThemeManager.MutedText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
    }

    private void LayoutHandlerHost()
    {
        _handlerHost.Bounds = new Rectangle(
            _contentInsetLeft,
            0,
            ContentWidth,
            ClientSize.Height);
    }

    private NativeMethods.RECT HandlerRect() => new(
        0,
        0,
        _handlerHost.ClientSize.Width,
        _handlerHost.ClientSize.Height);

    private void BringManagedOverlaysToFront()
    {
        foreach (Control child in Controls)
        {
            if (!ReferenceEquals(child, _handlerHost))
                child.BringToFront();
        }
    }

    private void ReleaseHandler()
    {
        var handler = _handler;
        _handler = null;
        ReleaseHandler(handler);
    }

    private static void ReleaseHandler(NativeMethods.IPreviewHandler? handler)
    {
        if (handler is null) return;
        try { Marshal.ThrowExceptionForHR(handler.Unload()); }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(ReleaseHandler),
                "The preview handler failed during unload.");
        }
        try
        {
            if (handler is IDisposable disposable)
                disposable.Dispose();
            else if (Marshal.IsComObject(handler))
                Marshal.ReleaseComObject(handler);
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(ReleaseHandler),
                "Could not release the preview-handler COM object.");
        }
    }
}
