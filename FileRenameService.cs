namespace MultiExplorer;

internal sealed record RenameEntry(string Path, string Name, bool IsDirectory,
    DateTime Created, FileAttributes Attributes);
internal sealed record FolderRenameConflict(RenameEntry Source, RenameEntry Destination);
internal sealed record RenameNotice(string Source, string Destination, string Message);
internal sealed record RenameResult(string? RenamedPath = null, bool MergeStarted = false);

internal interface IRenameInteraction
{
    bool ConfirmFolderMerge(FolderRenameConflict conflict, CancellationToken cancellationToken);
    void ShowNotice(RenameNotice notice, CancellationToken cancellationToken);
}

internal interface IFileRenameService
{
    Task<RenameResult> RenameAsync(string source, string newName, CancellationToken cancellationToken = default);
}

internal sealed class FileRenameService : IFileRenameService
{
    private readonly IRenameInteraction _interaction;
    private readonly Func<string, string, CancellationToken, Task<bool>> _merge;

    internal FileRenameService(IRenameInteraction interaction,
        Func<string, string, CancellationToken, Task<bool>> merge)
    {
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(merge);
        _interaction = interaction;
        _merge = merge;
    }

    public async Task<RenameResult> RenameAsync(string source, string newName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(newName);
        string destination = source;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(newName) || newName is "." or ".."
                || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                _interaction.ShowNotice(new(source, source, "Enter a valid file or folder name."), cancellationToken);
                return new();
            }
            string parent = Path.GetDirectoryName(source)
                ?? throw new ArgumentException("The renamed item has no parent folder.", nameof(source));
            destination = Path.Combine(parent, newName);
            if (Path.GetFileName(source) == newName) return new(source);

            (RenameEntry Source, RenameEntry? Existing) entries = await Task.Run(() =>
            {
                RenameEntry original = ReadEntry(source);
                // Case-only changes refer to the same Windows item.
                RenameEntry? existing = !string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)
                    && Path.Exists(destination) ? ReadEntry(destination) : null;
                return (original, existing);
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Existing is { } existing)
            {
                if (entries.Source.IsDirectory && existing.IsDirectory)
                {
                    if (((entries.Source.Attributes | existing.Attributes) & FileAttributes.ReparsePoint) != 0)
                    {
                        _interaction.ShowNotice(new(source, destination,
                            "A folder link cannot be merged by renaming. Choose a different name."), cancellationToken);
                        return new();
                    }
                    if (!_interaction.ConfirmFolderMerge(new(entries.Source, existing), cancellationToken)) return new();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await _merge(source, destination, cancellationToken)) return new(MergeStarted: true);
                    _interaction.ShowNotice(new(source, destination,
                        "The folder merge could not be started. The original folder has been kept."), cancellationToken);
                    return new();
                }
                string type = existing.IsDirectory ? "folder" : "file";
                _interaction.ShowNotice(new(source, destination,
                    $"A {type} named '{existing.Name}' already exists in this folder. Choose a different name."), cancellationToken);
                return new();
            }
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entries.Source.IsDirectory) Directory.Move(source, destination);
                else File.Move(source, destination);
                DirectorySnapshotCache.Invalidate(parent);
            }, cancellationToken);
            return new(destination);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Warn(ex, nameof(RenameAsync), $"Could not rename '{Path.GetFileName(source)}'.");
            if (!cancellationToken.IsCancellationRequested)
                _interaction.ShowNotice(new(source, destination, ex.Message), cancellationToken);
            return new();
        }
    }

    private static RenameEntry ReadEntry(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        return new(path, Path.GetFileName(path), (attributes & FileAttributes.Directory) != 0,
            File.GetCreationTime(path), attributes);
    }
}

internal sealed class RenameDialogInteraction(Control owner) : IRenameInteraction
{
    public bool ConfirmFolderMerge(FolderRenameConflict conflict, CancellationToken cancellationToken) =>
        OnOwner(() =>
        {
            using var dialog = new RenameConflictDialog(conflict);
            return Show(dialog, cancellationToken) == DialogResult.Yes;
        });

    public void ShowNotice(RenameNotice notice, CancellationToken cancellationToken) => OnOwner(() =>
    {
        using var dialog = new RenameConflictDialog(notice);
        Show(dialog, cancellationToken);
        return false;
    });

    private DialogResult Show(Form dialog, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = dialog.Handle;
        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            if (!dialog.IsDisposed && dialog.IsHandleCreated)
                dialog.BeginInvoke((MethodInvoker)(() => dialog.Close()));
        });
        Form? form = owner.FindForm();
        dialog.TopMost = form?.TopMost == true;
        return dialog.ShowDialog((IWin32Window?)form ?? owner);
    }

    private T OnOwner<T>(Func<T> action)
    {
        if (owner.IsDisposed || owner.Disposing) return default!;
        return owner.InvokeRequired ? (T)owner.Invoke(action) : action();
    }
}
