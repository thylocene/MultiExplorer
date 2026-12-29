using System.IO.Enumeration;

namespace MultiExplorer;

[Flags]
internal enum FileMetadataTimestamps { None = 0, Modified = 1, Created = 2, Accessed = 4, All = 7 }

/// <summary>Copies enumeration metadata without allocating FileInfo for each entry.</summary>
internal readonly record struct FileSystemMetadata(string FullPath, FileAttributes Attributes,
    long Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc, DateTime LastAccessTimeUtc)
{
    internal string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(FullPath));
    internal bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    internal bool IsReparsePoint => (Attributes & FileAttributes.ReparsePoint) != 0;

    internal static FileSystemMetadata Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FileAttributes attributes = File.GetAttributes(path);
        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(path) : new FileInfo(path);
        return new(info.FullName, info.Attributes, info is FileInfo file ? file.Length : 0,
            info.LastWriteTimeUtc, info.CreationTimeUtc, info.LastAccessTimeUtc);
    }

    internal bool HasLinkTarget()
    {
        if (!IsReparsePoint) return false;
        // Cloud placeholders also have the reparse attribute. Only actual
        // links are excluded from Search, retaining its existing policy.
        FileSystemInfo info = IsDirectory ? new DirectoryInfo(FullPath) : new FileInfo(FullPath);
        return info.LinkTarget is not null;
    }

    internal static FileSystemEnumerable<FileSystemMetadata> Enumerate(string directory,
        EnumerationOptions options, CancellationToken cancellationToken = default,
        FileMetadataTimestamps timestamps = FileMetadataTimestamps.Modified)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return new(directory, (ref FileSystemEntry entry) => new(
            entry.ToFullPath(), entry.Attributes, entry.IsDirectory ? 0 : entry.Length,
            (timestamps & FileMetadataTimestamps.Modified) != 0 ? entry.LastWriteTimeUtc.UtcDateTime : default,
            (timestamps & FileMetadataTimestamps.Created) != 0 ? entry.CreationTimeUtc.UtcDateTime : default,
            (timestamps & FileMetadataTimestamps.Accessed) != 0 ? entry.LastAccessTimeUtc.UtcDateTime : default), options);
    }
}
