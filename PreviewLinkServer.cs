using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MultiExplorer;

/// <summary>Receives preview-link clicks from the two independent Markdown renderer processes.</summary>
internal sealed class PreviewLinkServer(Action<string> navigate) : IAsyncDisposable
{
    private readonly Action<string> _navigate = navigate ?? throw new ArgumentNullException(nameof(navigate));
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, string> _targets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _requests = [];
    private TcpListener? _listener;
    private Task? _accepting;
    private string? _authority;
    private bool _disposed;

    internal string Register(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        if (!Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) || !uri.IsFile)
            throw new ArgumentException("A file preview URI is required.", nameof(target));
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_listener is null)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                _listener = listener;
                _authority = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
                _accepting = AcceptAsync(listener);
            }
            if (!_keys.TryGetValue(target, out string? key))
            {
                key = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
                _keys.Add(target, key);
                _targets.Add(key, target);
            }
            return $"http://{_authority}/{key}";
        }
    }

    internal void Retain(IReadOnlySet<string> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        lock (_sync)
        {
            if (_disposed) return;
            foreach (string target in _keys.Keys.Where(target => !targets.Contains(target)).ToArray())
            {
                _targets.Remove(_keys[target]);
                _keys.Remove(target);
            }
        }
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(_lifetime.Token);
                Task request = HandleAsync(client);
                lock (_sync) _requests.Add(request);
                _ = ObserveAsync(request);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        { AppLog.Debug(ex, nameof(PreviewLinkServer), "The private preview-link listener stopped."); }
    }

    private async Task ObserveAsync(Task request)
    {
        try { await request; }
        finally { lock (_sync) _requests.Remove(request); }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
            try
            {
                using NetworkStream stream = client.GetStream();
                int count = 0;
                int end;
                do
                {
                    if (count == 8192) return;
                    int read = await stream.ReadAsync(buffer.AsMemory(count, 8192 - count), timeout.Token);
                    if (read == 0) return;
                    count += read;
                    end = buffer.AsSpan(0, count).IndexOf("\r\n\r\n"u8);
                } while (end < 0);
                string[] headers = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n", StringSplitOptions.None);
                string[] request = headers[0].Split(' ', 3);
                string? target = null;
                bool known;
                lock (_sync)
                    known = request.Length == 3 && request[1].StartsWith('/')
                        && headers.Any(header => header.Equals("Host: " + _authority, StringComparison.OrdinalIgnoreCase))
                        && _targets.TryGetValue(request[1][1..], out target);
                bool get = known && request[0] == "GET";
                bool options = known && request[0] == "OPTIONS";
                // Only registered, unguessable link capabilities are accepted. The response
                // contains no file data; a loopback image request works in external QuickLook
                // without installing a protocol handler or changing its plug-ins.
                byte[] image = get ? Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7") : [];
                string response = get ? "200 OK" : options ? "204 No Content" : "404 Not Found";
                string responseHeaders = $"HTTP/1.1 {response}\r\nContent-Type: image/gif\r\nContent-Length: {image.Length}\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET\r\nAccess-Control-Allow-Private-Network: true\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(responseHeaders), timeout.Token);
                if (image.Length != 0) await stream.WriteAsync(image, timeout.Token);
                await stream.FlushAsync(timeout.Token);
                if (get && !_lifetime.IsCancellationRequested) _navigate(target!);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            { AppLog.Debug(ex, nameof(PreviewLinkServer), "A private preview-link request ended."); }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? accepting;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _targets.Clear();
            _keys.Clear();
            _lifetime.Cancel();
            _listener?.Stop();
            accepting = _accepting;
        }
        if (accepting is not null) await accepting;
        Task[] requests;
        lock (_sync) requests = [.. _requests];
        await Task.WhenAll(requests);
        _lifetime.Dispose();
    }
}
