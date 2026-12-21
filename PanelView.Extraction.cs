namespace MultiExplorer;

public sealed partial class PanelView
{
    internal bool TryRequestArchiveExtraction(string canonicalVerb, IReadOnlyList<string> paths)
    {
        if (!ArchiveExtractionCommand.CanHandle(canonicalVerb, paths)) return false;
        string archive = paths[0];
        // Release the Shell popup and its COM objects before showing our dialog.
        BeginInvoke((MethodInvoker)(async () =>
        {
            try
            {
                if (IsDisposed || Disposing) return;
                var command = new ArchiveExtractionCommand(this, NavigateTo, ArchiveExtractionObserverFactory);
                await command.ExecuteAsync(archive);
            }
            catch (Exception error)
            {
                AppLog.Warn(error, nameof(TryRequestArchiveExtraction), "Could not start ZIP extraction.");
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, error.Message, "Unable to extract the archive", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }));
        return true;
    }
}
