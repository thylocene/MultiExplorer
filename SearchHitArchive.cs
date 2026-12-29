using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace MultiExplorer;

/// <summary>Spills large hit sets to a temporary file that is deleted on close.</summary>
internal sealed class SearchHitArchive : IDisposable
{
    private const string FilePrefix = "MultiExplorer.SearchHits.";
    private const int WriteBufferSize = 64 * 1024;
    private ArrayBufferWriter<byte>? _buffer;
    private Utf8JsonWriter? _writer;
    private readonly FileStream _stream;
    private readonly string _path;
    private bool _disposed;

    internal SearchHitArchive()
    {
        _path = Path.Combine(Path.GetTempPath(), $"{FilePrefix}{Guid.NewGuid():N}.tmp");
        _stream = new FileStream(_path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.Read | FileShare.Delete, 1,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan);
    }

    /// <summary>
    /// Reuses a UTF-8 writer and batches complete records. Dense matches no
    /// longer allocate a byte array and issue two stream writes for every hit.
    /// </summary>
    internal Task AppendAsync(SearchHit hit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hit);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArrayBufferWriter<byte> buffer = _buffer ??= new(WriteBufferSize);
        Utf8JsonWriter writer = _writer ??= new(buffer);
        writer.Reset(buffer);
        JsonSerializer.Serialize(writer, hit);
        writer.Flush();
        buffer.GetSpan(1)[0] = (byte)'\n';
        buffer.Advance(1);
        return buffer.WrittenCount >= WriteBufferSize
            ? FlushRecordsAsync(cancellationToken) : Task.CompletedTask;
    }

    internal static bool IsTemporaryHitFile(string path) =>
        string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
            StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(path).StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase)
        && Path.GetExtension(path).Equals(".tmp", StringComparison.OrdinalIgnoreCase);

    internal async Task CompleteAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        await FlushRecordsAsync(cancellationToken).ConfigureAwait(false);
        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        // Completed archives may stay open for thousands of matching files.
        // Retain the file handle for paging, not a write buffer per result.
        _writer?.Dispose();
        _writer = null;
        _buffer = null;
    }

    private async Task FlushRecordsAsync(CancellationToken cancellationToken)
    {
        if (_buffer is not { WrittenCount: > 0 } buffer) return;
        await _stream.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
        buffer.Clear();
    }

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
        if (_disposed) return;
        _disposed = true;
        try { _writer?.Dispose(); }
        finally
        {
            _writer = null;
            _buffer = null;
            _stream.Dispose();
        }
    }
}
