using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Veyra.Cli;

/// <summary>Loopback-only static file server for browser-WASM output.</summary>
public sealed class StaticFileServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _acceptLoop;
    private bool _disposed;

    public string RootDirectory { get; }
    public int Port { get; }
    public string Url => $"http://127.0.0.1:{Port}/";

    public StaticFileServer(string rootDirectory, int port)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
        Port = port;
        _listener = new TcpListener(IPAddress.Loopback, port)
        {
            // The server is intentionally loopback-only; it is not exposed to external interfaces.
            ExclusiveAddressUse = false,
        };
    }

    public void Start()
    {
        _listener.Start(backlog: 64);
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_shutdown.Token));
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(Stop);
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        Stop();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch { /* listener stopped */ }
        }
    }

    public void Stop()
    {
        if (_disposed) return;
        try { _shutdown.Cancel(); } catch { /* ignore */ }
        try { _listener.Stop(); } catch { /* ignore */ }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested) break;
                continue;
            }
            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, cancellationToken).ConfigureAwait(false);
                if (request is null) return;
                var (method, target) = request.Value;
                if (method is not ("GET" or "HEAD"))
                {
                    await WriteResponseAsync(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Method Not Allowed\n"), head: false, cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (!TryResolvePath(target, out var filePath))
                {
                    await WriteResponseAsync(stream, 403, "Forbidden", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Forbidden\n"), method == "HEAD", cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (!File.Exists(filePath))
                {
                    await WriteResponseAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Not Found\n"), method == "HEAD", cancellationToken).ConfigureAwait(false);
                    return;
                }
                byte[] body;
                try
                {
                    body = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    await WriteResponseAsync(stream, 500, "Internal Server Error", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Internal Server Error\n"), method == "HEAD", cancellationToken).ConfigureAwait(false);
                    return;
                }
                await WriteResponseAsync(stream, 200, "OK", ContentTypeFor(filePath), body, method == "HEAD", cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // A client can disconnect at any time; one failed connection must not stop the server.
            }
        }
    }

    private static async Task<(string Method, string Target)?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var header = new MemoryStream();
        while (header.Length < 64 * 1024)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0) return null;
            header.Write(buffer, 0, read);
            var text = Encoding.ASCII.GetString(header.GetBuffer(), 0, (int)header.Length);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var line = text[..text.IndexOf("\r\n", StringComparison.Ordinal)];
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return null;
                return (parts[0].ToUpperInvariant(), parts[1]);
            }
        }
        return null;
    }

    internal bool TryResolvePath(string target, out string fullPath)
    {
        fullPath = "";
        var raw = target;
        var query = raw.IndexOfAny(new[] { '?', '#' });
        if (query >= 0) raw = raw[..query];
        string decoded;
        try { decoded = Uri.UnescapeDataString(raw); }
        catch { return false; }
        if (decoded.IndexOf('\0') >= 0 || decoded.Contains('\\')) return false;
        var relative = decoded.TrimStart('/');
        if (relative.Length == 0) relative = "index.html";
        var segments = relative.Split('/');
        if (segments.Any(s => s == "..")) return false;
        foreach (var segment in segments)
        {
            if (segment.Contains(':')) return false;
        }
        var candidate = Path.GetFullPath(Path.Combine(RootDirectory, Path.Combine(segments)));
        var rootWithSeparator = RootDirectory.EndsWith(Path.DirectorySeparatorChar) ? RootDirectory : RootDirectory + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootWithSeparator, StringComparison.Ordinal) && !string.Equals(candidate, RootDirectory, StringComparison.Ordinal))
            return false;
        fullPath = candidate;
        return true;
    }

    internal static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" or ".map" => "application/json; charset=utf-8",
        ".wasm" => "application/wasm",
        ".dat" or ".bin" or ".dll" or ".pdb" or ".nupkg" or ".a" or ".o" => "application/octet-stream",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        ".webp" => "image/webp",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".txt" or ".md" => "text/plain; charset=utf-8",
        ".xml" => "application/xml; charset=utf-8",
        ".webmanifest" => "application/manifest+json",
        _ => "application/octet-stream",
    };

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string reason, string contentType, byte[] body, bool head, CancellationToken cancellationToken)
    {
        var headers = new StringBuilder();
        headers.Append($"HTTP/1.1 {status} {reason}\r\n");
        headers.Append($"Content-Type: {contentType}\r\n");
        headers.Append($"Content-Length: {body.Length}\r\n");
        headers.Append("Cache-Control: no-cache\r\n");
        headers.Append("X-Content-Type-Options: nosniff\r\n");
        headers.Append("Connection: close\r\n\r\n");
        var bytes = Encoding.ASCII.GetBytes(headers.ToString());
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        if (!head && body.Length > 0) await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _shutdown.Dispose();
    }
}
