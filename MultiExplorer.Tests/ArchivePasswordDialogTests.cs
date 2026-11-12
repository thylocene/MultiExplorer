namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ArchivePasswordDialogTests
{
    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task PasswordDialogIsMaskedThemedAndFitsAtSupportedScales(float scale, bool dark)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(form =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var dialog = new ArchivePasswordDialog(@"C:\Some long archive path\Documents.7z", true);
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = new Point(-30000, -30000);
                dialog.Show(form);
                dialog.Scale(new SizeF(scale, scale));
                dialog.PerformLayout();
                var password = (TextBox)dialog.Controls.Find("txtPassword", true).Single();
                Assert.True(password.UseSystemPasswordChar);
                Assert.Equal(ThemeManager.Text, password.ForeColor);
                password.Text = "  spaces are part of the password  ";
                Assert.Equal(password.Text, dialog.Password);
                var show = (CheckBox)dialog.Controls.Find("chkShowPassword", true).Single();
                show.Checked = true;
                Assert.False(password.UseSystemPasswordChar);
                show.Checked = false;
                Assert.True(password.UseSystemPasswordChar);
                foreach (Control control in Descendants(dialog).Where(control => control is RoundedButton or TextBox or Label or CheckBox))
                {
                    Rectangle bounds = dialog.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                    Assert.True(dialog.ClientRectangle.Contains(bounds), $"{control.Name} {control.Text}: {bounds}, client {dialog.ClientRectangle}");
                    if (control is RoundedButton)
                        Assert.True(control.Width >= TextRenderer.MeasureText(control.Text, control.Font).Width);
                }
                return Task.CompletedTask;
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrowserPromptsOnUiThreadAndCanUnlockOrCancel(bool cancel)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Archives", "Password.Headers.7z");
            using var browser = new ArchiveBrowserControl(path) { Dock = DockStyle.Fill };
            form.Controls.Add(browser);
            int prompts = 0;
            using var timer = new System.Windows.Forms.Timer { Interval = 20 };
            timer.Tick += (_, _) =>
            {
                var dialog = Application.OpenForms.OfType<ArchivePasswordDialog>().FirstOrDefault();
                if (dialog is null) return;
                prompts++;
                dialog.Controls.Find("txtPassword", true).Single().Text = "me-test";
                dialog.DialogResult = cancel ? DialogResult.Cancel : DialogResult.OK;
                dialog.Close();
            };
            timer.Start();
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => browser.LoadArchiveAsync());
            else
            {
                await browser.LoadArchiveAsync();
                Assert.False(browser.IsBusy);
                Assert.Equal(2, browser.ItemCount);
            }
            Assert.Equal(1, prompts);
        });
    }

    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(control => new[] { control }.Concat(Descendants(control)));

    [Fact]
    public async Task CancellingHeaderPasswordRestoresContainingPane()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Archives");
            using var pane = new PanelView { Dock = DockStyle.Fill };
            form.Controls.Add(pane);
            pane.SetArchiveBrowsing(true);
            typeof(PanelView).GetMethod("AddHostInternal", hidden)!.Invoke(pane, [root]);
            typeof(PanelView).GetField("_active", hidden)!.SetValue(pane, 0);
            bool prompted = false;
            using var timer = new System.Windows.Forms.Timer { Interval = 20 };
            timer.Tick += (_, _) =>
            {
                var dialog = Application.OpenForms.OfType<ArchivePasswordDialog>().FirstOrDefault();
                if (dialog is null) return;
                prompted = true;
                dialog.DialogResult = DialogResult.Cancel;
                dialog.Close();
            };
            timer.Start();
            pane.NavigateTo(Path.Combine(root, "Password.Headers.7z"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!prompted || pane.IsBrowsingArchive) await Task.Delay(20, timeout.Token);
            Assert.Empty(pane.Controls.OfType<ArchiveBrowserControl>());
            Assert.Equal(root, pane.CurrentPath());
        });
    }
}
