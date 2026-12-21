using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MultiExplorer;

/// <summary>Streams a native BZip2/xZ decode without an expanded temporary TAR file.</summary>
internal sealed class NativeTarReadStream : Stream
{
    private readonly Process _process;
    private readonly Stream _output;
    private readonly Task _errorsRead;
    private readonly StringBuilder _errors = new();
    private readonly CancellationTokenRegistration _stopOnCancellation;
    private bool _completed;
    private bool _disposed;

    internal static string ExecutablePath => Path.Combine(AppContext.BaseDirectory, "ThirdParty", "7-Zip", "x64", "7za.exe");

    internal NativeTarReadStream(string path, string format, Action<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in new[] { "x", "-t" + format, "-so", "-bso0", "-bse2", progress is null ? "-bsp0" : "-bsp2", "-y", "--", path })
            start.ArgumentList.Add(argument);
        _process = new Process { StartInfo = start };
        try
        {
            if (!_process.Start()) throw new IOException("Could not start the archive reader.");
            _output = _process.StandardOutput.BaseStream;
            _errorsRead = ReadErrorsAsync(progress);
            _stopOnCancellation = cancellationToken.Register(Stop);
        }
        catch { _process.Dispose(); throw; }
    }

    private async Task ReadErrorsAsync(Action<int>? progress)
    {
        while (await _process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            string text = line.Trim();
            int marker = text.IndexOf('%');
            if (marker is > 0 and <= 3
                && int.TryParse(text.AsSpan(0, marker), NumberStyles.None, CultureInfo.InvariantCulture, out int percentage)
                && percentage is >= 0 and <= 100)
                progress?.Invoke(percentage);
            else if (text.Length > 0 && _errors.Length < 16384)
                _errors.AppendLine(text[..Math.Min(text.Length, 16384 - _errors.Length)]);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0) return 0;
        int read = await _output.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (read == 0 && !_completed)
        {
            await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await _errorsRead.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (_process.ExitCode != 0)
                throw new InvalidDataException(_errors.Length == 0 ? "The compressed TAR archive could not be read." : _errors.ToString().Trim());
            _completed = true;
        }
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private void Stop()
    {
        try { if (!_process.HasExited) _process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        { AppLog.Debug(ex, nameof(NativeTarReadStream), "The archive decoder had already stopped or could not be stopped."); }
    }

    public override async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _stopOnCancellation.DisposeAsync().ConfigureAwait(false);
        if (!_completed) Stop();
        try
        {
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await _errorsRead.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        { AppLog.Debug(ex, nameof(NativeTarReadStream), "The archive decoder closed before its final diagnostics were read."); }
        finally { await _output.DisposeAsync().ConfigureAwait(false); _process.Dispose(); }
        GC.SuppressFinalize(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _stopOnCancellation.Dispose();
            Stop();
            _output.Dispose();
            _process.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read compressed TAR data asynchronously.");
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
