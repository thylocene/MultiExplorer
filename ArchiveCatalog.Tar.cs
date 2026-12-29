using System.Formats.Tar;
using System.IO.Compression;
using SharpCompress.Common;
using SharpCompress.Providers.Default;

namespace MultiExplorer;

internal sealed partial class ArchiveCatalog
{
    internal static ArchiveCompressionMethod? GetTarCompression(string path)
    {
        string name = path.ToLowerInvariant();
        if (name.EndsWith(".tar")) return ArchiveCompressionMethod.None;
        if (name.EndsWith(".tar.gz") || name.EndsWith(".tgz")) return ArchiveCompressionMethod.Gzip;
        if (name.EndsWith(".tar.bz2") || name.EndsWith(".tbz2") || name.EndsWith(".tbz")) return ArchiveCompressionMethod.BZip2;
        if (name.EndsWith(".tar.xz") || name.EndsWith(".txz")) return ArchiveCompressionMethod.XZ;
        if (name.EndsWith(".tar.zst") || name.EndsWith(".tar.zstd") || name.EndsWith(".tzst") || name.EndsWith(".tzstd"))
            return ArchiveCompressionMethod.Zstandard;
        return null;
    }

    internal static string GetFormatName(string path) => GetTarCompression(path) switch
    {
        ArchiveCompressionMethod.None => "TAR",
        ArchiveCompressionMethod.Gzip => "TAR / Gzip",
        ArchiveCompressionMethod.BZip2 => "TAR / BZip2",
        ArchiveCompressionMethod.XZ => "TAR / xZ",
        ArchiveCompressionMethod.Zstandard => "TAR / Zstandard",
        _ => System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
    };

    private static Stream OpenTarReadStream(Stream source, string path, CancellationToken cancellationToken,
        Action<int>? progress = null) => GetTarCompression(path) switch
    {
        ArchiveCompressionMethod.None => source,
        ArchiveCompressionMethod.Gzip => new GZipStream(source, CompressionMode.Decompress, leaveOpen: true),
        ArchiveCompressionMethod.BZip2 when File.Exists(NativeTarReadStream.ExecutablePath) =>
            new NativeTarReadStream(path, "bzip2", progress, cancellationToken),
        ArchiveCompressionMethod.BZip2 => new BZip2CompressionProvider().CreateDecompressStream(source),
        ArchiveCompressionMethod.XZ when File.Exists(NativeTarReadStream.ExecutablePath) =>
            new NativeTarReadStream(path, "xz", progress, cancellationToken),
        ArchiveCompressionMethod.XZ => new XzCompressionProvider().CreateDecompressStream(source),
        ArchiveCompressionMethod.Zstandard => new ZStandardCompressionProvider().CreateDecompressStream(source),
        _ => throw new NotSupportedException("This file is not a supported TAR archive."),
    };

    private static async Task<ArchiveCatalog> LoadTarAsync(FileInfo info, FileStream stream,
        ArchiveLoadingReporter progress, CancellationToken cancellationToken)
    {
        // Use .NET's TAR reader for GNU, PAX, USTAR and V7 headers. SharpCompress
        // 0.50.5 can interpret GNU access/change times as a filename prefix.
        // Decode on demand rather than expanding a second copy to memory/disk.
        // Keep the original compressed length for the changed-archive check.
        long length = stream.Length;
        await using Stream tar = OpenTarReadStream(stream, info.FullName, cancellationToken, progress.PercentageRead);
        await using var reader = new TarReader(tar, leaveOpen: true);
        var items = new Dictionary<string, ArchiveItem>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        while (await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false) is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int entryIndex = index++;
            string? path = GetTarEntryPath(entry);
            if (path is null) continue;
            bool directory = entry.EntryType == TarEntryType.Directory;
            AddItem(items, path, directory, directory ? 0 : entry.Length,
                entry.ModificationTime, entryIndex);
            progress.EntryRead(index, path);
            await DrainTarEntryAsync(tar, entry, cancellationToken).ConfigureAwait(false);
            if (tar is not NativeTarReadStream && length > 0)
                progress.PercentageRead((int)(stream.Position * 100.0 / length));
        }
        // TAR ends before the compression trailer. Drain it to validate filter
        // checksums during indexing, including when the TAR contains no files.
        if (GetTarCompression(info.FullName) != ArchiveCompressionMethod.None)
            await tar.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
        var catalog = new ArchiveCatalog(info.FullName, length, info.LastWriteTimeUtc, items, ArchiveType.Tar, false);
        progress.Complete();
        return catalog;
    }

    private static string? GetTarEntryPath(TarEntry entry)
    {
        if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) return null;
        if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
            throw new InvalidDataException($"Archive links are not supported: {entry.Name}");
        if (entry.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            throw new NotSupportedException($"This TAR entry is not a regular file or folder (type {(int)entry.EntryType}): {entry.Name}");
        // Linux tar commonly writes ./ as its root and ./folder/file as paths.
        // Remove only leading current-directory segments; traversal, absolute
        // paths and Windows name collisions still go through the common checks.
        string name = entry.Name.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
        if (entry.EntryType == TarEntryType.Directory && name is "" or ".") return null;
        return NormalizeEntryPath(name);
    }

    private static async Task DrainTarEntryAsync(Stream source, TarEntry entry, CancellationToken cancellationToken)
    {
        // .NET 8's implicit skip can leave one unread byte before alignment
        // padding on an unseekable stream. Explicitly consume the entry so
        // a one-byte file cannot shift the next TAR/PAX header.
        if (!source.CanSeek && entry.DataStream is { } data)
            await data.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExtractTarFilesAsync(Stream source, Dictionary<string, ArchiveItem> files,
        Func<ArchiveItem, Func<string, ValueTask>, Task> writeFile, CancellationToken cancellationToken)
    {
        await using var reader = new TarReader(source, leaveOpen: true);
        while (files.Count > 0 && await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false) is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? path = GetTarEntryPath(entry);
            if (path is not null && files.Remove(path, out ArchiveItem? item))
            {
                await writeFile(item, async temporary =>
                {
                    await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, bufferSize: 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    if (entry.DataStream is { } data)
                        await data.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            await DrainTarEntryAsync(source, entry, cancellationToken).ConfigureAwait(false);
        }
        if (files.Count > 0)
            throw new InvalidDataException("The archive ended before all selected files could be extracted.");
    }
}
