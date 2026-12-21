extern alias OperationHost;
using System.ComponentModel;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ThemeRegistrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LateOverflowingPanelsUseSharedScrollbarsInBothHosts(bool operationHost) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            Host.ApplicationTheme previousHost = Host.ThemeManager.Current;
            try
            {
                using Host.CopyConflictDialog? dialog = operationHost ? new(1) : null;
                Form root = dialog is null ? owner : dialog;
                if (dialog is not null)
                {
                    dialog.StartPosition = FormStartPosition.Manual;
                    dialog.Location = new(-30000, -30000);
                    dialog.Show(owner);
                }
                ApplyTheme();
                using var panel = new Panel { AutoScroll = true, Size = new(180, 100) };
                root.Controls.Add(panel);
                panel.BringToFront();
                panel.AutoScrollMinSize = new(600, 600);
                _ = panel.Handle;
                foreach (bool dark in new[] { true, false, true })
                {
                    if (operationHost) Host.ThemeManager.SetCurrent(dark ? Host.ApplicationTheme.Dark : Host.ApplicationTheme.Light);
                    else ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    ApplyTheme();
                    panel.Refresh();
                    var surfaces = new List<Control>();
                    NativeMethods.EnumChildWindows(root.Handle, (window, _) =>
                    {
                        if (Control.FromHandle(window) is { Name: "textVerticalScrollTheme" or "textHorizontalScrollTheme" or "textScrollCornerTheme" } surface
                            && surface.Visible) surfaces.Add(surface);
                        return true;
                    }, IntPtr.Zero);
                    Assert.Equal(dark ? 3 : 0, surfaces.Count);
                    foreach (Control surface in surfaces)
                    {
                        using var image = new Bitmap(surface.Width, surface.Height);
                        surface.DrawToBitmap(image, surface.ClientRectangle);
                        Assert.Equal((operationHost ? Host.ThemeManager.Surface : ThemeManager.Surface).ToArgb(), image.GetPixel(0, 0).ToArgb());
                    }
                }
                NativeMethods.SendMessageI(panel.Handle, 0x0115, (IntPtr)3, IntPtr.Zero);
                Assert.True(panel.AutoScrollPosition.Y < 0);

                void ApplyTheme()
                {
                    if (dialog is not null) dialog.ApplyTheme();
                    else ThemeManager.ApplyTo(root);
                }
            }
            finally
            {
                ThemeManager.SetCurrent(previous);
                Host.ThemeManager.SetCurrent(previousHost);
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task ReparentingKeepsHandleRecreationWithTheCurrentHostAndThemesNewChildrenOnce() =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var firstRoot = new Panel();
            using var secondRoot = new Panel();
            using var subtree = new Panel();
            using var input = new RecreatingTextBox { Text = "Retained input" };
            subtree.Controls.Add(input);
            owner.Controls.AddRange([firstRoot, secondRoot]);
            var firstNative = new List<Control>();
            var secondNative = new List<Control>();
            var secondManaged = new List<Control>();
            var first = new ThemeRegistration(static _ => { }, (control, _) => firstNative.Add(control));
            var second = new ThemeRegistration(secondManaged.Add, (control, _) => secondNative.Add(control));
            first.ApplyTo(firstRoot);
            second.ApplyTo(secondRoot);
            firstRoot.Controls.Add(subtree);
            for (int iteration = 0; iteration < 3; iteration++)
            {
                secondRoot.Controls.Add(subtree);
                firstRoot.Controls.Add(subtree);
            }
            secondRoot.Controls.Add(subtree);
            _ = input.Handle;
            firstNative.Clear();
            secondNative.Clear();
            input.RebuildHandle();
            Assert.DoesNotContain(input, firstNative);
            Assert.Single(secondNative, control => ReferenceEquals(control, input));
            Assert.Equal("Retained input", input.Text);

            secondManaged.Clear();
            using var lateChild = new Label { Text = "Added after reparenting" };
            subtree.Controls.Add(lateChild);
            Assert.Single(secondManaged, control => ReferenceEquals(control, lateChild));
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HostPalettesAndInputSurviveLateControlsReparentingAndHandleRecreation(bool operationHost) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            Host.ApplicationTheme previousHost = Host.ThemeManager.Current;
            try
            {
                using Host.CopyConflictDialog? dialog = operationHost ? new(1) : null;
                Form root = dialog is null ? owner : dialog;
                if (dialog is not null)
                {
                    dialog.ShowInTaskbar = false;
                    dialog.StartPosition = FormStartPosition.Manual;
                    dialog.Location = new(-30000, -30000);
                    dialog.Show(owner);
                }
                using var first = new Panel { Size = new(500, 350) };
                using var second = new Panel { Size = new(500, 350) };
                root.Controls.AddRange([first, second]);
                ApplyTheme();
                using var subtree = new Panel { Size = new(460, 320) };
                using var input = new RecreatingTextBox { Text = "Editable value", Width = 220 };
                using var combo = new ComboBox { Top = 35, Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
                combo.Items.AddRange(["First", "Second"]);
                combo.SelectedIndex = 1;
                using var choice = new CheckBox { Top = 70, Text = "Retained choice", Checked = true };
                using var number = new NumericUpDown { Top = 100, Value = 7 };
                var rows = new BindingList<ThemeRow>([new("First row"), new("Second row")]);
                using var grid = new DataGridView
                {
                    Top = 135, Size = new(420, 160), AutoGenerateColumns = false,
                    AllowUserToAddRows = false, DataSource = rows,
                };
                grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(ThemeRow.Text), Width = 800 });
                subtree.Controls.AddRange([input, combo, choice, number, grid]);
                first.Controls.Add(subtree);
                foreach (bool dark in new[] { false, true, false, true })
                {
                    if (operationHost) Host.ThemeManager.SetCurrent(dark ? Host.ApplicationTheme.Dark : Host.ApplicationTheme.Light);
                    else ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    second.Controls.Add(subtree);
                    first.Controls.Add(subtree);
                    ApplyTheme();
                    input.RebuildHandle();
                    combo.DropDownStyle = ComboBoxStyle.DropDown;
                    combo.DropDownStyle = ComboBoxStyle.DropDownList;
                    Color field = operationHost ? Host.ThemeManager.Background : ThemeManager.Window;
                    Color text = operationHost ? Host.ThemeManager.Text : ThemeManager.Text;
                    Assert.Equal(field, input.BackColor);
                    Assert.Equal(field, combo.BackColor);
                    Assert.Equal(text, input.ForeColor);
                    Assert.Equal(DrawMode.OwnerDrawFixed, combo.DrawMode);
                    Assert.Equal(operationHost ? Host.ThemeManager.Surface : ThemeManager.Window, grid.DefaultCellStyle.BackColor);
                    Assert.Equal(operationHost ? Host.ThemeManager.Surface : ThemeManager.ActiveSelection, grid.DefaultCellStyle.SelectionBackColor);
                    Assert.Equal(1, combo.SelectedIndex);
                    Assert.True(choice.Checked);
                    Assert.Equal(7, number.Value);
                    Assert.Equal(2, rows.Count);
                    input.SelectAll();
                    NativeMethods.SendMessageI(input.Handle, 0x0102 /* WM_CHAR */, (nint)'Z', 0);
                    Assert.Equal("Z", input.Text);
                    input.Text = "Editable value";
                }
                rows.Add(new("Added through the binding source"));
                Assert.Equal(3, grid.Rows.Count);
                using var lateInput = new TextBox { Text = "Late descendant" };
                subtree.Controls.Add(lateInput);
                Assert.Equal(operationHost ? Host.ThemeManager.Background : ThemeManager.Window, lateInput.BackColor);

                void ApplyTheme()
                {
                    if (dialog is not null) dialog.ApplyTheme();
                    else ThemeManager.ApplyTo(root);
                }
            }
            finally
            {
                ThemeManager.SetCurrent(previous);
                Host.ThemeManager.SetCurrent(previousHost);
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task MovingBetweenApplicationAndOperationDialogChangesThePaletteOwner() =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                ThemeManager.ApplyTo(owner);
                using var dialog = new CopyConflictDialog(1);
                using var subtree = new Panel();
                using var input = new RecreatingTextBox { Text = "Preserve across hosts" };
                subtree.Controls.Add(input);
                for (int iteration = 0; iteration < 3; iteration++)
                {
                    owner.Controls.Add(subtree);
                    input.RebuildHandle();
                    Assert.Equal(ThemeManager.Window, input.BackColor);
                    dialog.Controls.Add(subtree);
                    // A general application pass must honor the dialog's palette.
                    ThemeManager.ApplyTo(dialog);
                    input.RebuildHandle();
                    Assert.Equal(ThemeManager.Background, input.BackColor);
                    using var child = new TextBox();
                    subtree.Controls.Add(child);
                    Assert.Equal(ThemeManager.Background, child.BackColor);
                }
                Assert.Equal("Preserve across hosts", input.Text);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    private sealed record ThemeRow(string Text);

    private sealed class RecreatingTextBox : TextBox
    {
        internal void RebuildHandle()
        {
            _ = Handle;
            RecreateHandle();
        }
    }
}
