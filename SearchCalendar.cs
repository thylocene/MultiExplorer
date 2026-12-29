using System.Globalization;

namespace MultiExplorer;

// Managed controls keep every calendar label readable in both application themes.
internal sealed class SearchCalendar : TableLayoutPanel
{
    private readonly ComboBox _month;
    private readonly NumericUpDown _year;
    private readonly RoundedButton _previous;
    private readonly RoundedButton _next;
    private readonly RoundedButton[] _days = new RoundedButton[42];
    private bool _updating;
    internal DateTime SelectionStart { get; private set; } = DateTime.Today;
    internal event EventHandler? DateChanged;

    internal SearchCalendar()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ColumnCount = 7;
        RowCount = 8;
        Dock = DockStyle.Fill;
        for (int column = 0; column < 7; column++) ColumnStyles.Add(new(SizeType.Percent, 100f / 7));
        for (int row = 0; row < 8; row++) RowStyles.Add(new(SizeType.AutoSize));
        var header = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        _previous = Button("searchCalendarPrevious", "‹");
        _previous.AccessibleName = "Previous month";
        _next = Button("searchCalendarNext", "›");
        _next.AccessibleName = "Next month";
        _month = new ComboBox { Name = "searchCalendarMonth", Width = 112,
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Month" };
        _month.Items.AddRange(CultureInfo.CurrentCulture.DateTimeFormat.MonthNames.Take(12).Cast<object>().ToArray());
        _year = new NumericUpDown { Name = "searchCalendarYear", Width = 76,
            Minimum = 1753, Maximum = 9998, Value = DateTime.Today.Year, AccessibleName = "Year" };
        _previous.Click += (_, _) => MoveMonth(-1);
        _next.Click += (_, _) => MoveMonth(1);
        _month.SelectedIndexChanged += (_, _) => SelectMonth();
        _year.ValueChanged += (_, _) => SelectMonth();
        header.Controls.AddRange([_previous, _month, _year, _next]);
        Controls.Add(header, 0, 0);
        SetColumnSpan(header, 7);
        DateTimeFormatInfo format = CultureInfo.CurrentCulture.DateTimeFormat;
        for (int column = 0; column < 7; column++)
        {
            int dayOfWeek = ((int)format.FirstDayOfWeek + column) % 7;
            Controls.Add(new Label { Text = format.AbbreviatedDayNames[dayOfWeek], AutoSize = true,
                TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, Margin = new Padding(1, 5, 1, 5) }, column, 1);
        }
        for (int index = 0; index < _days.Length; index++)
        {
            RoundedButton day = _days[index] = Button($"searchCalendarDay{index}", "31");
            day.Dock = DockStyle.Fill;
            day.Click += (_, _) => { if (day.Tag is DateTime date) { SetDate(date); FocusSelection(); } };
            day.KeyDown += (_, e) =>
            {
                if (e.KeyData == (Keys.Control | Keys.Home))
                {
                    SetDate(DateTime.Today);
                    FocusSelection();
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                }
                if (e.Modifiers != Keys.None) return;
                DateTime target = e.KeyCode switch
                {
                    Keys.Left => SelectionStart.AddDays(-1), Keys.Right => SelectionStart.AddDays(1),
                    Keys.Up => SelectionStart.AddDays(-7), Keys.Down => SelectionStart.AddDays(7),
                    Keys.Home => new(SelectionStart.Year, SelectionStart.Month, 1),
                    Keys.End => new(SelectionStart.Year, SelectionStart.Month, DateTime.DaysInMonth(SelectionStart.Year, SelectionStart.Month)),
                    Keys.PageUp => SelectionStart.AddMonths(-1), Keys.PageDown => SelectionStart.AddMonths(1),
                    _ => SelectionStart,
                };
                if (target == SelectionStart) return;
                if (target.Year is >= 1753 and <= 9998) SetDate(target);
                FocusSelection();
                e.Handled = e.SuppressKeyPress = true;
            };
            // Arrow keys select a date rather than move focus to another control.
            day.PreviewKeyDown += (_, e) =>
            {
                if (e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
                    e.IsInputKey = true;
            };
            Controls.Add(day, index % 7, index / 7 + 2);
        }
        SetDate(SelectionStart);
    }

    internal void SetDate(DateTime date)
    {
        if (date.Year is < 1753 or > 9998) throw new ArgumentOutOfRangeException(nameof(date));
        SelectionStart = date.Date;
        _updating = true;
        try { _month.SelectedIndex = date.Month - 1; _year.Value = date.Year; }
        finally { _updating = false; }
        RefreshDays();
        DateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectMonth()
    {
        if (_updating || _month.SelectedIndex < 0) return;
        int year = (int)_year.Value;
        int month = _month.SelectedIndex + 1;
        SetDate(new(year, month, Math.Min(SelectionStart.Day, DateTime.DaysInMonth(year, month))));
    }

    private void MoveMonth(int offset)
    {
        DateTime date = SelectionStart.AddMonths(offset);
        if (date.Year is >= 1753 and <= 9998) SetDate(date);
    }

    internal void FocusSelection() => _days.First(day => day.TabStop).Focus();

    internal void RefreshDays()
    {
        DateTime first = new(SelectionStart.Year, SelectionStart.Month, 1);
        int offset = ((int)first.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        DateTime start = first.AddDays(-offset);
        for (int index = 0; index < _days.Length; index++)
        {
            DateTime date = start.AddDays(index);
            RoundedButton day = _days[index];
            day.Tag = date;
            day.Text = date.Day.ToString(CultureInfo.CurrentCulture);
            day.AccessibleName = date.ToString("D", CultureInfo.CurrentCulture);
            bool selected = date == SelectionStart;
            day.TabStop = selected;
            day.Enabled = date.Year is >= 1753 and <= 9998;
            day.BackColor = selected ? ThemeManager.ActiveSelection : ThemeManager.Surface;
            day.ForeColor = selected ? ThemeManager.ActiveSelectionText
                : date.Month == SelectionStart.Month ? ThemeManager.Text : ThemeManager.MutedText;
        }
        _previous.Enabled = SelectionStart.Year != 1753 || SelectionStart.Month != 1;
        _next.Enabled = SelectionStart.Year != 9998 || SelectionStart.Month != 12;
        _year.BackColor = ThemeManager.Window;
    }

    private static RoundedButton Button(string name, string text) => new()
    {
        Name = name, Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(32, 26), Margin = new Padding(1), Padding = new Padding(3, 1, 3, 1),
    };
}
