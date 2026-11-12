using System.Text.Json;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class DisabledControlThemeTests
{
    [Theory]
    [InlineData(false, 1F)]
    [InlineData(false, 1.5F)]
    [InlineData(false, 2F)]
    [InlineData(false, 2.5F)]
    [InlineData(true, 1F)]
    [InlineData(true, 1.5F)]
    [InlineData(true, 2F)]
    [InlineData(true, 2.5F)]
    public async Task DisabledControlsRemainReadableWithoutChangingTheirDataOrAvailability(bool dark, float scale)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var font = new Font(owner.Font.FontFamily, owner.Font.Size * scale);
                var results = new List<object>();
                string? directory = Environment.GetEnvironmentVariable("MULTIEXPLORER_DISABLED_CAPTURE");
                if (directory is not null) Directory.CreateDirectory(directory);
                foreach ((string name, Control control) in Controls())
                {
                    using (control)
                    {
                        owner.Controls.Add(control);
                        control.Font = font;
                        control.Size = new Size((int)(340 * scale), (int)((control is GroupBox ? 70 : control is TextBox { Multiline: true } ? 64 : 36) * scale));
                        control.Enabled = false;
                        ThemeManager.ApplyTo(owner);
                        string originalText = control.Text;
                        string? originalRtf = (control as RichTextBox)?.Rtf;
                        int clicks = 0;
                        control.Click += (_, _) => clicks++;
                        _ = control.Handle;
                        using var image = new Bitmap(control.Width, control.Height);
                        control.DrawToBitmap(image, control.ClientRectangle);
                        if (directory is not null) image.Save(Path.Combine(directory, $"{name}-{dark}-{scale}.png"));
                        var colors = new Dictionary<int, int>();
                        Rectangle text = control.ClientRectangle;
                        for (int y = text.Top; y < Math.Min(text.Bottom, image.Height); y++)
                            for (int x = text.Left; x < Math.Min(text.Right, image.Width); x++)
                            {
                                int color = image.GetPixel(x, y).ToArgb();
                                colors[color] = colors.GetValueOrDefault(color) + 1;
                            }
                        if (dark && !SystemInformation.HighContrast)
                            Assert.True(colors.GetValueOrDefault(ThemeManager.DisabledText.ToArgb()) >= 4,
                                $"{name} lacks readable disabled text at {scale * 100}%.");
                        Assert.False(control.Enabled);
                        if (control is Button button) button.PerformClick();
                        Assert.Equal(0, clicks);
                        Assert.Equal(originalText, control.Text);
                        if (originalRtf is not null) Assert.Equal(originalRtf, ((RichTextBox)control).Rtf);
                        results.Add(new
                        {
                            Name = name,
                            ForeColor = control.ForeColor.ToArgb(),
                            TopColors = colors.OrderByDescending(pair => pair.Value).Take(7)
                                .Select(pair => new { Color = $"#{pair.Key & 0xffffff:X6}", Pixels = pair.Value }),
                        });
                        control.Enabled = true;
                        using var restored = new Bitmap(control.Width, control.Height);
                        control.DrawToBitmap(restored, control.ClientRectangle);
                        Assert.True(control.Enabled);
                        Assert.Equal(originalText, control.Text);
                    }
                }
                if (directory is not null)
                    File.WriteAllText(Path.Combine(directory, $"metrics-{dark}-{scale}.json"), JsonSerializer.Serialize(results,
                        new JsonSerializerOptions { WriteIndented = true }));
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void DisabledPaletteHasReadableContrastOnDarkApplicationSurfaces()
    {
        ApplicationTheme previous = ThemeManager.Current;
        try
        {
            ThemeManager.SetCurrent(ApplicationTheme.Dark);
            foreach (Color background in new[] { ThemeManager.Background, ThemeManager.Surface,
                ThemeManager.Window, ThemeManager.NavigationSurface, ThemeManager.Filter })
                Assert.True((Luminance(ThemeManager.DisabledText) + .05) / (Luminance(background) + .05) >= 4.5);
            Assert.NotEqual(ThemeManager.Text, ThemeManager.DisabledText);
        }
        finally { ThemeManager.SetCurrent(previous); }
    }

    [Fact]
    public async Task ParentDisablingThemeChangesAndHandleRecreationKeepNativeFieldsReadable()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var panel = new Panel { Size = new(400, 180) };
                using var input = new RecreatingTextBox { Text = "Preserve this address", Width = 350 };
                using var checkbox = new CheckBox { Text = "Disabled by its parent", Top = 40, Width = 350 };
                using var combo = new ComboBox { Top = 80, Width = 350, DropDownStyle = ComboBoxStyle.DropDownList };
                combo.Items.Add("Preserve this choice");
                combo.SelectedIndex = 0;
                panel.Controls.AddRange([input, checkbox, combo]);
                owner.Controls.Add(panel);
                ThemeManager.ApplyTo(owner);
                panel.Enabled = false;
                for (int iteration = 0; iteration < 3; iteration++)
                {
                    input.RebuildHandle();
                    combo.DropDownStyle = iteration % 2 == 0 ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
                    foreach (Control control in panel.Controls)
                    {
                        using Bitmap bitmap = Render(control);
                        Assert.True(CountColor(bitmap, ThemeManager.DisabledText) > 4);
                        Assert.False(control.Enabled);
                    }
                    ThemeManager.SetCurrent(ApplicationTheme.Light);
                    ThemeManager.ApplyTo(owner);
                    using (Bitmap bitmap = Render(input)) Assert.False(input.Enabled);
                    ThemeManager.SetCurrent(ApplicationTheme.Dark);
                    ThemeManager.ApplyTo(owner);
                }
                panel.Enabled = true;
                Assert.True(input.Enabled && checkbox.Enabled && combo.Enabled);
                Assert.Equal("Preserve this address", input.Text);
                Assert.Equal(0, combo.SelectedIndex);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisabledPasswordFieldsPaintMasksWithoutExposingOrChangingTheValue(bool masked)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using TextBoxBase first = masked
                    ? new MaskedTextBox { Mask = "AAAAAAAAAA", PasswordChar = '#' }
                    : new TextBox { UseSystemPasswordChar = true };
                using TextBoxBase second = masked
                    ? new MaskedTextBox { Mask = "AAAAAAAAAA", PasswordChar = '#' }
                    : new TextBox { UseSystemPasswordChar = true };
                first.Text = "secretCode";
                second.Text = "xxxxxxxxxx";
                first.Size = second.Size = new(300, 36);
                owner.Controls.AddRange([first, second]);
                first.Enabled = second.Enabled = false;
                ThemeManager.ApplyTo(owner);
                using Bitmap firstImage = Render(first);
                using Bitmap secondImage = Render(second);
                Assert.Equal(firstImage.Size, secondImage.Size);
                for (int y = 0; y < firstImage.Height; y++)
                    for (int x = 0; x < firstImage.Width; x++)
                        Assert.Equal(firstImage.GetPixel(x, y), secondImage.GetPixel(x, y));
                Assert.Equal("secretCode", first.Text);
                Assert.Equal("xxxxxxxxxx", second.Text);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task DisabledToolbarTextUsesReadablePaletteAndRemainsNoninteractive()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var strip = new ToolStrip();
                using var item = new ToolStripButton("Disabled toolbar action") { Enabled = false, DisplayStyle = ToolStripItemDisplayStyle.Text };
                strip.Items.Add(item);
                owner.Controls.Add(strip);
                ThemeManager.ApplyTo(owner);
                int clicks = 0;
                item.Click += (_, _) => clicks++;
                using Bitmap image = Render(strip);
                Assert.True(CountColor(image, ThemeManager.DisabledText) > 4);
                item.PerformClick();
                Assert.Equal(0, clicks);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    private sealed class RecreatingTextBox : TextBox
    {
        internal void RebuildHandle() => RecreateHandle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisabledScrolledLongFieldsStillPaintTheVisibleText(bool multiline)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var field = new TextBox
                {
                    Text = new string('i', 40000) + "visible tail", Multiline = multiline,
                    WordWrap = false, ScrollBars = ScrollBars.Horizontal, Size = new(260, 70),
                };
                owner.Controls.Add(field);
                ThemeManager.ApplyTo(owner);
                field.Select(field.TextLength, 0);
                field.ScrollToCaret();
                Assert.True(field.GetCharIndexFromPosition(Point.Empty) > 32768);
                field.Enabled = false;
                using Bitmap image = Render(field);
                Assert.True(CountColor(image, ThemeManager.DisabledText) > 4);
                Assert.EndsWith("visible tail", field.Text);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(1F)]
    [InlineData(2.5F)]
    public async Task ActualSettingsSearchAndArchiveDialogsRenderDisabledStates(float scale)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.DarkDialogStates.");
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var settings = new SettingsForm(new SettingsDialogState(ApplicationTheme.Dark,
                    4, 69, false, true, false, true, false, true, false), () => { });
                using var search = new FileSearchDialog(root.FullName, new AppSettings(), new FileSearchService(),
                    () => { }, (_, _, _, _) => { });
                using var archive = new ArchiveCreateDialog([Path.Combine(root.FullName, "example.txt")], new ArchiveCreationService());
                var tabs = (TabControl)settings.Controls.Find("tabSettings", true).Single();
                tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().First(page => page.Text.Contains("Startup", StringComparison.OrdinalIgnoreCase));
                typeof(ArchiveCreateDialog).GetMethod("SetBusy", System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!.Invoke(archive, [true]);
                using var font = new Font(owner.Font.FontFamily, owner.Font.Size * scale);
                (Form Dialog, string Name, string Target)[] dialogs =
                [
                    (settings, "settings", "chkShowStartupNotification"),
                    (search, "search", "searchUseRegex"),
                    (archive, "archive", "cmbFormat"),
                ];
                foreach ((Form dialog, string name, string target) in dialogs)
                {
                    dialog.Font = font;
                    dialog.Scale(new SizeF(scale, scale));
                    dialog.PerformLayout();
                    Control control = dialog.Controls.Find(target, true).Single();
                    Assert.False(control.Enabled);
                    using Bitmap item = Render(control);
                    Assert.True(CountColor(item, ThemeManager.DisabledText) > 4, target);
                    if (Environment.GetEnvironmentVariable("MULTIEXPLORER_DISABLED_CAPTURE") is { } directory)
                    {
                        Directory.CreateDirectory(directory);
                        Control layout = dialog.Controls[0];
                        layout.Font = font;
                        owner.ClientSize = dialog.ClientSize;
                        owner.Controls.Add(layout);
                        layout.PerformLayout();
                        ThemeManager.ApplyTo(owner);
                        using Bitmap image = Render(layout);
                        image.Save(Path.Combine(directory, $"dialog-{name}-{scale}.png"));
                        owner.Controls.Remove(layout);
                        dialog.Controls.Add(layout);
                    }
                }
            }
            finally
            {
                ThemeManager.SetCurrent(previous);
                root.Delete(recursive: true);
            }
            return Task.CompletedTask;
        });
    }

    private static Bitmap Render(Control control)
    {
        var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        return bitmap;
    }
    private static int CountColor(Bitmap image, Color color)
    {
        int count = 0;
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                if (image.GetPixel(x, y).ToArgb() == color.ToArgb()) count++;
        return count;
    }
    private static double Luminance(Color color)
    {
        static double Linear(byte value) => value / 255D <= .04045 ? value / 255D / 12.92
            : Math.Pow((value / 255D + .055) / 1.055, 2.4);
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    private static IEnumerable<(string Name, Control Control)> Controls()
    {
        const string text = "Disabled control text";
        yield return ("label", new Label { Text = text });
        yield return ("link", new LinkLabel { Text = text });
        yield return ("checkbox", new CheckBox { Text = text, Checked = true });
        yield return ("radio", new RadioButton { Text = text, Checked = true });
        yield return ("group", new GroupBox { Text = text });
        yield return ("button", new Button { Text = text });
        yield return ("rounded", new RoundedButton { Text = text });
        yield return ("textbox", new TextBox { Text = text });
        yield return ("multiline", new TextBox { Text = text, Multiline = true });
        yield return ("richtext", new RichTextBox { Text = text });
        foreach (ComboBoxStyle style in new[] { ComboBoxStyle.DropDownList, ComboBoxStyle.DropDown })
        {
            var combo = new ComboBox { DropDownStyle = style };
            combo.Items.Add(text);
            combo.SelectedIndex = 0;
            yield return ("combo-" + style, combo);
        }
        yield return ("numeric", new NumericUpDown { Maximum = 999, Value = 123 });
        yield return ("masked-time", new MaskedTextBox { Mask = "00:00:00", Text = "12:34:00" });
    }
}
