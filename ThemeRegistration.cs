using System.Runtime.CompilerServices;

namespace MultiExplorer;

/// <summary>Owns discovery and lifetime hooks; each host supplies its existing palette and native treatment.</summary>
internal sealed class ThemeRegistration
{
    private static readonly ConditionalWeakTable<Control, Binding> Bindings = new();
    private readonly Action<Control> _applyPalette;
    private readonly Action<Control, bool> _applyNativeTheme;
    private readonly Func<Control, bool>? _applyCustomTheme;

    internal ThemeRegistration(Action<Control> applyPalette, Action<Control, bool> applyNativeTheme,
        Func<Control, bool>? applyCustomTheme = null)
    {
        ArgumentNullException.ThrowIfNull(applyPalette);
        ArgumentNullException.ThrowIfNull(applyNativeTheme);
        _applyPalette = applyPalette;
        _applyNativeTheme = applyNativeTheme;
        _applyCustomTheme = applyCustomTheme;
    }

    internal void ApplyTo(Control root, bool applyCustomRoot = true)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root.IsDisposed || root.Disposing) return;
        if (root.InvokeRequired)
        {
            root.Invoke(new Action(() => ApplyTo(root, applyCustomRoot)));
            return;
        }
        ApplyTree(root, applyCustomRoot);
    }

    private void ApplyTree(Control control, bool applyCustomTheme)
    {
        if (control.IsDisposed || control.Disposing) return;
        if (applyCustomTheme && _applyCustomTheme?.Invoke(control) == true) return;

        // Reparenting changes the policy owner, not the number of subscriptions.
        Binding binding = Bindings.GetValue(control, static value => new(value));
        bool ownerChanged = binding.Owner is not null && !ReferenceEquals(binding.Owner, this);
        binding.Owner = this;
        ApplySharedTreatments(control);
        _applyPalette(control);
        foreach (Control child in control.Controls.Cast<Control>().ToArray())
            ApplyTree(child, applyCustomTheme: true);
        if (control.IsHandleCreated) _applyNativeTheme(control, ownerChanged);
    }

    private static void ApplySharedTreatments(Control control)
    {
        UpDownControlTheme.ApplyTo(control);
        if (!ChoiceControlTheme.ApplyTo(control)) DisabledControlTheme.ApplyTo(control);
        if (control is ScrollBar scrollBar && scrollBar.Parent is DataGridView)
            DarkGridScrollBar.Attach(scrollBar);
    }

    private sealed class Binding : IDisposable
    {
        private readonly Control _control;
        internal ThemeRegistration? Owner { get; set; }

        internal Binding(Control control)
        {
            _control = control;
            control.HandleCreated += OnHandleCreated;
            control.ControlAdded += OnControlAdded;
            control.Disposed += OnDisposed;
        }

        private void OnHandleCreated(object? sender, EventArgs e) => Owner?._applyNativeTheme(_control, false);

        private void OnControlAdded(object? sender, ControlEventArgs e)
        {
            if (_control.IsDisposed || _control.Disposing) return;
            if (e.Control is { } child) Owner?.ApplyTo(child);
        }

        private void OnDisposed(object? sender, EventArgs e) => Dispose();

        public void Dispose()
        {
            _control.HandleCreated -= OnHandleCreated;
            _control.ControlAdded -= OnControlAdded;
            _control.Disposed -= OnDisposed;
            Owner = null;
            Bindings.Remove(_control);
        }
    }
}
