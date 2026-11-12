namespace MultiExplorer;

internal sealed class SearchDatesPanel : TableLayoutPanel
{
    private readonly (string Field, SearchDateSelector After, SearchDateSelector Before)[] _rows;

    internal SearchDatesPanel()
    {
        Name = "searchDates";
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ColumnCount = 3;
        RowCount = 4;
        ColumnStyles.Add(new(SizeType.AutoSize));
        ColumnStyles.Add(new(SizeType.Percent, 50));
        ColumnStyles.Add(new(SizeType.Percent, 50));
        for (int row = 0; row < 4; row++) RowStyles.Add(new(SizeType.AutoSize));
        _rows = [("Modified", new("searchModifiedAfter", "Modified", false), new("searchModifiedBefore", "Modified", true)),
            ("Created", new("searchCreatedAfter", "Created", false), new("searchCreatedBefore", "Created", true)),
            ("Last Accessed", new("searchAccessedAfter", "Last Accessed", false), new("searchAccessedBefore", "Last Accessed", true))];
        for (int row = 0; row < _rows.Length; row++)
        {
            var (field, after, before) = _rows[row];
            Controls.Add(new Label { Text = field, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 12, 4) }, 0, row);
            Controls.Add(after, 1, row);
            Controls.Add(before, 2, row);
        }
        var note = new Label
        {
            Name = "searchDatesNote", AutoSize = true, Dock = DockStyle.Fill,
            Margin = new Padding(0, 8, 0, 0),
            Text = "Enable the limits you need. Dates include the whole day; choose a time for a finer limit.\r\n"
                + "All enabled limits apply together, using local time. Dates start off when you reopen Search.",
        };
        Controls.Add(note, 0, 3);
        SetColumnSpan(note, 3);
    }

    internal FileSearchDates? GetRestrictions()
    {
        SearchDateRange[] ranges = _rows.Select(row => new SearchDateRange(row.Field,
            row.After.Limit, row.Before.Limit)).ToArray();
        var dates = new FileSearchDates(ranges[0], ranges[1], ranges[2]);
        return dates.IsEnabled ? dates : null;
    }
}
