namespace MultiExplorer;

internal sealed class SearchDateSelector : TableLayoutPanel
{
    private readonly CheckBox _enabled;
    private readonly RoundedButton _choose;
    private readonly ThemedToolTip _toolTip = new() { ShowAlways = true };
    private readonly string _caption;
    private SearchDateLimit _selection = new(DateTime.Today);

    internal SearchDateLimit? Limit => _enabled.Checked ? _selection : null;

    internal SearchDateSelector(string name, string field, bool before)
    {
        Name = name;
        _caption = $"{field} — {(before ? "On or Before" : "On or After")}";
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Fill;
        ColumnCount = 2;
        RowCount = 1;
        Margin = new Padding(3, 4, 8, 4);
        ColumnStyles.Add(new(SizeType.AutoSize));
        ColumnStyles.Add(new(SizeType.Percent, 100));
        RowStyles.Add(new(SizeType.AutoSize));
        _enabled = new CheckBox
        {
            Name = name + "Enabled", Text = before ? "On or Before" : "On or After",
            AccessibleName = _caption + " enabled", AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 3, 8, 3),
        };
        _choose = new RoundedButton
        {
            Name = name + "Choose", Text = "Choose date…", AccessibleName = _caption,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(150, 32), Anchor = AnchorStyles.Left,
            Margin = Padding.Empty, Padding = new Padding(8, 3, 8, 3), Enabled = false,
        };
        _enabled.CheckedChanged += (_, _) => UpdateSelection();
        _toolTip.SetToolTip(_enabled,
            $"Only include files whose {field.ToLowerInvariant()} date is on or {(before ? "before" : "after")} the chosen date. You can also specify a time.");
        _choose.Click += (_, _) =>
        {
            using var dialog = new SearchDateTimeDialog(_caption, _selection);
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                _selection = dialog.SelectedLimit;
                UpdateSelection();
            }
        };
        Controls.Add(_enabled, 0, 0);
        Controls.Add(_choose, 1, 0);
    }

    private void UpdateSelection()
    {
        _choose.Enabled = _enabled.Checked;
        _choose.Text = _enabled.Checked ? _selection.DisplayText + " …" : "Choose date…";
        _choose.AccessibleDescription = _enabled.Checked
            ? $"{_caption}: {_selection.DisplayText}. Opens the date and optional time selector."
            : "Enable this date restriction to choose a date and optional time.";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _toolTip.Dispose();
        base.Dispose(disposing);
    }
}
