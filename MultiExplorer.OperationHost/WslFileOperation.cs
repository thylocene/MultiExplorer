using System.Windows.Forms;

namespace MultiExplorer;

internal static class WslFileOperation
{
    internal static void Copy(FileOperationRequest request, FileOperationState state,
        ShellFileOperation.FileOperationProgressSink sink, CopyPlan? plan = null,
        CopyConflictChoice conflictChoice = CopyConflictChoice.Ask)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(sink);
        if (string.IsNullOrWhiteSpace(request.Destination)
            || !Directory.Exists(request.Destination))
            throw new DirectoryNotFoundException(
                $"The WSL destination does not exist: {request.Destination}");

        ulong completedBytes = 0;
        state.ByteProgressIsEstimated = false;
        ulong totalWork = state.ItemCountIsComplete
            ? AddSaturating(state.TotalBytes, (ulong)state.TotalItems)
            : 0;
        state.TotalWork = totalWork;
        long nextPublishAt = 0;

        void Publish(string item, ulong currentFileBytes = 0, bool force = false)
        {
            state.CurrentItem = item;
            state.BytesCompleted = AddSaturating(completedBytes, currentFileBytes);
            if (totalWork > 0)
                state.WorkCompleted = Math.Min(totalWork,
                    AddSaturating(state.BytesCompleted, (ulong)state.CompletedItems));
            long now = Environment.TickCount64;
            if (!force && now < nextPublishAt)
                return;
            nextPublishAt = now + 150;
            state.UpdatedUtc = DateTime.UtcNow;
            FileOperationStore.WriteState(state);
        }

        void CheckControl()
        {
            if (sink.CheckControlState() < 0)
                throw new OperationCanceledException();
        }

        void CompleteItem(string item, ulong byteCount = 0)
        {
            completedBytes = AddSaturating(completedBytes, byteCount);
            if (state.CompletedItems < int.MaxValue)
                state.CompletedItems++;
            Publish(item, force: true);
        }

        void CopyItem(string source, string target, CopyConflictChoice policy)
        {
            CheckControl();
            FileAttributes attributes = File.GetAttributes(source);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new NotSupportedException(
                    $"Copying a symbolic link or junction to WSL is unsupported: {source}");

            if (policy == CopyConflictChoice.ChoosePerFile && Path.Exists(target))
            {
                string name = Path.GetFileName(target);
                string extension = (attributes & FileAttributes.Directory) == 0 ? Path.GetExtension(name) : string.Empty;
                string stem = name[..(name.Length - extension.Length)];
                string parent = Path.GetDirectoryName(target)!;
                for (long number = 2; ; number++)
                {
                    CheckControl();
                    string available = Path.Combine(parent, $"{stem} ({number}){extension}");
                    if (Path.Exists(available)) continue;
                    target = available;
                    break;
                }
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                if (File.Exists(target))
                    throw new IOException(
                        $"A file already exists where the folder would be copied: {target}");
                string fullSource = Path.GetFullPath(source).TrimEnd('\\');
                string fullTarget = Path.GetFullPath(target).TrimEnd('\\');
                if (fullTarget.StartsWith(fullSource + '\\',
                        StringComparison.OrdinalIgnoreCase)
                    || string.Equals(fullTarget, fullSource,
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException("A folder cannot be copied into itself.");

                Directory.CreateDirectory(target);
                CompleteItem(source);
                foreach (string child in Directory.EnumerateFileSystemEntries(source))
                    CopyItem(child, Path.Combine(target, Path.GetFileName(child)), policy);
                return;
            }

            if (Directory.Exists(target))
                throw new IOException(
                    $"A folder already exists where the file would be copied: {target}");
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target),
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("A file cannot be copied onto itself.");

            bool overwrite = false;
            if (File.Exists(target))
            {
                DialogResult answer = policy switch
                {
                    CopyConflictChoice.Replace => DialogResult.Yes,
                    CopyConflictChoice.Skip => DialogResult.No,
                    // A new collision after choosing a numbered name must never
                    // overwrite the destination. CopyFile2 will fail if it exists.
                    CopyConflictChoice.ChoosePerFile => DialogResult.Yes,
                    _ => MessageBox.Show(
                    $"The destination already contains '{Path.GetFileName(target)}'. "
                    + "Replace it?",
                    "MultiExplorer — WSL copy conflict",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button3, dangerResult: DialogResult.Yes),
                };
                if (answer == DialogResult.Cancel)
                    throw new OperationCanceledException();
                if (answer == DialogResult.No)
                {
                    CompleteItem(source, (ulong)new FileInfo(source).Length);
                    return;
                }
                overwrite = policy != CopyConflictChoice.ChoosePerFile;
            }

            ulong sourceLength = (ulong)new FileInfo(source).Length;
            Publish(source, force: true);
            StreamlessFileCopy.Copy(source, target, overwrite,
                bytes => Publish(source, Math.Min(bytes, sourceLength)),
                () => sink.CheckControlState() < 0);
            CompleteItem(source, sourceLength);
        }

        IEnumerable<CopyCandidate> planned = plan is not null
            ? plan.GetItems(request, conflictChoice)
            : request.GetCopyItems().Select(static item => new CopyCandidate(item.Source, item.Destination));
        CopyCandidate[] sources = planned.ToArray();
        Dictionary<CopyCandidate, string> copyNames = CopyNameAllocator.Allocate(sources,
            () => sink.CheckControlState() < 0);
        foreach (CopyCandidate source in sources)
            CopyItem(source.Source, Path.Combine(source.Destination,
                copyNames.GetValueOrDefault(source) ?? Path.GetFileName(source.Source.TrimEnd('\\'))),
                conflictChoice == CopyConflictChoice.ChoosePerFile && source.ReplaceExisting
                    ? CopyConflictChoice.Replace : conflictChoice);
    }

    private static ulong AddSaturating(ulong left, ulong right) =>
        ulong.MaxValue - left < right ? ulong.MaxValue : left + right;
}
