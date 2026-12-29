using System.Diagnostics;
using SharpCompress.Common;

namespace MultiExplorer;

internal sealed class ArchivePasswordException(bool passwordRejected) : Exception(
    passwordRejected
        ? "The password could not unlock the archive. Check the password; the archive may also be damaged."
        : "This archive requires a password.")
{
    internal bool PasswordRejected { get; } = passwordRejected;

    internal static bool IsMissingPassword(Exception exception) =>
        exception is SharpCompress.Common.CryptographicException
        && exception.Message.Contains("no password", StringComparison.OrdinalIgnoreCase);

    internal static bool IsDecryptionFailure(Exception exception) => exception is
        SharpCompressException or InvalidDataException or EndOfStreamException
        or System.Security.Cryptography.CryptographicException
        || exception.GetType().FullName is "SharpCompress.Compressors.LZMA.DataErrorException"
        // The LZMA decoder can also report an invalid decrypted dictionary offset.
        || (exception is IndexOutOfRangeException
            && exception.TargetSite?.DeclaringType?.Assembly == typeof(SharpCompressException).Assembly)
        // RAR's VM decoder sometimes indexes a List with invalid decrypted data.
        // That exception originates in the BCL; require a RAR decoder stack frame
        // so unrelated application argument errors are never treated as passwords.
        || (exception is ArgumentOutOfRangeException && new StackTrace(exception).GetFrames().Any(frame =>
            frame.GetMethod()?.DeclaringType is { } type
            && type.Assembly == typeof(SharpCompressException).Assembly
            && type.Namespace?.StartsWith("SharpCompress.Compressors.Rar.", StringComparison.Ordinal) == true));
}

/// <summary>One open archive's credentials. Never persisted or included in diagnostics.</summary>
internal sealed class ArchivePasswordSession : IDisposable
{
    private readonly Func<ArchivePasswordException, string?> _prompt;
    private string? _password;
    private bool _disposed;

    internal ArchivePasswordSession(Func<ArchivePasswordException, string?> prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        _prompt = prompt;
    }

    internal async Task<T> RunAsync<T>(Func<string?, Task<T>> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        // Preserve the caller's UI context: only the archive work runs on a worker.
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            try { return await operation(_password); }
            catch (ArchivePasswordException exception)
            {
                _password = null;
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, this);
                string? password = _prompt(exception);
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (password is null) throw new OperationCanceledException("Archive password entry cancelled.", cancellationToken);
                _password = password;
            }
        }
    }

    public void Dispose()
    {
        _password = null;
        _disposed = true;
    }
}
