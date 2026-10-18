using System.Runtime.CompilerServices;
using System.Text.Json;

namespace MultiExplorer;

/// <summary>Spills large hit sets to a temporary file that is deleted on close.</summary>
internal sealed class SearchHitArchive : IDisposable
{
    private const string FilePrefix = "MultiExplorer.SearchHits.";
    private static readonly byte[] RecordSeparator = [(byte)'\n'];
    private readonly FileStream _stream;
    private readonly string _path;

    internal SearchHitArchive()
    {
        _path = Path.Combine(Path.GetTempPath(), $"{FilePrefix}{Guid.NewGuid():N}.tmp");
        _stream = new FileStream(_path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.Read | FileShare.Delete, 32768,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan);
    }

    /// <summary>
    /// Serializes straight to UTF-8 bytes on the buffered stream. Going through
    /// a JSON string and a StreamWriter would encode every hit twice — once to
    /// chars and again to bytes — for data that is only ever read back as text.
    /// </summary>
    internal async Task AppendAsync(SearchHit hit, CancellationToken cancellationToken)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(hit);
        await _stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        await _stream.WriteAsync(RecordSeparator, cancellationToken).ConfigureAwait(false);
    }

    internal static bool IsTemporaryHitFile(string path) =>
        string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
            StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(path).StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase)
        && Path.GetExtension(path).Equals(".tmp", StringComparison.OrdinalIgnoreCase);

    internal async Task CompleteAsync(CancellationToken cancellationToken) =>
        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);

    internal async IAsyncEnumerable<SearchHit> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 32768, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            SearchHit? hit = JsonSerializer.Deserialize<SearchHit>(line);
            if (hit is not null) yield return hit;
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
    }
}
