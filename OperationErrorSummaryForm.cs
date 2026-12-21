using System.ComponentModel;

namespace MultiExplorer;

/// <summary>Shows readable error details and access to the complete operation log.</summary>
internal sealed partial class OperationErrorSummaryForm : Form
{
    private const int MaximumDisplayedErrors = 100;
    private readonly Action? _onViewLogClicked;

    internal OperationErrorSummaryForm(OperationErrorAggregator errors, string operationName,
        Action? onViewLogClicked = null)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);
        _onViewLogClicked = onViewLogClicked;
        InitializeComponent();
        lblHeading.Text = $"{operationName}: some items could not be processed";
        lblSummary.Text = $"{errors.SuccessCount:N0} succeeded; {errors.TotalFailures:N0} failed."
            + (errors.ErrorCount > MaximumDisplayedErrors
                ? $" Showing the first {MaximumDisplayedErrors:N0} errors. View the full log for all details." : "");
        dgvErrors.DataSource = new BindingList<ErrorRow>(errors.GetDetailsForUser(MaximumDisplayedErrors)
            .Select(error => new ErrorRow(error.Path, error.Reason)).ToList());
        btnViewLog.Enabled = onViewLogClicked is not null;
        ThemeManager.ApplyTo(this);
        dgvErrors.BackgroundColor = ThemeManager.Window;
        dgvErrors.GridColor = ThemeManager.Border;
        dgvErrors.DefaultCellStyle.BackColor = ThemeManager.Window;
        dgvErrors.DefaultCellStyle.ForeColor = ThemeManager.Text;
        dgvErrors.DefaultCellStyle.SelectionBackColor = ThemeManager.ActiveSelection;
        dgvErrors.DefaultCellStyle.SelectionForeColor = ThemeManager.ActiveSelectionText;
        dgvErrors.ColumnHeadersDefaultCellStyle.BackColor = ThemeManager.Surface;
        dgvErrors.ColumnHeadersDefaultCellStyle.ForeColor = ThemeManager.Text;
        dgvErrors.EnableHeadersVisualStyles = false;
    }

    private void OperationErrorSummaryForm_Shown(object? sender, EventArgs e) =>
        ThemeManager.ApplyNativeWindow(Handle);

    private void btnViewLog_Click(object? sender, EventArgs e)
    {
        try { _onViewLogClicked?.Invoke(); }
        catch (Exception ex) { AppLog.Warn(ex, nameof(OperationErrorSummaryForm), "Could not open the operation log."); }
    }

    private void btnClose_Click(object? sender, EventArgs e) => Close();

    private void dgvErrors_CellToolTipTextNeeded(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0
            || dgvErrors.DataSource is not BindingList<ErrorRow> rows || e.RowIndex >= rows.Count) return;
        ErrorRow row = rows[e.RowIndex];
        e.ToolTipText = dgvErrors.Columns[e.ColumnIndex].DataPropertyName == nameof(ErrorRow.Reason)
            ? row.Reason : row.Path;
    }

    private sealed record ErrorRow(string Path, string Reason);
}
