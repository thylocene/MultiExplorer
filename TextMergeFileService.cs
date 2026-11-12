using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiExplorer;

internal sealed record TextFileDocument(string Path, TextMergeLine[] Lines, Encoding Encoding,
    byte[] Preamble, string PreferredEnding, string Hash)
{
    internal byte[] Encode(IReadOnlyList<TextMergeLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var text = new StringBuilder();
        foreach (TextMergeLine line in lines) text.Append(line.Text).Append(line.Ending);
        byte[] body = Encoding.GetBytes(text.ToString());
        byte[] result = new byte[Preamble.Length + body.Length];
        Preamble.CopyTo(result, 0);
        body.CopyTo(result, Preamble.Length);
        return result;
    }
}

internal sealed record TextMergeBackup(string TargetPath, string BackupPath, string OriginalHash,
    string SavedHash, DateTime SavedUtc);

/// <summary>Strict text loading, staged replacement and durable, guarded rollback.</summary>
internal sealed class TextMergeFileService(string backupRoot,
    Action<string, string, string>? replaceFile = null)
{
    internal const int MaximumBytes = 2 * 1024 * 1024;
    private readonly string _backupRoot = Path.GetFullPath(backupRoot
        ?? throw new ArgumentNullException(nameof(backupRoot)));
    private readonly Action<string, string, string> _replaceFile = replaceFile
        ?? ((source, destination, backup) => File.Replace(source, destination, backup));

    internal static string DefaultBackupRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MultiExplorer", "MergeBackups");

    internal static Task<TextFileDocument> LoadAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            ValidatePath(path);
            await using var stream = OpenRead(path, allowDelete: false);
            byte[] bytes = await ReadBytesAsync(stream, cancellationToken).ConfigureAwait(false);
            return Decode(Path.GetFullPath(path), bytes);
        }, cancellationToken);

    internal Task<TextMergeBackup> SaveAsync(TextFileDocument target, TextFileDocument source,
        IReadOnlyList<TextMergeLine> lines, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(lines);
        return Task.Run(async () =>
        {
            ValidatePath(target.Path);
            ValidatePath(source.Path);
            if (string.Equals(target.Path, source.Path, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose two different files to merge.");
            await using var sourceGuard = OpenRead(source.Path, allowDelete: false);
            await RequireHashAsync(sourceGuard, source.Hash, cancellationToken).ConfigureAwait(false);
            await using var targetGuard = OpenRead(target.Path, allowDelete: true);
            byte[] original = await RequireHashAsync(targetGuard, target.Hash, cancellationToken).ConfigureAwait(false);
            byte[] merged = target.Encode(lines);
            if (merged.Length > MaximumBytes)
                throw new IOException("The merged file exceeds the experimental 2 MB limit.");

            string directory = Path.Combine(BackupDirectory(target.Path), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string backupPath = Path.Combine(directory, "original.bin");
            await File.WriteAllBytesAsync(backupPath, original, cancellationToken).ConfigureAwait(false);
            var backup = new TextMergeBackup(target.Path, backupPath, target.Hash,
                Convert.ToHexString(SHA256.HashData(merged)), DateTime.UtcNow);
            await File.WriteAllTextAsync(Path.Combine(directory, "backup.json"),
                JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }),
                cancellationToken).ConfigureAwait(false);
            await ReplaceAsync(target.Path, merged, target.Hash, cancellationToken).ConfigureAwait(false);
            return backup;
        }, cancellationToken);
    }

    internal Task<TextMergeBackup?> FindLatestBackupAsync(string targetPath,
        CancellationToken cancellationToken = default, string? currentHash = null) => Task.Run(async () =>
    {
        string directory = BackupDirectory(targetPath);
        if (!Directory.Exists(directory)) return null;
        TextMergeBackup? latest = null;
        foreach (string manifest in Directory.EnumerateFiles(directory, "backup.json", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string json = await File.ReadAllTextAsync(manifest, cancellationToken).ConfigureAwait(false);
                TextMergeBackup? backup = JsonSerializer.Deserialize<TextMergeBackup>(json);
                if (backup is not null && string.Equals(backup.TargetPath, targetPath, StringComparison.OrdinalIgnoreCase)
                    && (currentHash is null || backup.SavedHash == currentHash)
                    && File.Exists(backup.BackupPath) && (latest is null || backup.SavedUtc > latest.SavedUtc)) latest = backup;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                AppLog.Debug(ex, nameof(TextMergeFileService), "Could not read a merge backup manifest.");
            }
        }
        return latest;
    }, cancellationToken);

    private string BackupDirectory(string targetPath) => Path.Combine(_backupRoot,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(targetPath).ToUpperInvariant()))));

    internal Task RestoreAsync(TextMergeBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return Task.Run(async () =>
        {
            ValidatePath(backup.TargetPath);
            await using var target = OpenRead(backup.TargetPath, allowDelete: true);
            await RequireHashAsync(target, backup.SavedHash, cancellationToken).ConfigureAwait(false);
            byte[] original = await File.ReadAllBytesAsync(backup.BackupPath, cancellationToken).ConfigureAwait(false);
            if (Convert.ToHexString(SHA256.HashData(original)) != backup.OriginalHash)
                throw new IOException("The backup has changed and cannot be restored safely.");
            await ReplaceAsync(backup.TargetPath, original, backup.SavedHash, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    private async Task ReplaceAsync(string targetPath, byte[] bytes, string expectedHash,
        CancellationToken cancellationToken)
    {
        string staged = Path.Combine(Path.GetDirectoryName(targetPath)!,
            $".{Path.GetFileName(targetPath)}.multiexplorer-{Guid.NewGuid():N}.tmp");
        string displaced = Path.ChangeExtension(staged, ".recovery");
        try
        {
            await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            ValidatePath(targetPath);
            await using var current = OpenRead(targetPath, allowDelete: true);
            await RequireHashAsync(current, expectedHash, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // Validate the version actually displaced by the atomic commit. A read
            // handle alone may now refer to an unlinked file. Keep the recovery file
            // beside the target so replacement also works on other drives.
            string displacedHash;
            try
            {
                _replaceFile(staged, targetPath, displaced);
                displacedHash = await HashFileAsync(displaced).ConfigureAwait(false);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException) && File.Exists(displaced))
            {
                throw new IOException($"The replacement could not be verified. The displaced file was kept at '{displaced}'. Review it before saving again.", ex);
            }
            if (displacedHash != expectedHash)
            {
                string mergedHash = Convert.ToHexString(SHA256.HashData(bytes));
                bool restored = await RecoverConcurrentSaveAsync(targetPath, displaced,
                    displacedHash, mergedHash).ConfigureAwait(false);
                throw new IOException(restored
                    ? $"Another application changed '{targetPath}' while saving. Its version was restored and a recovery copy was kept at '{displaced}'. Compare the files again before saving."
                    : $"Another application changed '{targetPath}' while saving. Recovery copies were kept beside the file, starting at '{displaced}'. Review those copies before saving again.");
            }
            DeleteTemporary(displaced);
        }
        finally
        {
            DeleteTemporary(staged);
        }
    }

    private async Task<bool> RecoverConcurrentSaveAsync(string targetPath, string recoveryPath,
        string recoveryHash, string installedHash)
    {
        // Recovery is not cancellable once replacement has committed. Retain
        // every version, including another external save racing the rollback.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            string restore = recoveryPath + $".{Guid.NewGuid():N}.tmp";
            string nextRecovery = Path.ChangeExtension(restore, ".recovery");
            try
            {
                await using (var input = OpenRead(recoveryPath, allowDelete: false))
                await using (var output = new FileStream(restore, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 65536, FileOptions.Asynchronous))
                {
                    await input.CopyToAsync(output, CancellationToken.None).ConfigureAwait(false);
                    await output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
                ValidatePath(targetPath);
                _replaceFile(restore, targetPath, nextRecovery);
                string actualHash = await HashFileAsync(nextRecovery).ConfigureAwait(false);
                if (actualHash == installedHash) return true;
                installedHash = recoveryHash;
                recoveryPath = nextRecovery;
                recoveryHash = actualHash;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                AppLog.Warn(ex, nameof(RecoverConcurrentSaveAsync),
                    $"The concurrent file version remains preserved at '{recoveryPath}'.");
                return false;
            }
            finally { DeleteTemporary(restore); }
        }
        return false;
    }

    private static async Task<string> HashFileAsync(string path)
    {
        await using var stream = OpenRead(path, allowDelete: false);
        if (stream.Length > MaximumBytes)
            throw new IOException("The intervening file exceeds the text-merge size limit; its recovery copy must be reviewed manually.");
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, CancellationToken.None).ConfigureAwait(false));
    }

    private static void DeleteTemporary(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug(ex, nameof(DeleteTemporary), $"Could not remove merge temporary file '{path}'.");
        }
    }

    private static FileStream OpenRead(string path, bool allowDelete) => new(path, FileMode.Open,
        FileAccess.Read, allowDelete ? FileShare.Read | FileShare.Delete : FileShare.Read,
        65536, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static async Task<byte[]> RequireHashAsync(FileStream stream, string expected,
        CancellationToken cancellationToken)
    {
        byte[] bytes = await ReadBytesAsync(stream, cancellationToken).ConfigureAwait(false);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != expected)
            throw new IOException("A file has changed outside this window. Close and reopen the comparison before saving or restoring.");
        return bytes;
    }

    private static async Task<byte[]> ReadBytesAsync(FileStream stream, CancellationToken cancellationToken)
    {
        if (stream.Length > MaximumBytes)
            throw new IOException("Experimental comparison supports text files up to 2 MB.");
        byte[] bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    internal static void ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        FileAttributes attributes = File.GetAttributes(fullPath);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Compare and merge requires ordinary files. Folders and links are not supported.");
        for (string? parent = Path.GetDirectoryName(fullPath); parent is not null;
             parent = Path.GetDirectoryName(parent))
            if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Compare and merge does not follow folder links.");
    }

    internal static TextFileDocument Decode(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        Encoding encoding;
        int skip;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }))
            (encoding, skip) = (new UTF32Encoding(false, true, true), 4);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF }))
            (encoding, skip) = (new UTF32Encoding(true, true, true), 4);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
            (encoding, skip) = (new UnicodeEncoding(false, true, true), 2);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }))
            (encoding, skip) = (new UnicodeEncoding(true, true, true), 2);
        else
            (encoding, skip) = (new UTF8Encoding(false, true),
                bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0);
        string text;
        try { text = encoding.GetString(bytes, skip, bytes.Length - skip); }
        catch (DecoderFallbackException ex)
        {
            throw new IOException("This file is not supported text. Use UTF-8, or UTF-16/UTF-32 with a byte-order mark.", ex);
        }
        if (text.Any(ch => ch < ' ' && ch is not ('\t' or '\r' or '\n' or '\f')))
            throw new IOException("This appears to be a binary file and cannot be merged as text.");
        var lines = new List<TextMergeLine>();
        int start = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] is not ('\r' or '\n')) continue;
            int end = index;
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            lines.Add(new(text[start..end], text[end..(index + 1)]));
            start = index + 1;
        }
        if (start < text.Length) lines.Add(new(text[start..], ""));
        if (lines.Count > TextDiffService.MaximumLines || lines.Any(line => line.Text.Length > 16000))
            throw new IOException("Experimental comparison supports up to 20,000 lines, with at most 16,000 characters per line.");
        string preferredEnding = lines.Where(line => line.Ending.Length > 0)
            .GroupBy(line => line.Ending).OrderByDescending(group => group.Count())
            .Select(group => group.Key).FirstOrDefault() ?? Environment.NewLine;
        return new(path, lines.ToArray(), encoding, bytes[..skip], preferredEnding,
            Convert.ToHexString(SHA256.HashData(bytes)));
    }
}
