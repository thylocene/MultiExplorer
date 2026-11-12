namespace MultiExplorer;

internal enum ArchiveCreationFormat { Zip, SevenZip, Tar }
internal enum ArchiveCompressionMethod { Store, Deflate, BZip2, LZMA1, LZMA2, PPMd, None, Gzip, XZ, Zstandard }

internal sealed record ArchiveCreationOptions(ArchiveCreationFormat Format,
    ArchiveCompressionMethod Method, int Level = 6)
{
    internal static IReadOnlyList<ArchiveCompressionMethod> Methods(ArchiveCreationFormat format) => format switch
    {
        ArchiveCreationFormat.Zip => [ArchiveCompressionMethod.Store, ArchiveCompressionMethod.Deflate],
        ArchiveCreationFormat.SevenZip => [ArchiveCompressionMethod.Store, ArchiveCompressionMethod.Deflate,
            ArchiveCompressionMethod.BZip2, ArchiveCompressionMethod.LZMA1,
            ArchiveCompressionMethod.LZMA2, ArchiveCompressionMethod.PPMd],
        ArchiveCreationFormat.Tar => [ArchiveCompressionMethod.None, ArchiveCompressionMethod.BZip2,
            ArchiveCompressionMethod.Gzip, ArchiveCompressionMethod.XZ, ArchiveCompressionMethod.Zstandard],
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    internal static ArchiveCreationOptions Default(ArchiveCreationFormat format) => new(format, format switch
    {
        ArchiveCreationFormat.Zip => ArchiveCompressionMethod.Deflate,
        ArchiveCreationFormat.SevenZip => ArchiveCompressionMethod.LZMA2,
        ArchiveCreationFormat.Tar => ArchiveCompressionMethod.None,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    });

    internal bool UsesLevel => Method is not (ArchiveCompressionMethod.Store or ArchiveCompressionMethod.None);
    internal string Extension => Format switch
    {
        ArchiveCreationFormat.Zip => ".zip",
        ArchiveCreationFormat.SevenZip => ".7z",
        ArchiveCreationFormat.Tar => Method switch
        {
            ArchiveCompressionMethod.None => ".tar",
            ArchiveCompressionMethod.BZip2 => ".tar.bz2",
            ArchiveCompressionMethod.Gzip => ".tar.gz",
            ArchiveCompressionMethod.XZ => ".tar.xz",
            ArchiveCompressionMethod.Zstandard => ".tar.zst",
            _ => throw new ArgumentOutOfRangeException(nameof(Method)),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(Format)),
    };

    internal void Validate()
    {
        if (!Methods(Format).Contains(Method))
            throw new ArgumentException("The compression method is not supported by this archive format.");
        if (Level is < 1 or > 9) throw new ArgumentOutOfRangeException(nameof(Level));
    }
}
