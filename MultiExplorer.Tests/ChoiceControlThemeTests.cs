using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ChoiceControlThemeTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task SliderUsesDarkChannelAndThumbWithoutChangingNativeKeyboardInput(bool disabled, bool vertical) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            Application.EnableVisualStyles();
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var slider = new TrackBar
                {
                    Minimum = 1, Maximum = 9, Value = 5, Enabled = !disabled,
                    Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
                    Size = vertical ? new(60, 250) : new(250, 60),
                };
                owner.Controls.Add(slider);
                ThemeManager.ApplyTo(owner);
                int themePass = 0;
                foreach (bool dark in new[] { true, false, true })
                {
                    themePass++;
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    ThemeManager.ApplyTo(owner);
                    slider.Refresh();
                    Assert.Equal(5, slider.Value);
                    if (!dark) continue;
                    var channel = new NativeMethods.RECT();
                    var thumb = new NativeMethods.RECT();
                    SendMessageRectangle(slider.Handle, 0x041A, IntPtr.Zero, ref channel);
                    SendMessageRectangle(slider.Handle, 0x0419, IntPtr.Zero, ref thumb);
                    using var bitmap = new Bitmap(slider.Width, slider.Height);
                    slider.DrawToBitmap(bitmap, slider.ClientRectangle);
                    // TBM_GETCHANNELRECT reports horizontal coordinates even for a vertical trackbar.
                    Point point = vertical ? new((channel.Top + channel.Bottom) / 2, channel.Left + 2)
                        : new(channel.Left + 2, (channel.Top + channel.Bottom) / 2);
                    Assert.True(ThemeManager.Border.ToArgb() == bitmap.GetPixel(point.X, point.Y).ToArgb(),
                        $"Channel pass {themePass}, point {point}, native rectangle {channel.Left},{channel.Top},{channel.Right},{channel.Bottom}, "
                        + $"window hook {NativeWindow.FromHandle(slider.Handle)?.GetType().FullName}, pixel {bitmap.GetPixel(point.X, point.Y)}");
                    Assert.Equal((disabled ? ThemeManager.DisabledText : ThemeManager.Accent).ToArgb(),
                        bitmap.GetPixel((thumb.Left + thumb.Right) / 2, (thumb.Top + thumb.Bottom) / 2).ToArgb());
                }
                slider.Enabled = true;
                NativeMethods.SendMessageI(slider.Handle, 0x0100 /* WM_KEYDOWN */, (IntPtr)Keys.Right, IntPtr.Zero);
                Assert.NotEqual(5, slider.Value);
                Assert.InRange(slider.Value, slider.Minimum, slider.Maximum);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageRectangle(IntPtr window, int message, IntPtr wParam, ref NativeMethods.RECT rectangle);

    [Theory]
    [InlineData(ComboBoxStyle.DropDown, false)]
    [InlineData(ComboBoxStyle.DropDownList, false)]
    [InlineData(ComboBoxStyle.DropDown, true)]
    [InlineData(ComboBoxStyle.DropDownList, true)]
    public async Task DropdownRowsKeepHoveredTextReadableWithoutChangingTheSelection(ComboBoxStyle style, bool dark)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var combo = new ComboBox { DropDownStyle = style, Width = 240 };
                combo.Items.AddRange(["January", "June"]);
                combo.SelectedIndex = 0;
                owner.Controls.Add(combo);
                ThemeManager.ApplyTo(owner);
                ThemeManager.ApplyTo(owner);
                foreach (DrawItemState state in new[] { DrawItemState.None, DrawItemState.Selected, DrawItemState.Selected | DrawItemState.Focus })
                {
                    using var bitmap = new Bitmap(240, 36);
                    using Graphics graphics = Graphics.FromImage(bitmap);
                    var args = new DrawItemEventArgs(graphics, combo.Font, new(0, 0, bitmap.Width, bitmap.Height), 1, state);
                    typeof(ComboBox).GetMethod("OnDrawItem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(combo, [args]);
                    Assert.Equal(((state & DrawItemState.Selected) != 0 ? ThemeManager.MenuHighlight : ThemeManager.Window).ToArgb(),
                        bitmap.GetPixel(4, 4).ToArgb());
                    Assert.True(CountColor(bitmap, ThemeManager.Text) > 4);
                    Assert.Equal(0, combo.SelectedIndex);
                }
                using var largerFont = new Font(combo.Font.FontFamily, combo.Font.Size * 2);
                combo.Font = largerFont;
                Assert.True(combo.ItemHeight >= combo.Font.Height);
                Assert.Equal("January", combo.Text);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(CheckState.Unchecked, true)]
    [InlineData(CheckState.Checked, true)]
    [InlineData(CheckState.Indeterminate, true)]
    [InlineData(CheckState.Checked, false)]
    public async Task DarkCheckboxesUseTheSharedPaletteAndKeepThreeStateInput(CheckState state, bool enabled)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var panel = new Panel { Size = new(320, 60) };
                using var check = new CheckBox { Text = "Include time", ThreeState = true, CheckState = state, Size = new(280, 40) };
                panel.Controls.Add(check);
                owner.Controls.Add(panel);
                ThemeManager.ApplyTo(owner);
                panel.Enabled = enabled;
                using (var bitmap = new Bitmap(check.Width, check.Height))
                {
                    check.DrawToBitmap(bitmap, check.ClientRectangle);
                    Assert.Equal(0, CountColor(bitmap, Color.White));
                    Assert.True(CountColor(bitmap, enabled ? ThemeManager.Text : ThemeManager.DisabledText) > 4);
                    if (enabled && state != CheckState.Unchecked)
                        Assert.True(CountColor(bitmap, ThemeManager.Accent) > 10);
                }
                Assert.Equal(state, check.CheckState);
                panel.Enabled = true;
                check.CheckState = CheckState.Unchecked;
                MethodInfo click = typeof(CheckBox).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
                foreach (CheckState expected in new[] { CheckState.Checked, CheckState.Indeterminate, CheckState.Unchecked })
                {
                    click.Invoke(check, [EventArgs.Empty]);
                    Assert.Equal(expected, check.CheckState);
                }
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    private static int CountColor(Bitmap bitmap, Color color) => Enumerable.Range(0, bitmap.Width)
        .Sum(x => Enumerable.Range(0, bitmap.Height).Count(y => bitmap.GetPixel(x, y).ToArgb() == color.ToArgb()));
}
