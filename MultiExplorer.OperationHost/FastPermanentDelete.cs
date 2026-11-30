namespace MultiExplorer;

/// <summary>
/// Large permanent deletes do not need the Shell's per-item property processing.
/// Plan ordinary local items first, then remove children before their parents.
/// Never recursively remove a planned directory: new/unplanned children must survive.
/// Recycle Bin operations and special items retain the Shell's normal behavior.
/// </summary>
internal sealed class FastPermanentDelete
{
    internal const int MinimumItemCount = 256;
    private const FileAttributes ShellAttributes = FileAttributes.ReparsePoint
        | FileAttributes.Offline | FileAttributes.Encrypted | FileAttributes.Device
        | FileAttributes.ReadOnly | FileAttributes.System;
    private const FileAttributes RedirectedLocationAttributes = FileAttributes.ReparsePoint
        | FileAttributes.Offline | FileAttributes.Device;
    private readonly List<DeleteItem> _items;

    private FastPermanentDelete(List<DeleteItem> items) => _items = items;

    internal static async Task<FastPermanentDelete?> TryCreateAsync(
        FileOperationRequest request, FileOperationState state,
        CancellationToken cancellationToken = default,
        Action<FileOperationState>? publishState = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        if (request.Kind != FileOperationKind.DeletePermanently || request.Sources.Length == 0)
            return null;

        var progress = new DeleteProgress(state, publishState ?? FileOperationStore.WriteState);
        return await Task.Run(() =>
        {
            try
            {
                var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var checkedParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var readOnlyVolumeSupport = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (string source in request.Sources)
                {
                    progress.CheckCancellation(cancellationToken);
                    if (!NativeFileCopy.IsLocalFixedPath(source)) return null;
                    string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
                    if (Path.GetDirectoryName(path) is null || !sources.Add(path)) return null;
                    // A junction/cloud location in an ancestor also needs the Shell.
                    for (string? parent = path; parent is not null; parent = Path.GetDirectoryName(parent))
                    {
                        if (!checkedParents.Add(parent)) break;
                        if ((File.GetAttributes(parent) & RedirectedLocationAttributes) != 0) return null;
                    }
                }
                foreach (string source in sources)
                    for (string? parent = Path.GetDirectoryName(source); parent is not null;
                         parent = Path.GetDirectoryName(parent))
                        if (sources.Contains(parent)) return null;

                state.Phase = FileOperationPhase.Scanning;
                state.ScannedFiles = state.ScannedFolders = 0;
                progress.Publish(force: true);
                var items = new List<DeleteItem>();
                var pending = new Stack<DeleteItem>(sources.Select(path => new DeleteItem(path, false)));
                while (pending.TryPop(out DeleteItem item))
                {
                    progress.CheckCancellation(cancellationToken);
                    state.CurrentItem = item.Path;
                    if (item.IsDirectory)
                    {
                        items.Add(item);
                        continue;
                    }
                    FileAttributes attributes = File.GetAttributes(item.Path);
                    FileAttributes protectedAttributes = attributes & ShellAttributes;
                    if (protectedAttributes != 0)
                    {
                        if (protectedAttributes != FileAttributes.ReadOnly
                            || (attributes & FileAttributes.Directory) != 0) return null;
                        string root = Path.GetPathRoot(item.Path)!;
                        if (!readOnlyVolumeSupport.TryGetValue(root, out bool supported))
                        {
                            supported = NativePermanentDelete.SupportsReadOnlyFiles(root);
                            readOnlyVolumeSupport.Add(root, supported);
                        }
                        if (!supported) return null;
                        item = item with { WasReadOnly = true };
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        state.ScannedFolders++;
                        pending.Push(new(item.Path, true));
                        foreach (string child in Directory.EnumerateFileSystemEntries(item.Path))
                        {
                            progress.CheckCancellation(cancellationToken);
                            pending.Push(new(child, false));
                        }
                    }
                    else
                    {
                        state.ScannedFiles++;
                        items.Add(item);
                    }
                    progress.Publish();
                }
                return items.Count >= MinimumItemCount ? new FastPermanentDelete(items) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                // No mutations have occurred. The Shell can resolve permissions,
                // protected items, special locations and errors with its normal UI.
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task DeleteAsync(FileOperationState state,
        CancellationToken cancellationToken = default,
        Action<FileOperationState>? publishState = null,
        int workerCount = 1)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentOutOfRangeException.ThrowIfLessThan(workerCount, 1);
        if (state.Kind != FileOperationKind.DeletePermanently)
            throw new ArgumentException("Only permanent deletion can use this plan.", nameof(state));
        var progress = new DeleteProgress(state, publishState ?? FileOperationStore.WriteState);
        await Task.Run(async () =>
        {
            progress.CheckCancellation(cancellationToken);
            state.Phase = FileOperationPhase.Transferring;
            state.Status = FileOperationStatus.Running;
            state.UsedFastDelete = true;
            state.TotalItems = _items.Count;
            state.ItemCountIsComplete = true;
            state.TotalWork = (ulong)_items.Count;
            state.CompletedItems = state.ProcessedItems = 0;
            state.WorkCompleted = state.TotalBytes = state.BytesCompleted = 0;
            progress.Publish(force: true);

            async Task DeleteOneAsync(DeleteItem item, CancellationToken token)
            {
                await progress.CheckControlAsync(token).ConfigureAwait(false);
                progress.SetCurrent(item.Path);
                // Recheck attributes because the item may have changed since the
                // scan. Do not clear protection flags or retry a partial delete
                // through a recursive Shell operation.
                FileAttributes attributes;
                try
                {
                    // A planned child can still look ordinary after its parent
                    // has been replaced by a junction. Check the path to it too.
                    for (string? parent = Path.GetDirectoryName(item.Path); parent is not null;
                         parent = Path.GetDirectoryName(parent))
                        if ((File.GetAttributes(parent) & RedirectedLocationAttributes) != 0)
                            throw new IOException($"The folder changed after it was checked: '{parent}'. Please retry the deletion.");
                    attributes = File.GetAttributes(item.Path);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    progress.CompleteItem();
                    return;
                }
                FileAttributes shellAttributes = item.WasReadOnly
                    ? ShellAttributes & ~FileAttributes.ReadOnly : ShellAttributes;
                if ((attributes & shellAttributes) != 0
                    || ((attributes & FileAttributes.Directory) != 0) != item.IsDirectory)
                    throw new IOException($"The item changed after it was checked: '{item.Path}'. Please retry the deletion.");
                if (item.IsDirectory) Directory.Delete(item.Path, recursive: false);
                else if ((attributes & FileAttributes.ReadOnly) != 0)
                    NativePermanentDelete.DeleteReadOnlyFile(item.Path);
                else File.Delete(item.Path);
                progress.CompleteItem();
            }

            if (workerCount == 1)
            {
                foreach (DeleteItem item in _items)
                    await DeleteOneAsync(item, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                DeleteItem[] files = _items.Where(static item => !item.IsDirectory).ToArray();
                DeleteItem[] directories = _items.Where(static item => item.IsDirectory).ToArray();
                using var workersCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                int next = -1;
                async Task ProcessFilesAsync()
                {
                    while (true)
                    {
                        int index = Interlocked.Increment(ref next);
                        if (index >= files.Length) return;
                        workersCancellation.Token.ThrowIfCancellationRequested();
                        await DeleteOneAsync(files[index], workersCancellation.Token).ConfigureAwait(false);
                    }
                }
                Task[] workers = Enumerable.Range(0, Math.Min(workerCount, Math.Max(1, files.Length)))
                    .Select(_ => Task.Run(ProcessFilesAsync, workersCancellation.Token)).ToArray();
                try
                {
                    await Task.WhenAll(workers).ConfigureAwait(false);
                }
                catch
                {
                    workersCancellation.Cancel();
                    throw;
                }
                foreach (DeleteItem directory in directories)
                    await DeleteOneAsync(directory, cancellationToken).ConfigureAwait(false);
            }
            state.Status = FileOperationStatus.Completed;
            progress.Publish(force: true);
        }, cancellationToken).ConfigureAwait(false);
    }

    private readonly record struct DeleteItem(string Path, bool IsDirectory, bool WasReadOnly = false);

    private sealed class DeleteProgress(FileOperationState state, Action<FileOperationState> publish)
    {
        private readonly ShellFileOperation.OperationControlProbe _control = new(state.Id);
        private readonly object _gate = new();
        private long _nextPublishAt;

        internal void CheckCancellation(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_control.IsCancellationRequested()) throw new OperationCanceledException();
        }

        internal async Task CheckControlAsync(CancellationToken cancellationToken)
        {
            CheckCancellation(cancellationToken);
            while (_control.IsPauseRequested())
            {
                lock (_gate)
                {
                    if (state.Status != FileOperationStatus.Paused)
                    {
                        state.Status = FileOperationStatus.Paused;
                        Publish(force: true);
                    }
                }
                await Task.Delay(ShellFileOperation.OperationControlProbe.CheckIntervalMilliseconds,
                    cancellationToken).ConfigureAwait(false);
                CheckCancellation(cancellationToken);
            }
            lock (_gate)
            {
                if (state.Status == FileOperationStatus.Paused)
                {
                    state.Status = FileOperationStatus.Running;
                    Publish(force: true);
                }
            }
        }

        internal void SetCurrent(string path)
        {
            lock (_gate) state.CurrentItem = path;
        }

        internal void CompleteItem()
        {
            lock (_gate)
            {
                state.ProcessedItems = ++state.CompletedItems;
                state.WorkCompleted = (ulong)state.CompletedItems;
                Publish();
            }
        }

        internal void Publish(bool force = false)
        {
            lock (_gate)
            {
                long now = Environment.TickCount64;
                if (!force && now < _nextPublishAt) return;
                _nextPublishAt = now + 150;
                state.UpdatedUtc = DateTime.UtcNow;
                publish(state);
            }
        }
    }
}
