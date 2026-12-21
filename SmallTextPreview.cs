using System.Text;

namespace MultiExplorer;

/// <summary>A bounded first display while the separate syntax renderer starts.</summary>
internal static class SmallTextPreview
{
    internal const int MaximumBytes = 256 * 1024;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".props", ".targets", ".proj", ".csproj", ".vbproj", ".fsproj",
        ".xml", ".xaml", ".config", ".resx", ".json", ".jsonc", ".yaml", ".yml",
        ".toml", ".ini", ".cfg", ".conf", ".csv", ".tsv", ".psv", ".cs", ".vb",
        ".fs", ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".sh", ".py", ".js",
        ".ts", ".jsx", ".tsx", ".css", ".scss", ".sql", ".c", ".cpp", ".h",
        ".hpp", ".rs", ".go", ".java", ".sln", ".slnx", ".editorconfig", ".gitignore",
        ".cjs", ".mjs", ".fsx", ".rb", ".r", ".php", ".pl", ".lua", ".swift",
        ".kt", ".kts", ".dart", ".vue", ".svelte", ".less", ".sass", ".gitconfig",
        ".gitattributes", ".gitmodules", ".env", ".ndjson", ".jsonl", ".diff", ".patch",
    };

    internal static async Task<string?> TryReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Extensions.Contains(Path.GetExtension(path))) return null;
        return await Task.Run(async () =>
        {
            try
            {
                // Leave network providers and cloud placeholders inside the isolated renderer.
                if (ExplorerHost.IsNetworkPath(path)
                    || (File.GetAttributes(path) & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0)
                    return null;
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (stream.Length > MaximumBytes) return null;
                // Bound the read as well as the initial length check: a shared file can grow.
                byte[] bytes = new byte[MaximumBytes + 1];
                int count = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false,
                    cancellationToken).ConfigureAwait(false);
                if (count > MaximumBytes) return null;
                string text = Decode(bytes.AsSpan(0, count));
                int lineLength = 0;
                foreach (char character in text)
                {
                    if (char.IsControl(character) && character is not ('\r' or '\n' or '\t' or '\f')) return null;
                    lineLength = character is '\r' or '\n' ? 0 : lineLength + 1;
                    if (lineLength > 4096) return null;
                }
                cancellationToken.ThrowIfCancellationRequested();
                return text;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                // The full renderer retains its own encoding detection and error reporting.
                AppLog.Debug(ex, nameof(SmallTextPreview), "Deferring this file to the preview renderer.");
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith<byte>([0xFF, 0xFE, 0x00, 0x00])) return new UTF32Encoding(false, false, true).GetString(bytes[4..]);
        if (bytes.StartsWith<byte>([0x00, 0x00, 0xFE, 0xFF])) return new UTF32Encoding(true, false, true).GetString(bytes[4..]);
        if (bytes.StartsWith<byte>([0xFF, 0xFE])) return new UnicodeEncoding(false, false, true).GetString(bytes[2..]);
        if (bytes.StartsWith<byte>([0xFE, 0xFF])) return new UnicodeEncoding(true, false, true).GetString(bytes[2..]);
        if (bytes.StartsWith<byte>([0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        return new UTF8Encoding(false, true).GetString(bytes);
    }
}
