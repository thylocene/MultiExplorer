using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;

namespace MultiExplorer;

/// <summary>
/// Shell copy operations write only into privately reserved sibling folders.
/// Existing destinations are touched only after the complete batch is copied.
/// Recovery files live outside those folders so cleanup cannot remove old data.
/// </summary>
internal sealed class ShellCopyStaging : IDisposable
{
    private readonly List<string> _roots = [];
    private readonly List<StagedItem> _items = [];
    private readonly List<CopyCandidate> _copies = [];
    private readonly Dictionary<CopyCandidate, string> _names = [];
    private readonly List<string> _warnings = [];

    internal IReadOnlyList<CopyCandidate> Copies => _copies;
    internal IReadOnlyDictionary<CopyCandidate, string> Names => _names;
    internal string? Warning => _warnings.Count == 0 ? null : string.Join(" ", _warnings);

    private ShellCopyStaging() { }

    internal static ShellCopyStaging Create(IReadOnlyList<CopyCandidate> items,
        IReadOnlyDictionary<CopyCandidate, string> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(names);
        var staging = new ShellCopyStaging();
        try
        {
            var directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (CopyCandidate item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string parent = Path.GetFullPath(item.Destination);
                RejectLink(parent);
                string name = names[item];
                if (string.IsNullOrEmpty(name) || name is "." or ".." || Path.GetFileName(name) != name)
                    throw new ArgumentException("A copy destination must be a single file or folder name.", nameof(names));
                if (!directories.TryGetValue(parent, out string? root))
                {
                    root = ReserveDirectory(parent);
                    staging._roots.Add(root);
                    directories.Add(parent, root);
                    File.SetAttributes(root, File.GetAttributes(root) | FileAttributes.Hidden);
                }
                string stagedName = Guid.NewGuid().ToString("N");
                var copy = new CopyCandidate(item.Source, root)
                {
                    Bytes = item.Bytes, ItemCount = item.ItemCount, IsDirectory = item.IsDirectory,
                    UseShellCopy = true,
                };
                staging._copies.Add(copy);
                staging._names.Add(copy, stagedName);
                staging._items.Add(new(Path.Combine(root, stagedName), Path.Combine(parent, name),
                    item.ReplaceExisting, AllowMerge: !item.KeepBoth));
            }
            return staging;
        }
        catch
        {
            staging.Dispose();
            throw;
        }
    }

    internal void Commit(ShellFileOperation.OperationControlProbe control, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(control);
        foreach (StagedItem item in _items)
            CommitItem(item.Source, item.Target, item.Replace, item.AllowMerge, control, cancellationToken);
    }

