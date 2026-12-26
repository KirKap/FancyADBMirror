using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FancyADBMirror.Core.Tests;

/// <summary>Минимальный локальный HTTP-сервер для тестов загрузки: только loopback, без внешней сети.</summary>
internal sealed class LocalHttpServer : IDisposable
{
    private sealed record Route(byte[] Body, string ContentType, int Status, string? Location, int ChunkSize, int DelayMs, bool Drop);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, Route> _routes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _hits = new(StringComparer.Ordinal);
    private readonly List<string> _requestTargets = new();
    private readonly List<Task> _tasks = new();
    private readonly Task _acceptLoop;
    private bool _disposed;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public LocalHttpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public void Add(string path, byte[] body, string contentType = "application/zip", int status = 200,
        string? location = null, int chunkSize = 64 * 1024, int delayMs = 0, bool drop = false)
    {
        lock (_routes) _routes[path] = new Route(body, contentType, status, location, Math.Max(1, chunkSize), Math.Max(0, delayMs), drop);
    }

    public int Hits(string path)
    {
        lock (_hits) return _hits.TryGetValue(path, out var n) ? n : 0;
    }

    public IReadOnlyList<string> RequestTargets
    {
        get { lock (_requestTargets) return _requestTargets.ToList(); }
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                var task = Task.Run(() => HandleAsync(client));
                lock (_tasks) _tasks.Add(task);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, _cts.Token).ConfigureAwait(false);
                if (request is null) return;
                var target = request.Split(' ').ElementAtOrDefault(1) ?? "/";
                var path = target;
                var q = path.IndexOf('?');
                if (q >= 0) path = path[..q];
                Route? route;
                lock (_routes)
                {
                    if (!_routes.TryGetValue(target, out route) && !_routes.TryGetValue(path, out route)) route = null;
                }
                lock (_requestTargets) _requestTargets.Add(target);
                lock (_hits) _hits[target] = _hits.TryGetValue(target, out var n) ? n + 1 : 1;

                if (route is null)
                {
                    await WriteResponseAsync(stream, 404, "Not Found", "text/plain", Array.Empty<byte>(), null, 65536, 0, _cts.Token).ConfigureAwait(false);
                    return;
                }
                if (route.Drop)
                {
                    client.Client.LingerState = new LingerOption(true, 0);
                    client.Close();
                    return;
                }
                await WriteResponseAsync(stream, route.Status, Reason(route.Status), route.ContentType, route.Body, route.Location,
                    route.ChunkSize, route.DelayMs, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private static async Task<string?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[1];
        var sb = new StringBuilder();
        while (sb.Length < 32768)
        {
            var read = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (read == 0) return null;
            sb.Append((char)buf[0]);
            if (sb.Length >= 4 && sb[^4] == '\r' && sb[^3] == '\n' && sb[^2] == '\r' && sb[^1] == '\n')
                return sb.ToString(0, sb.Length - 4).Split("\r\n")[0];
        }
        return null;
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        302 => "Found",
        404 => "Not Found",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "Status",
    };

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string reason, string contentType, byte[] body,
        string? location, int chunkSize, int delayMs, CancellationToken ct)
    {
        var headers = new StringBuilder();
        headers.Append($"HTTP/1.1 {status} {reason}\r\n");
        headers.Append($"Content-Type: {contentType}\r\n");
        headers.Append($"Content-Length: {body.Length}\r\n");
        if (location is not null) headers.Append($"Location: {location}\r\n");
        headers.Append("Connection: close\r\n\r\n");
        var head = Encoding.ASCII.GetBytes(headers.ToString());
        await stream.WriteAsync(head, ct).ConfigureAwait(false);

        var offset = 0;
        while (offset < body.Length)
        {
            var count = Math.Min(chunkSize, body.Length - offset);
            if (delayMs > 0) await Task.Delay(delayMs, ct).ConfigureAwait(false);
            await stream.WriteAsync(body.AsMemory(offset, count), ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            offset += count;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _acceptLoop.Wait(1000); } catch { }
        Task[] pending;
        lock (_tasks) pending = _tasks.ToArray();
        try { Task.WaitAll(pending, 1500); } catch { }
        _cts.Dispose();
    }
}
