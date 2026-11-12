using System.Security.Cryptography;

namespace MultiExplorer;

/// <summary>Supplies an explicit image MIME type where QuickLook's file handler supplies binary.</summary>
internal sealed class MarkdownImageResources(CancellationToken cancellationToken)
{
    internal sealed record Dependency(string Path, byte[]? Hash)
    {
        internal long Bytes => (long)Path.Length * sizeof(char) + (Hash?.Length ?? 0);
    }

    private sealed class Snapshot(byte[] bytes)
    {
        internal byte[] Hash { get; } = SHA256.HashData(bytes);
        private string? _url;
        internal string Url => _url ??= "data:image/svg+xml;base64," + Convert.ToBase64String(bytes);
    }

    private readonly Dictionary<string, Snapshot?> _files = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<Dependency> Dependencies => _files.Select(pair => new Dependency(pair.Key, pair.Value?.Hash)).ToArray();

    internal bool Matches(IReadOnlyList<Dependency> dependencies)
    {
        foreach (Dependency dependency in dependencies)
        {
            Snapshot? current = Read(dependency.Path);
            if (dependency.Hash is { } expected)
            {
                if (current is null || !expected.AsSpan().SequenceEqual(current.Hash)) return false;
            }
            else if (current is not null) return false;
        }
        return true;
    }

    internal string Resolve(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || !uri.IsFile
            || !Path.GetExtension(uri.LocalPath).Equals(".svg", StringComparison.OrdinalIgnoreCase)) return url;
        return Read(uri.LocalPath) is { } snapshot ? snapshot.Url + uri.Fragment : url;
    }

    private Snapshot? Read(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_files.TryGetValue(path, out Snapshot? cached)) return cached;
        Snapshot? snapshot = null;
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = new(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { AppLog.Debug(ex, nameof(MarkdownImageResources), "Could not read a Markdown SVG image."); }
        _files.Add(path, snapshot);
        return snapshot;
    }
}
