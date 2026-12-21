using System.Globalization;

namespace MultiExplorer;

internal sealed class SearchDateTimeDialog : Form
{
    private readonly SearchCalendar _calendar;
    private readonly CheckBox _includeTime;
    private readonly MaskedTextBox _time;
    private readonly ThemedToolTip _toolTip = new() { ShowAlways = true };

    internal SearchDateLimit SelectedLimit => new(_calendar.SelectionStart.Date
        .Add(_includeTime.Checked ? ReadTime().ToTimeSpan() : TimeSpan.Zero), _includeTime.Checked);

    private TimeOnly ReadTime() => TimeOnly.TryParseExact(_time.Text, "HH:mm:ss", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out TimeOnly time) ? time
        : throw new ArgumentException("Enter a time from 00:00:00 to 23:59:59.");

    internal SearchDateTimeDialog(string caption, SearchDateLimit selection)
    {
        ArgumentNullException.ThrowIfNull(caption);
        ArgumentNullException.ThrowIfNull(selection);
        SuspendLayout();
        Name = "searchDateTimeDialog";
        Text = caption;
        Font = SystemFonts.MessageBoxFont;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(350, 0);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(10),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int row = 0; row < 5; row++) layout.RowStyles.Add(new(SizeType.AutoSize));
        var selectedDate = new Label
        {
            Name = "searchSelectedDate", AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 0, 4),
        };
        _calendar = new SearchCalendar
        {
            Name = "searchCalendar",
            Margin = new Padding(0, 0, 0, 6),
        };
        _calendar.SetDate(selection.Value.Date);
        _calendar.DateChanged += (_, _) => selectedDate.Text = new SearchDateLimit(_calendar.SelectionStart).DisplayText;
        selectedDate.Text = new SearchDateLimit(selection.Value).DisplayText;
        _includeTime = new CheckBox
        {
            Name = "searchIncludeTime", Text = "Include &time", AutoSize = true,
            Checked = selection.IncludeTime, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 3, 12, 3),
        };
        _time = new MaskedTextBox
        {
            Name = "searchDateTime", Culture = CultureInfo.InvariantCulture, Mask = "00:00:00", Width = 110,
            Text = selection.Lower.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            Enabled = selection.IncludeTime, AccessibleName = "Time, hours minutes and seconds",
        };
        _includeTime.CheckedChanged += (_, _) => _time.Enabled = _includeTime.Checked;
        _toolTip.SetToolTip(_includeTime,
            "Restrict the date boundary to a specific local time. Leave unchecked to include the whole chosen day.");
        var timeRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true,
            Margin = new Padding(0, 0, 0, 8) };
        timeRow.Controls.AddRange([_includeTime, _time]);
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Margin = Padding.Empty,
        };
        var cancel = new RoundedButton { Name = "searchDateCancel", Text = "Cancel", AutoSize = true,
            MinimumSize = new Size(95, 34), DialogResult = DialogResult.Cancel };
        var ok = new RoundedButton { Name = "searchDateOK", Text = "OK", AutoSize = true,
            MinimumSize = new Size(95, 34) };
        var error = new Label { Name = "searchDateError", AutoSize = true, Dock = DockStyle.Fill, Visible = false };
        ok.Click += (_, _) =>
        {
            if (_includeTime.Checked)
            {
                try { _ = ReadTime(); }
                catch (ArgumentException ex) { error.Text = ex.Message; error.Visible = true; _time.Focus(); return; }
            }
            DialogResult = DialogResult.OK;
        };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(selectedDate, 0, 0);
        layout.Controls.Add(_calendar, 0, 1);
        layout.Controls.Add(timeRow, 0, 2);
        layout.Controls.Add(error, 0, 3);
        layout.Controls.Add(buttons, 0, 4);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ThemeManager.ApplyTo(this);
        _calendar.RefreshDays();
        Shown += (_, _) =>
        {
            ThemeManager.ApplyNativeWindow(Handle);
            FitWorkingArea();
            _calendar.FocusSelection();
        };
        ResumeLayout(true);
    }

    private void FitWorkingArea()
    {
        if (IsDisposed) return;
        Rectangle working = Screen.FromControl(this).WorkingArea;
        MaximumSize = working.Size;
        MinimumSize = new(Math.Min(MinimumSize.Width, working.Width), 0);
        Location = new(Math.Clamp(Left, working.Left, working.Right - Width),
            Math.Clamp(Top, working.Top, working.Bottom - Height));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(FitWorkingArea);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _toolTip.Dispose();
        base.Dispose(disposing);
    }
}
