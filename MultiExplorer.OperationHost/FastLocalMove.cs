using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>
/// Opt-in renames of ordinary local items on the same drive. Validate the whole
/// selection before moving anything; conflicts and special paths stay with the
/// Shell. Never retry through the Shell after starting a partially completed move.
/// </summary>
internal sealed class FastLocalMove
{
    private const FileAttributes ShellAttributes = FileAttributes.ReparsePoint
        | FileAttributes.Offline | FileAttributes.Device | FileAttributes.Encrypted
        | FileAttributes.ReadOnly | FileAttributes.System;
    private const FileAttributes RedirectedAttributes = FileAttributes.ReparsePoint
        | FileAttributes.Offline | FileAttributes.Device | FileAttributes.Encrypted;
    private readonly MoveItem[] _items;
    private readonly string _destination;
    private FileOperationRequest? _mergeRequest;

    private FastLocalMove(MoveItem[] items, string destination) =>
        (_items, _destination) = (items, destination);

    internal static async Task<FastLocalMove?> TryCreateAsync(
        FileOperationRequest request, FileOperationState state,
        CancellationToken cancellationToken = default,
        Action<FileOperationState>? publishState = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        if (!request.UseFastLocalMove || request.Kind != FileOperationKind.Move
            || request.Sources.Length == 0 || string.IsNullOrWhiteSpace(request.Destination))
            return null;

        return await Task.Run(() =>
        {
            var progress = new MoveProgress(state, publishState ?? FileOperationStore.WriteState);
            try
            {
                progress.CheckCancellation(cancellationToken);
                if (!NativeFileCopy.IsLocalFixedPath(request.Destination)) return null;
                string destination = Normalize(request.Destination);
                if (!Directory.Exists(destination)
                    || (File.GetAttributes(destination) & ShellAttributes) != 0) return null;
                var checkedParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!HasOrdinaryAncestors(destination, checkedParents)) return null;
                string? root = Path.GetPathRoot(destination);
                var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var items = new List<MoveItem>(request.Sources.Length);
                state.Phase = FileOperationPhase.Preparing;
                progress.Publish(force: true);
                foreach (string sourcePath in request.Sources)
                {
                    progress.CheckCancellation(cancellationToken);
                    if (!NativeFileCopy.IsLocalFixedPath(sourcePath)) return null;
                    string source = Normalize(sourcePath);
                    if (Path.GetDirectoryName(source) is null || !sources.Add(source)
                        || !string.Equals(Path.GetPathRoot(source), root, StringComparison.OrdinalIgnoreCase)
                        || destination.Equals(source, StringComparison.OrdinalIgnoreCase)
                        || destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        return null;
                    FileAttributes attributes = File.GetAttributes(source);
                    if ((attributes & ShellAttributes) != 0
                        || !HasOrdinaryAncestors(source, checkedParents)) return null;
                    string target = Path.Combine(destination, Path.GetFileName(source));
                    if (!targets.Add(target) || Path.Exists(target)) return null;
                    items.Add(new(source, target, (attributes & FileAttributes.Directory) != 0));
                    state.CurrentItem = source;
                    progress.Publish();
                }
                foreach (MoveItem item in items)
                    for (string? parent = Path.GetDirectoryName(item.Source); parent is not null;
                         parent = Path.GetDirectoryName(parent))
                        if (sources.Contains(parent)) return null;
                FolderMerge.ValidateRequest(request);
                return new FastLocalMove(items.ToArray(), destination) { _mergeRequest = request };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                // Planning is read-only. Preserve Shell merge, elevation and
                // special-location behavior when this engine cannot handle it.
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task MoveAsync(FileOperationState state,
        CancellationToken cancellationToken = default,
        Action<FileOperationState>? publishState = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Kind != FileOperationKind.Move)
            throw new ArgumentException("Only moves can use this plan.", nameof(state));
        await Task.Run(async () =>
        {
            var progress = new MoveProgress(state, publishState ?? FileOperationStore.WriteState);
            progress.CheckCancellation(cancellationToken);
            state.Status = FileOperationStatus.Running;
            state.Phase = FileOperationPhase.Transferring;
            state.UsedFastMove = true;
            state.TotalItems = _items.Length;
            // A selected directory is one atomic rename, regardless of its
            // descendants. Do not imply that its contained files were counted.
            state.ItemCountIsComplete = false;
            state.CompletedItems = state.ProcessedItems = 0;
            state.TotalWork = (ulong)_items.Length;
            state.WorkCompleted = state.TotalBytes = state.BytesCompleted = 0;
            progress.Publish(force: true);
            foreach (MoveItem item in _items)
            {
                await progress.CheckControlAsync(cancellationToken).ConfigureAwait(false);
                state.CurrentItem = item.Source;
                progress.Publish();
                // Recheck paths after planning and after pause/resume. Never
                // follow a newly inserted junction or change protection flags.
                if (!HasOrdinaryAncestors(item.Source) || !HasOrdinaryAncestors(_destination))
                    throw new IOException("A move location changed after it was checked. Please retry the move.");
                FileAttributes attributes = File.GetAttributes(item.Source);
                if ((attributes & ShellAttributes) != 0
                    || ((attributes & FileAttributes.Directory) != 0) != item.IsDirectory
                    || (File.GetAttributes(_destination) & ShellAttributes) != 0)
                    throw new IOException($"A move item changed after it was checked: '{item.Source}'. Please retry the move.");
                // No REPLACE_EXISTING and no COPY_ALLOWED: a new conflict or
                // different volume fails without overwriting or copying data.
                if (!MoveFileExW(item.Source, item.Target, 0))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new IOException(
                        $"Could not move '{item.Source}' to '{item.Target}'. {new Win32Exception(error).Message}",
                        unchecked((int)(0x80070000u | (uint)error)));
                }
                state.ProcessedItems = ++state.CompletedItems;
                state.WorkCompleted = (ulong)state.CompletedItems;
                progress.Publish();
            }
            if (_mergeRequest is { } request) FolderMerge.Finish(request, state);
            state.Status = FileOperationStatus.Completed;
            progress.Publish(force: true);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool HasOrdinaryAncestors(string path, HashSet<string>? checkedParents = null)
    {
        for (string? parent = path; parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if (checkedParents is not null && !checkedParents.Add(parent)) break;
            if ((File.GetAttributes(parent) & RedirectedAttributes) != 0) return false;
        }
        return true;
    }

    private readonly record struct MoveItem(string Source, string Target, bool IsDirectory);

    private sealed class MoveProgress(FileOperationState state, Action<FileOperationState> publish)
    {
        private readonly ShellFileOperation.OperationControlProbe _control = new(state.Id);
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
                if (state.Status != FileOperationStatus.Paused)
                {
                    state.Status = FileOperationStatus.Paused;
                    Publish(force: true);
                }
                await Task.Delay(ShellFileOperation.OperationControlProbe.CheckIntervalMilliseconds,
                    cancellationToken).ConfigureAwait(false);
                CheckCancellation(cancellationToken);
            }
            if (state.Status == FileOperationStatus.Paused)
            {
                state.Status = FileOperationStatus.Running;
                Publish(force: true);
            }
        }
        internal void Publish(bool force = false)
        {
            long now = Environment.TickCount64;
            if (!force && now < _nextPublishAt) return;
            _nextPublishAt = now + 150;
            state.UpdatedUtc = DateTime.UtcNow;
            publish(state);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string existingName, string newName, uint flags);
}
