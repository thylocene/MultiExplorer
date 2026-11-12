using System.Diagnostics;

namespace MultiExplorer;

internal sealed record BreadcrumbFolder(string Name, string FullPath);
internal sealed record BreadcrumbFolderBatch(BreadcrumbFolder[] Folders);

internal interface IBreadcrumbFolderSource
{
    Task LoadAsync(string path, IProgress<BreadcrumbFolderBatch> progress,
        CancellationToken cancellationToken);
}

internal sealed class BreadcrumbFolderSource : IBreadcrumbFolderSource
{
    // A blocked SMB enumeration cannot be interrupted inside FindNextFile.
    // Bound those workers even when a slow popup is repeatedly closed/reopened.
    private static readonly SemaphoreSlim ScanSlots = new(2);
    private static readonly IComparer<BreadcrumbFolder> FolderComparer =
        Comparer<BreadcrumbFolder>.Create((first, second) =>
            StringComparer.OrdinalIgnoreCase.Compare(first.Name, second.Name));

    public async Task LoadAsync(string path, IProgress<BreadcrumbFolderBatch> progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(progress);
        await ScanSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() => ReadFolders(path, progress, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally { ScanSlots.Release(); }
    }

    private static void ReadFolders(string path, IProgress<BreadcrumbFolderBatch> progress,
        CancellationToken cancellationToken)
    {
        var folders = new List<BreadcrumbFolder>();
        var elapsed = Stopwatch.StartNew();
        void Publish()
        {
            cancellationToken.ThrowIfCancellationRequested();
            BreadcrumbFolder[] snapshot = folders.ToArray();
            Array.Sort(snapshot, FolderComparer);
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(new(snapshot));
            elapsed.Restart();
        }

        try
        {
            foreach (string directory in Directory.EnumerateDirectories(path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = Path.GetFileName(directory);
                if (name.Length == 0) continue;
                folders.Add(new(name, directory));
                // Give the popup its first useful page promptly. Subsequent
                // immutable snapshots are throttled and sorted off the UI thread.
                if (folders.Count == 32 || elapsed.ElapsedMilliseconds >= 200)
                    Publish();
            }
        }
        finally
        {
            // Retain a partial list if a share disconnects during enumeration.
            if (!cancellationToken.IsCancellationRequested) Publish();
        }
    }
}
