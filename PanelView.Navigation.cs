namespace MultiExplorer;

public sealed partial class PanelView
{
    private NavigationFocusRestoration? _navigationFocusRestoration;

    private sealed class NavigationFocusRestoration(PanelView owner, ExplorerHost host) : IMessageFilter, IDisposable
    {
        private readonly IntPtr _fallbackFocus = NativeMethods.GetFocus();
        private bool _cancelled;

        internal ExplorerHost Host { get; } = host;

        internal void Register() => Application.AddMessageFilter(this);

        internal void Restore()
        {
            // Hiding the loading list makes WinForms select another tab stop.
            // Return only that automatic focus transfer, never a later user choice.
            if (!_cancelled && ReferenceEquals(Host, owner.ActiveHost)
                && _fallbackFocus != IntPtr.Zero && NativeMethods.GetFocus() == _fallbackFocus)
                owner._managedDetailsListView.Focus();
        }

        public bool PreFilterMessage(ref Message message)
        {
            if (_cancelled) return false;
            if (message.Msg == 0x0100 /* WM_KEYDOWN */
                && message.WParam == (IntPtr)Keys.Back && ModifierKeys == Keys.None
                && ReferenceEquals(Host, owner.ActiveHost)
                && NativeMethods.GetFocus() == _fallbackFocus)
            {
                owner.ExecuteCommand(CommandBar.Cmd.GoToParent);
                return true;
            }

            if (message.Msg is 0x0100 or 0x0104 /* WM_KEYDOWN / WM_SYSKEYDOWN */
                or 0x0201 or 0x0203 or 0x0204 or 0x0206 or 0x0207 or 0x0209
                or 0x020B or 0x020D /* mouse button down/double-click */
                or 0x00A1 or 0x00A3 or 0x00A4 or 0x00A6 or 0x00A7 or 0x00A9
                or 0x00AB or 0x00AD /* non-client button down/double-click */)
                _cancelled = true;
            return false;
        }

        public void Dispose()
        {
            _cancelled = true;
            Application.RemoveMessageFilter(this);
        }
    }

    private void CancelNavigationFocusRestoration()
    {
        _navigationFocusRestoration?.Dispose();
        _navigationFocusRestoration = null;
    }
}
