using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace MultiExplorer;

internal static partial class ThemeManager
{
    private const int DwmwaCloak = 13;
    private static readonly ConditionalWeakTable<Form, FirstPaintCloak> FirstPaintCloaks = new();

    /// <summary>
    /// Keeps a dark-theme window cloaked by DWM until its native controls are
    /// themed and its first frame is painted, so it never shows light surfaces
    /// on screen. Applies to captioned application windows created after this call.
    /// </summary>
    internal static void RegisterFirstPaintCloak(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        // The main window has its own startup presentation; borderless popups
        // show immediately and paint a single surface.
        if (form is MainForm || form.FormBorderStyle == FormBorderStyle.None || form.IsHandleCreated)
            return;
        if (FirstPaintCloaks.TryGetValue(form, out _)) return;
        FirstPaintCloaks.Add(form, new FirstPaintCloak(form));
    }

    private sealed class FirstPaintCloak
    {
        private readonly Form _form;
        private bool _cloaked;

        internal FirstPaintCloak(Form form)
        {
            _form = form;
            form.HandleCreated += OnHandleCreated;
            form.Shown += OnShown;
            form.FormClosed += (_, _) => Uncloak();
        }

        private void OnHandleCreated(object? sender, EventArgs e)
        {
            // Only the first window: a recreated handle on a visible form must
            // never be hidden.
            _form.HandleCreated -= OnHandleCreated;
            if (!IsDark || SystemInformation.HighContrast) return;
            int cloak = 1;
            _cloaked = NativeMethods.DwmSetWindowAttribute(_form.Handle, DwmwaCloak, ref cloak, sizeof(int)) == 0;
            // Dark caption and native control themes before the first frame.
            ApplyNativeWindow(_form.Handle);
            if (!_cloaked) return;
            // Never leave a window hidden if it is shown without a Shown event.
            var fallback = new System.Windows.Forms.Timer { Interval = 1000 };
            fallback.Tick += (_, _) =>
            {
                fallback.Dispose();
                Uncloak();
            };
            fallback.Start();
        }

        private void OnShown(object? sender, EventArgs e)
        {
            _form.Shown -= OnShown;
            if (!_cloaked || _form.IsDisposed) return;
            // Controls created during load (for example on other tabs) get their
            // native theme now; then paint everything before revealing it.
            ApplyNativeWindow(_form.Handle);
            _form.Refresh();
            // Reveal after queued paints from the same Shown pass have run.
            _form.BeginInvoke(Uncloak);
        }

        private void Uncloak()
        {
            if (!_cloaked || !_form.IsHandleCreated) return;
            _cloaked = false;
            int cloak = 0;
            NativeMethods.DwmSetWindowAttribute(_form.Handle, DwmwaCloak, ref cloak, sizeof(int));
        }
    }
}