    private void CommitItem(string staged, string target, bool replace, bool allowMerge,
        ShellFileOperation.OperationControlProbe control, CancellationToken cancellationToken)
    {
        CheckControl(control, cancellationToken);
        FileAttributes sourceAttributes = File.GetAttributes(staged);
        if ((sourceAttributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"A staged item became a link; the destination was kept: '{target}'.");
        RejectLink(Path.GetDirectoryName(target)!);
        FileAttributes? destinationAttributes = AttributesIfPresent(target);
        if ((destinationAttributes.GetValueOrDefault() & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"The destination became a link and was kept: '{target}'.");
        bool directory = (sourceAttributes & FileAttributes.Directory) != 0;
        if (destinationAttributes is { } existing
            && directory != ((existing & FileAttributes.Directory) != 0))
            throw new IOException($"A file and folder cannot be safely replaced with each other. The destination was kept: '{target}'.");
        if (directory)
        {
            if (destinationAttributes is null)
            {
                Directory.Move(staged, target);
                return;
            }
            if (!allowMerge)
                throw new IOException($"A destination appeared after review and was kept: '{target}'.");
            // Retain the existing directory, its metadata and unrelated files.
            foreach (string child in Directory.GetFileSystemEntries(staged))
                CommitItem(child, Path.Combine(target, Path.GetFileName(child)), replace, true, control, cancellationToken);
            return;
        }
        if (destinationAttributes is null)
        {
            File.Move(staged, target, overwrite: false);
            return;
        }
        if (!replace)
            throw new IOException($"A destination appeared after review and was kept: '{target}'.");

        NativeFileCopy.MatchReplacementCompression(target, staged);
        CheckControl(control, cancellationToken);
        string recovery = Path.Combine(Path.GetDirectoryName(target)!, $".multiexplorer-copy-{Guid.NewGuid():N}.recovery");
        if ((destinationAttributes.Value & FileAttributes.ReadOnly) != 0)
            ReplaceReadOnly(staged, target, recovery);
        else
            NativeFileCopy.CommitReplacement(staged, target, recovery);
        if (Path.Exists(recovery))
            _warnings.Add($"The previous destination was retained at '{recovery}'.");
    }

    private void ReplaceReadOnly(string staged, string target, string recovery)
    {
        // Do not clear the old ReadOnly bit: it may also belong to surviving
        // hard links. Move the complete old file aside and restore it on error.
        var security = new FileSecurity();
        security.SetSecurityDescriptorBinaryForm(new FileInfo(target)
            .GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
        new FileInfo(staged).SetAccessControl(security);
        File.Move(target, recovery, overwrite: false);
        try { File.Move(staged, target, overwrite: false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Move(recovery, target, overwrite: false); }
            catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"The previous destination was retained at '{recovery}'.",
                    new AggregateException(error, restoreError));
            }
            throw;
        }
        try
        {
            string root = Path.GetPathRoot(recovery)!;
            if (!root.StartsWith(@"\\", StringComparison.Ordinal) && NativePermanentDelete.SupportsReadOnlyFiles(root))
                NativePermanentDelete.DeleteReadOnlyFile(recovery);
            else File.Delete(recovery);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _warnings.Add($"The previous destination was retained at '{recovery}': {error.Message}");
        }
    }

    private static void CheckControl(ShellFileOperation.OperationControlProbe control, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (control.IsCancellationRequested(force: true)) throw new OperationCanceledException();
        while (control.IsPauseRequested(force: true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (control.IsCancellationRequested(force: true)) throw new OperationCanceledException();
            // Commit runs on the dedicated background STA; native Shell callbacks
            // use the same synchronous pause policy.
            Thread.Sleep(ShellFileOperation.OperationControlProbe.CheckIntervalMilliseconds);
        }
    }

    private static string ReserveDirectory(string parent)
    {
        while (true)
        {
            string path = Path.Combine(parent, $".multiexplorer-shell-{Guid.NewGuid():N}");
            if (CreateDirectoryW(path, 0)) return path;
            int error = Marshal.GetLastWin32Error();
            if (error == 183) continue;
            throw new IOException($"Could not prepare a safe copy in '{parent}': {new Win32Exception(error).Message}",
                unchecked((int)(0x80070000u | (uint)error)));
        }
    }

    private static FileAttributes? AttributesIfPresent(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"A redirected copy destination was kept: '{path}'.");
    }

    public void Dispose()
    {
        foreach (string root in _roots)
        {
            try
            {
                string full = Path.GetFullPath(root);
                if (!Path.GetFileName(full).StartsWith(".multiexplorer-shell-", StringComparison.Ordinal)
                    || !string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Refusing to clean up an unexpected staging location.");
                if (Directory.Exists(full)) DeleteStagedDirectory(full, full);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _warnings.Add($"Temporary copy data was retained at '{root}': {error.Message}");
                System.Diagnostics.Trace.TraceWarning(_warnings[^1]);
            }
        }
        _roots.Clear();
    }

    private static void DeleteStagedDirectory(string path, string root)
    {
        string full = Path.GetFullPath(path);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Refusing to clean up outside the staging directory.");
        FileAttributes attributes = File.GetAttributes(full);
        if ((attributes & FileAttributes.ReparsePoint) == 0)
        {
            foreach (string child in Directory.GetFileSystemEntries(full))
            {
                FileAttributes childAttributes = File.GetAttributes(child);
                if ((childAttributes & FileAttributes.Directory) != 0)
                    DeleteStagedDirectory(child, root);
                else
                {
                    if ((childAttributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
                        File.SetAttributes(child, childAttributes & ~FileAttributes.ReadOnly);
                    File.Delete(child);
                }
            }
        }
        if ((attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
            File.SetAttributes(full, attributes & ~FileAttributes.ReadOnly);
        Directory.Delete(full, recursive: false);
    }

    private sealed record StagedItem(string Source, string Target, bool Replace, bool AllowMerge);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, nint security);
}
