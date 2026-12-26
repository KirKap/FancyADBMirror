using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FancyADBMirror.Core;

namespace FancyADBMirror.Qa.Downloader;

internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    private static void Check(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("  ok   " + name);
        }
        else
        {
            Failures.Add(name);
            Console.WriteLine("  FAIL " + name);
        }
    }

    private static void Eq<T>(T expected, T actual, string name) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{name} (expected={expected}, actual={actual})");

    private sealed class SyncProgress : IProgress<ToolInstallProgress>
    {
        public readonly List<ToolInstallProgress> Items = new();
        public void Report(ToolInstallProgress value) { lock (Items) Items.Add(value); }
    }

    private sealed class CancelOnDownloadingProgress : IProgress<ToolInstallProgress>
    {
        private readonly CancellationTokenSource _cts;
        public CancelOnDownloadingProgress(CancellationTokenSource cts) => _cts = cts;
        public void Report(ToolInstallProgress value)
        {
            if (value.Stage == ToolInstallStage.Downloading) _cts.Cancel();
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public readonly List<string> Requests = new();
        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request.RequestUri?.AbsoluteUri ?? "");
            return Task.FromResult(_responder(request));
        }
    }

    private sealed class LocalHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly ConcurrentDictionary<string, Func<NetworkStream, CancellationToken, Task>> _routes = new();
        private readonly List<Task> _tasks = new();
        public readonly ConcurrentQueue<string> Requests = new();
        public int Port { get; }
        public string BaseUrl => $"http://127.0.0.1:{Port}";

        public LocalHttpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }

        public void Map(string path, Func<NetworkStream, CancellationToken, Task> handler) => _routes[path] = handler;

        public void MapBytes(string path, byte[] body, string contentType = "application/zip") =>
            _routes[path] = (stream, ct) => WriteResponseAsync(stream, 200, "OK", contentType, body, ct);

        public void MapStatus(string path, int status) =>
            _routes[path] = (stream, ct) => WriteResponseAsync(stream, status, status == 404 ? "Not Found" : "Error", "text/plain", Array.Empty<byte>(), ct);

        public void MapSlow(string path, byte[] body, int chunkDelayMs = 80, int chunkSize = 256) =>
            _routes[path] = async (stream, ct) =>
            {
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, ct);
                await stream.FlushAsync(ct);
                for (var offset = 0; offset < body.Length; offset += chunkSize)
                {
                    await Task.Delay(chunkDelayMs, ct);
                    var count = Math.Min(chunkSize, body.Length - offset);
                    await stream.WriteAsync(body.AsMemory(offset, count), ct);
                    await stream.FlushAsync(ct);
                }
            };

        public void MapAbort(string path, byte[] body, int sendBytes) =>
            _routes[path] = async (stream, ct) =>
            {
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, ct);
                var count = Math.Min(sendBytes, body.Length);
                if (count > 0) await stream.WriteAsync(body.AsMemory(0, count), ct);
                await stream.FlushAsync(ct);
                // Return without sending the declared number of bytes: the client sees a truncated response.
            };

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                var task = HandleAsync(client);
                lock (_tasks) _tasks.Add(task);
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var firstLine = await ReadRequestLineAsync(stream, _cts.Token);
                    if (firstLine is null) return;
                    var parts = firstLine.Split(' ');
                    var path = parts.Length > 1 ? parts[1].Split('?')[0] : "/";
                    Requests.Enqueue(path);
                    if (!_routes.TryGetValue(path, out var handler))
                    {
                        await WriteResponseAsync(stream, 404, "Not Found", "text/plain", Array.Empty<byte>(), _cts.Token);
                        return;
                    }
                    await handler(stream, _cts.Token);
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
                {
                }
            }
        }

        private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
        {
            var buffer = new byte[4096];
            var count = 0;
            while (count < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(count, 1), ct);
                if (read == 0) return null;
                count += read;
                if (count >= 4 && buffer[count - 4] == '\r' && buffer[count - 3] == '\n' && buffer[count - 2] == '\r' && buffer[count - 1] == '\n')
                    break;
            }
            var text = Encoding.ASCII.GetString(buffer, 0, count);
            var end = text.IndexOf("\r\n", StringComparison.Ordinal);
            return end >= 0 ? text[..end] : text;
        }

        private static async Task WriteResponseAsync(NetworkStream stream, int status, string reason, string contentType, byte[] body, CancellationToken ct)
        {
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, ct);
            if (body.Length > 0) await stream.WriteAsync(body, ct);
            await stream.FlushAsync(ct);
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            Task[] tasks;
            lock (_tasks) tasks = _tasks.ToArray();
            try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }

    private static byte[] BuildZip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                using var s = entry.Open();
                s.Write(data);
            }
        }
        return ms.ToArray();
    }

    private static byte[] ReadFile(string path) => File.ReadAllBytes(path);

    private static string SnapshotFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return "absent";
            var bytes = File.ReadAllBytes(path);
            return $"{bytes.Length}:{Convert.ToHexString(SHA256.HashData(bytes))}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unreadable:" + ex.GetType().Name;
        }
    }

    private static string SnapshotTree(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return "absent";
            var sb = new StringBuilder();
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var rel = Path.GetRelativePath(root, file);
                sb.Append(rel).Append('=').Append(SnapshotFile(file)).Append('\n');
            }
            return sb.ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unreadable:" + ex.GetType().Name;
        }
    }

    private static bool HasTempDirs(string root)
    {
        if (!Directory.Exists(root)) return false;
        return Directory.EnumerateDirectories(root, ".*", SearchOption.TopDirectoryOnly)
            .Any(d => Path.GetFileName(d).StartsWith(".staging-", StringComparison.OrdinalIgnoreCase) ||
                      Path.GetFileName(d).StartsWith(".backup-", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsUnder(string path, string root)
    {
        var full = Path.GetFullPath(path);
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyFakeToolSet(string fakeBin, string destDir, bool includeAdb, bool includeScrcpy)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(fakeBin))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("FakeTool.exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(destDir, name), true);
        }
        if (includeAdb) File.Copy(Path.Combine(fakeBin, "FakeTool.exe"), Path.Combine(destDir, "adb.exe"), true);
        if (includeScrcpy)
        {
            File.Copy(Path.Combine(fakeBin, "FakeTool.exe"), Path.Combine(destDir, "scrcpy.exe"), true);
            File.WriteAllText(Path.Combine(destDir, "scrcpy-server"), "qa fake scrcpy server");
        }
    }

    private static string NewRoot(string runtime, string name)
    {
        var parent = Path.Combine(runtime, "installers", name, "localappdata", "FancyADBMirror");
        Directory.CreateDirectory(parent);
        return Path.Combine(parent, "tools");
    }

    private static string MetadataJson(string assetUrl, string tag = "v5.1") =>
        JsonSerializer.Serialize(new
        {
            tag_name = tag,
            assets = new[]
            {
                new { name = $"scrcpy-win64-{tag}.zip", browser_download_url = assetUrl },
            },
        });

    private static HttpResponseMessage BytesResponse(byte[] body, string contentType)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static async Task<int> Main(string[] args)
    {
        string? work = null, fakeBin = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--work") work = args[i + 1];
            if (args[i] == "--fake-bin") fakeBin = args[i + 1];
        }
        if (work is null || fakeBin is null)
        {
            Console.Error.WriteLine("usage: Downloader --work <dir> --fake-bin <dir>");
            return 2;
        }

        var runtime = Path.GetFullPath(work);
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        var oldMode = Environment.GetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE");
        var oldMatch = Environment.GetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH");
        var oldLog = Environment.GetEnvironmentVariable("FANCYADBMIRROR_QA_LOG");
        var oldState = Environment.GetEnvironmentVariable("FANCYADBMIRROR_QA_STATE");

        var realManagedRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FancyADBMirror");
        var realManagedBefore = SnapshotTree(realManagedRoot);
        var realSettingsBefore = SnapshotFile(Path.Combine(realManagedRoot, "settings.json"));

        try
        {
            if (Directory.Exists(runtime)) Directory.Delete(runtime, true);
            Directory.CreateDirectory(runtime);
            var cleanApp = Path.Combine(runtime, "clean-app");
            Directory.CreateDirectory(cleanApp);
            var cleanSystem32 = Path.Combine(runtime, "clean-system32");
            Directory.CreateDirectory(cleanSystem32);
            var statePath = Path.Combine(runtime, "state.json");
            var logPath = Path.Combine(runtime, "invoke.jsonl");
            File.WriteAllText(statePath, "{\"Devices\":[],\"ScrcpyMode\":\"run\"}", new UTF8Encoding(false));
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_LOG", logPath);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_STATE", statePath);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE", "ok");
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH", "");
            Environment.SetEnvironmentVariable("PATH", cleanSystem32);

            // Build fake archives from the real FakeTool output.
            var supportFiles = Directory.GetFiles(fakeBin)
                .Where(f => !Path.GetFileName(f).Equals("FakeTool.exe", StringComparison.OrdinalIgnoreCase) &&
                            !Path.GetFileName(f).EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                .Select(f => (Name: Path.GetFileName(f), Data: ReadFile(f)))
                .ToArray();
            var fakeExeBytes = ReadFile(Path.Combine(fakeBin, "FakeTool.exe"));
            var adbEntries = new List<(string Name, byte[] Data)> { ("platform-tools/adb.exe", fakeExeBytes) };
            adbEntries.AddRange(supportFiles.Select(f => ("platform-tools/" + f.Name, f.Data)));
            var adbZip = BuildZip(adbEntries.ToArray());
            var scrcpyEntries = new List<(string Name, byte[] Data)>
            {
                ("scrcpy-win64-v5.1/scrcpy.exe", fakeExeBytes),
                ("scrcpy-win64-v5.1/scrcpy-server", Encoding.UTF8.GetBytes("qa fake scrcpy server")),
            };
            scrcpyEntries.AddRange(supportFiles.Select(f => ("scrcpy-win64-v5.1/" + f.Name, f.Data)));
            var scrcpyZip = BuildZip(scrcpyEntries.ToArray());
            var invalidZip = Encoding.UTF8.GetBytes("this is not a zip archive");
            var traversalZip = BuildZip(
                ("../evil.txt", Encoding.UTF8.GetBytes("evil")),
                ("platform-tools/adb.exe", fakeExeBytes));
            var traversalAbsZip = BuildZip(
                ("/abs-evil.txt", Encoding.UTF8.GetBytes("evil")),
                ("platform-tools/adb.exe", fakeExeBytes));

            await using var server = new LocalHttpServer();
            server.MapBytes("/adb.zip", adbZip);
            server.MapBytes("/scrcpy.zip", scrcpyZip);
            server.MapBytes("/scrcpy/latest", Encoding.UTF8.GetBytes(MetadataJson(server.BaseUrl + "/scrcpy.zip")), "application/json");
            server.MapBytes("/invalid.zip", invalidZip);
            server.MapBytes("/traversal.zip", traversalZip);
            server.MapBytes("/traversal-abs.zip", traversalAbsZip);
            server.MapStatus("/missing.zip", 404);
            server.MapStatus("/api404", 404);
            server.MapBytes("/badapi", Encoding.UTF8.GetBytes(MetadataJson("https://evil.example/scrcpy-win64-v5.1.zip")), "application/json");
            server.MapBytes("/badapi-http", Encoding.UTF8.GetBytes(MetadataJson("http://example.com/scrcpy-win64-v5.1.zip")), "application/json");
            server.MapBytes("/badapi-json", Encoding.UTF8.GetBytes("{ not json"), "application/json");
            server.MapBytes("/badapi-missing", Encoding.UTF8.GetBytes("{\"tag_name\":\"v5.1\",\"assets\":[]}"), "application/json");
            server.MapSlow("/slow.zip", adbZip);
            server.MapAbort("/abort.zip", adbZip, adbZip.Length / 2);

            Console.WriteLine("== official URLs and no third-party mirrors ==");
            Eq("https://dl.google.com/android/repository/platform-tools-latest-windows.zip", ToolLocator.DefaultAdbUrl, "official ADB URL is HTTPS dl.google.com");
            Eq("https://api.github.com/repos/Genymobile/scrcpy/releases/latest", ToolLocator.DefaultScrcpyReleaseApiUrl, "official scrcpy release API URL is HTTPS api.github.com");
            var defaultRoot = ToolLocator.GetLocalToolsRoot();
            Check(defaultRoot.EndsWith(Path.Combine("FancyADBMirror", "tools"), StringComparison.OrdinalIgnoreCase) &&
                  defaultRoot.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase),
                "default managed tools root is inside LOCALAPPDATA\\FancyADBMirror\\tools");
            var explicitRoot = Path.Combine(runtime, "explicit-root");
            Eq(Path.GetFullPath(explicitRoot), ToolLocator.GetLocalToolsRoot(explicitRoot), "explicit localToolsRoot is honored");
            Eq(Path.Combine(Path.GetFullPath(explicitRoot), "platform-tools"), ToolLocator.ManagedToolDirectory(ToolKind.Adb, explicitRoot), "managed adb directory is under tools root");
            Eq(Path.Combine(Path.GetFullPath(explicitRoot), "scrcpy"), ToolLocator.ManagedToolDirectory(ToolKind.Scrcpy, explicitRoot), "managed scrcpy directory is under tools root");

            // Official defaults with an intercepting handler: no network is touched.
            var officialAssetUrl = "https://github.com/Genymobile/scrcpy/releases/download/v5.1/scrcpy-win64-v5.1.zip";
            var officialHandler = new RecordingHandler(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri == ToolLocator.DefaultAdbUrl) return BytesResponse(adbZip, "application/zip");
                if (uri == ToolLocator.DefaultScrcpyReleaseApiUrl) return BytesResponse(Encoding.UTF8.GetBytes(MetadataJson(officialAssetUrl)), "application/json");
                if (uri == officialAssetUrl) return BytesResponse(scrcpyZip, "application/zip");
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
            var officialRoot = NewRoot(runtime, "official-defaults");
            using (var http = new HttpClient(officialHandler))
            using (var installer = new ToolInstaller(officialRoot, httpClient: http))
            {
                var result = await installer.InstallAsync(new[] { ToolKind.Adb, ToolKind.Scrcpy });
                Check(result.Installed.Count == 2, "official defaults: both tools installed via intercepted official URLs");
            }
            Check(officialHandler.Requests.Count == 3 &&
                  officialHandler.Requests.Contains(ToolLocator.DefaultAdbUrl) &&
                  officialHandler.Requests.Contains(ToolLocator.DefaultScrcpyReleaseApiUrl) &&
                  officialHandler.Requests.Contains(officialAssetUrl) &&
                  officialHandler.Requests.All(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)),
                "official defaults: only HTTPS official Google/GitHub URLs requested");
            Check(officialHandler.Requests.All(u => !u.Contains("evil", StringComparison.OrdinalIgnoreCase) && !u.Contains("mirror", StringComparison.OrdinalIgnoreCase)),
                "official defaults: no third-party mirror requested");

            var evilHandler = new RecordingHandler(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri == ToolLocator.DefaultScrcpyReleaseApiUrl)
                    return BytesResponse(Encoding.UTF8.GetBytes(MetadataJson("https://evil.example/scrcpy-win64-v5.1.zip")), "application/json");
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
            var evilRoot = NewRoot(runtime, "official-evil-asset");
            using (var http = new HttpClient(evilHandler))
            using (var installer = new ToolInstaller(evilRoot, httpClient: http))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Scrcpy }));
                Check(err is { Error: ToolInstallError.ApiInvalid, Tool: ToolKind.Scrcpy } && err.Detail == "host",
                    "official API metadata with third-party asset host is rejected (ApiInvalid host)");
            }
            Check(evilHandler.Requests.All(u => !u.Contains("evil.example", StringComparison.OrdinalIgnoreCase)),
                "third-party asset URL is never requested");
            Check(!Directory.Exists(Path.Combine(evilRoot, "scrcpy")) && !HasTempDirs(evilRoot), "rejected third-party asset leaves no files/temp");

            var nonLoopbackRoot = NewRoot(runtime, "non-loopback-http");
            using (var installer = new ToolInstaller(nonLoopbackRoot, adbUrl: new Uri("http://example.com/adb.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }));
                Check(err is { Error: ToolInstallError.Network } && err.Detail == "scheme", "plain HTTP non-loopback mirror is rejected");
            }
            Check(!Directory.Exists(Path.Combine(nonLoopbackRoot, "platform-tools")) && !HasTempDirs(nonLoopbackRoot), "rejected non-loopback mirror leaves no files/temp");

            Console.WriteLine("== both tools missing: install into isolated LOCALAPPDATA root ==");
            var rootBoth = NewRoot(runtime, "both-missing");
            var parentBoth = Path.GetDirectoryName(rootBoth)!;
            var beforeBoth = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, rootBoth);
            var beforeBothScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, rootBoth);
            Check(beforeBoth.NotFound && beforeBothScrcpy.NotFound, "both missing before install: both NotFound (no false ready)");
            server.Requests.Clear();
            var progressBoth = new SyncProgress();
            using (var installer = new ToolInstaller(rootBoth, adbUrl: new Uri(server.BaseUrl + "/adb.zip"), scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/scrcpy/latest")))
            {
                Eq(Path.GetFullPath(rootBoth), installer.ToolsRoot, "installer ToolsRoot equals isolated LOCALAPPDATA tools root");
                var result = await installer.InstallAsync(new[] { ToolKind.Adb, ToolKind.Scrcpy }, progressBoth);
                Check(result.Requested.SequenceEqual(new[] { ToolKind.Adb, ToolKind.Scrcpy }) && result.Installed.SequenceEqual(new[] { ToolKind.Adb, ToolKind.Scrcpy }),
                    "both missing: InstallAsync reports both requested and installed");
            }
            var adbInstalled = Path.Combine(rootBoth, "platform-tools", "adb.exe");
            var scrcpyInstalled = Path.Combine(rootBoth, "scrcpy", "scrcpy.exe");
            Check(File.Exists(adbInstalled) && File.Exists(scrcpyInstalled) && File.Exists(Path.Combine(rootBoth, "scrcpy", "scrcpy-server")),
                "both missing: adb.exe, scrcpy.exe and scrcpy-server installed");
            Check(IsUnder(adbInstalled, rootBoth) && IsUnder(scrcpyInstalled, rootBoth), "installed paths are inside isolated LOCALAPPDATA tools root");
            var parentDirs = Directory.GetDirectories(parentBoth).Select(Path.GetFileName).OrderBy(x => x).ToArray();
            Check(parentDirs.SequenceEqual(new[] { "tools" }), "only tools directory created inside isolated FancyADBMirror folder");
            Check(Directory.GetFiles(cleanApp).Length == 0, "clean app directory remains untouched");
            var adbAfter = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, rootBoth);
            var scrcpyAfter = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, rootBoth);
            Check(adbAfter is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } && string.Equals(adbAfter.Path, adbInstalled, StringComparison.OrdinalIgnoreCase),
                "both missing: installed adb passes version check and resolves from managed root");
            Check(scrcpyAfter is { NotFound: false, Source: "auto", Version: "scrcpy 5.1" } && string.Equals(scrcpyAfter.Path, scrcpyInstalled, StringComparison.OrdinalIgnoreCase),
                "both missing: installed scrcpy passes version check and resolves from managed root");
            var stages = progressBoth.Items.Select(p => p.Stage).Distinct().ToList();
            Check(new[] { ToolInstallStage.Downloading, ToolInstallStage.Extracting, ToolInstallStage.Verifying, ToolInstallStage.Installing, ToolInstallStage.Completed }.All(stages.Contains),
                "both missing: progress reports Downloading/Extracting/Verifying/Installing/Completed");
            Check(server.Requests.Contains("/adb.zip") && server.Requests.Contains("/scrcpy/latest") && server.Requests.Contains("/scrcpy.zip"),
                "both missing: local HTTP server received adb zip, scrcpy metadata and scrcpy zip requests");
            Check(!HasTempDirs(rootBoth), "both missing: no .staging/.backup temp directories left");

            Console.WriteLine("== only one tool missing ==");
            var rootOne = NewRoot(runtime, "one-missing");
            CopyFakeToolSet(fakeBin, Path.Combine(rootOne, "platform-tools"), includeAdb: true, includeScrcpy: false);
            var existingAdb = Path.Combine(rootOne, "platform-tools", "adb.exe");
            var existingAdbHash = SnapshotFile(existingAdb);
            var oneAdbBefore = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, rootOne);
            var oneScrcpyBefore = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, rootOne);
            Check(!oneAdbBefore.NotFound && oneScrcpyBefore.NotFound, "only one missing: adb found, scrcpy NotFound before install");
            server.Requests.Clear();
            using (var installer = new ToolInstaller(rootOne, adbUrl: new Uri(server.BaseUrl + "/adb.zip"), scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/scrcpy/latest")))
            {
                var result = await installer.InstallAsync(new[] { ToolKind.Scrcpy });
                Check(result.Installed.SequenceEqual(new[] { ToolKind.Scrcpy }), "only one missing: only scrcpy installed");
            }
            Check(server.Requests.Contains("/scrcpy/latest") && server.Requests.Contains("/scrcpy.zip") && !server.Requests.Contains("/adb.zip"),
                "only one missing: adb zip is not downloaded again");
            Eq(existingAdbHash, SnapshotFile(existingAdb), "only one missing: existing adb.exe unchanged");
            var oneScrcpyAfter = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, rootOne);
            Check(oneScrcpyAfter is { NotFound: false, Version: "scrcpy 5.1" } && File.Exists(Path.Combine(rootOne, "scrcpy", "scrcpy.exe")),
                "only one missing: scrcpy installed and passes version check");
            Check(!HasTempDirs(rootOne), "only one missing: no temp directories left");

            Console.WriteLine("== broken manual path ==");
            var rootBroken = NewRoot(runtime, "broken-manual");
            var missingManual = Path.Combine(runtime, "missing-manual", "adb.exe");
            var textManualDir = Path.Combine(runtime, "broken-manual-file");
            Directory.CreateDirectory(textManualDir);
            var textManual = Path.Combine(textManualDir, "adb.exe");
            File.WriteAllText(textManual, "not an executable");
            var manualBeforeMissing = await ToolLocator.ResolveAsync(ToolKind.Adb, missingManual, cleanApp, rootBroken);
            var manualBeforeText = await ToolLocator.ResolveAsync(ToolKind.Adb, textManual, cleanApp, rootBroken);
            Check(manualBeforeMissing is { NotFound: true, Error: ToolError.ManualFileMissing } && manualBeforeText is { NotFound: true, Error: ToolError.ManualNotRunnable },
                "broken manual paths are reported before install");
            using (var installer = new ToolInstaller(rootBroken, adbUrl: new Uri(server.BaseUrl + "/adb.zip"), scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/scrcpy/latest")))
            {
                var result = await installer.InstallAsync(new[] { ToolKind.Adb, ToolKind.Scrcpy });
                Check(result.Installed.Count == 2, "broken manual path: managed tools still install successfully");
            }
            var manualAfterMissing = await ToolLocator.ResolveAsync(ToolKind.Adb, missingManual, cleanApp, rootBroken);
            var manualAfterText = await ToolLocator.ResolveAsync(ToolKind.Adb, textManual, cleanApp, rootBroken);
            Check(manualAfterMissing is { NotFound: true, Error: ToolError.ManualFileMissing } && manualAfterText is { NotFound: true, Error: ToolError.ManualNotRunnable },
                "broken manual paths remain marked invalid after install (no silent fallback)");
            var autoAfterBroken = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, rootBroken);
            var autoAfterBrokenScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, rootBroken);
            Check(!autoAfterBroken.NotFound && !autoAfterBrokenScrcpy.NotFound && IsUnder(autoAfterBroken.Path!, rootBroken) && IsUnder(autoAfterBrokenScrcpy.Path!, rootBroken),
                "broken manual path: managed tools resolve when no manual path is configured");
            Check(!HasTempDirs(rootBroken), "broken manual path: no temp directories left");

            Console.WriteLine("== cancel / abort / 404 ==");
            var rootCancel = NewRoot(runtime, "cancel");
            using (var cts = new CancellationTokenSource())
            using (var installer = new ToolInstaller(rootCancel, adbUrl: new Uri(server.BaseUrl + "/slow.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }, new CancelOnDownloadingProgress(cts), cts.Token));
                Check(err is { Error: ToolInstallError.Cancelled, Tool: ToolKind.Adb } && err.Installed.Count == 0,
                    "cancel during download: ToolInstallError.Cancelled, nothing installed");
            }
            Check(!Directory.Exists(Path.Combine(rootCancel, "platform-tools")) && !HasTempDirs(rootCancel), "cancel: no target files and no temp directories left");

            var rootAbort = NewRoot(runtime, "abort");
            using (var installer = new ToolInstaller(rootAbort, adbUrl: new Uri(server.BaseUrl + "/abort.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }));
                Check(err is { Error: ToolInstallError.Network, Tool: ToolKind.Adb }, "aborted/truncated response: ToolInstallError.Network");
            }
            Check(!Directory.Exists(Path.Combine(rootAbort, "platform-tools")) && !HasTempDirs(rootAbort), "abort: no target files and no temp directories left");

            var root404 = NewRoot(runtime, "http-404");
            using (var installer = new ToolInstaller(root404, adbUrl: new Uri(server.BaseUrl + "/missing.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }));
                Check(err is { Error: ToolInstallError.HttpStatus, Tool: ToolKind.Adb, StatusCode: 404 }, "HTTP 404 zip: ToolInstallError.HttpStatus 404");
            }
            Check(!Directory.Exists(Path.Combine(root404, "platform-tools")) && !HasTempDirs(root404), "HTTP 404: no target files and no temp directories left");

            var rootApi404 = NewRoot(runtime, "api-404");
            using (var installer = new ToolInstaller(rootApi404, scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/api404")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Scrcpy }));
                Check(err is { Error: ToolInstallError.ApiUnavailable, Tool: ToolKind.Scrcpy, StatusCode: 404 }, "HTTP 404 release API: ToolInstallError.ApiUnavailable 404");
            }
            Check(!Directory.Exists(Path.Combine(rootApi404, "scrcpy")) && !HasTempDirs(rootApi404), "API 404: no target files and no temp directories left");

            Console.WriteLine("== invalid ZIP, path traversal, bad API metadata ==");
            var rootInvalid = NewRoot(runtime, "invalid-zip");
            using (var installer = new ToolInstaller(rootInvalid, adbUrl: new Uri(server.BaseUrl + "/invalid.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }));
                Check(err is { Error: ToolInstallError.ArchiveInvalid, Tool: ToolKind.Adb }, "invalid ZIP: ToolInstallError.ArchiveInvalid");
            }
            Check(!Directory.Exists(Path.Combine(rootInvalid, "platform-tools")) && !HasTempDirs(rootInvalid), "invalid ZIP: no target files and no temp directories left");

            var rootTraversal = NewRoot(runtime, "traversal");
            var traversalParent = Path.GetDirectoryName(rootTraversal)!;
            using (var installer = new ToolInstaller(rootTraversal, adbUrl: new Uri(server.BaseUrl + "/traversal.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }));
                Check(err is { Error: ToolInstallError.ArchiveUnsafe, Tool: ToolKind.Adb }, "path traversal ZIP (../evil.txt): ToolInstallError.ArchiveUnsafe");
            }
            Check(!File.Exists(Path.Combine(traversalParent, "evil.txt")) && !File.Exists(Path.Combine(runtime, "evil.txt")) &&
                  !Directory.Exists(Path.Combine(rootTraversal, "platform-tools")) && !HasTempDirs(rootTraversal),
                "path traversal: no file escaped tools root, no target/temp left");

            var rootTraversalAbs = NewRoot(runtime, "traversal-abs");
            using (var installer = new ToolInstaller(rootTraversalAbs, adbUrl: new Uri(server.BaseUrl + "/traversal-abs.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }));
                Check(err is { Error: ToolInstallError.ArchiveUnsafe, Tool: ToolKind.Adb }, "absolute path ZIP (/abs-evil.txt): ToolInstallError.ArchiveUnsafe");
            }
            Check(!File.Exists(Path.Combine(Path.GetPathRoot(rootTraversalAbs)!, "abs-evil.txt")) && !HasTempDirs(rootTraversalAbs),
                "absolute path ZIP: no file escaped, no temp left");

            var rootBadApi = NewRoot(runtime, "bad-api-json");
            using (var installer = new ToolInstaller(rootBadApi, scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/badapi-json")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Scrcpy }));
                Check(err is { Error: ToolInstallError.ApiInvalid, Tool: ToolKind.Scrcpy }, "invalid release API JSON: ToolInstallError.ApiInvalid");
            }
            var rootBadApiHttp = NewRoot(runtime, "bad-api-http");
            using (var installer = new ToolInstaller(rootBadApiHttp, scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/badapi-http")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Scrcpy }));
                Check(err is { Error: ToolInstallError.ApiInvalid, Tool: ToolKind.Scrcpy }, "release API asset with non-loopback HTTP URL is rejected");
            }
            var rootBadApiMissing = NewRoot(runtime, "bad-api-missing");
            using (var installer = new ToolInstaller(rootBadApiMissing, scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/badapi-missing")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Scrcpy }));
                Check(err is { Error: ToolInstallError.ApiAssetMissing, Tool: ToolKind.Scrcpy }, "release API without scrcpy-win64 asset: ToolInstallError.ApiAssetMissing");
            }
            Check(!HasTempDirs(rootBadApi) && !HasTempDirs(rootBadApiHttp) && !HasTempDirs(rootBadApiMissing), "bad API metadata: no temp directories left");

            Console.WriteLine("== version verification after extraction and rollback ==");
            var rootVerify = NewRoot(runtime, "verify-fail");
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE", "fail");
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH", "verify-fail");
            using (var installer = new ToolInstaller(rootVerify, adbUrl: new Uri(server.BaseUrl + "/adb.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }));
                Check(err is { Error: ToolInstallError.VerificationFailed, Tool: ToolKind.Adb }, "extracted adb failing version check: ToolInstallError.VerificationFailed");
            }
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE", "ok");
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH", "");
            Check(!Directory.Exists(Path.Combine(rootVerify, "platform-tools")) && !HasTempDirs(rootVerify), "verification failure: no target files and no temp directories left");

            var rootRollback = NewRoot(runtime, "rollback");
            CopyFakeToolSet(fakeBin, Path.Combine(rootRollback, "platform-tools"), includeAdb: true, includeScrcpy: false);
            var oldAdb = Path.Combine(rootRollback, "platform-tools", "adb.exe");
            var oldAdbHash = SnapshotFile(oldAdb);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE", "fail");
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH", "platform-tools");
            using (var installer = new ToolInstaller(rootRollback, adbUrl: new Uri(server.BaseUrl + "/adb.zip")))
            {
                var err = await ExpectInstallError(() => installer.InstallAsync(new[] { ToolKind.Adb }));
                Check(err is { Error: ToolInstallError.VerificationFailed, Tool: ToolKind.Adb }, "post-swap verification failure: ToolInstallError.VerificationFailed");
            }
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE", "ok");
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH", "");
            Check(File.Exists(oldAdb) && SnapshotFile(oldAdb) == oldAdbHash, "failed upgrade restores previous adb.exe");
            var rollbackResolved = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, rootRollback);
            Check(rollbackResolved is { NotFound: false, Version: "ADB 1.0.41" }, "restored adb.exe still passes version check");
            Check(!HasTempDirs(rootRollback), "rollback: no .staging/.backup temp directories left");

            Console.WriteLine("== repeated download launch / retry ==");
            var rootRepeat = NewRoot(runtime, "repeat");
            using (var installer = new ToolInstaller(rootRepeat, adbUrl: new Uri(server.BaseUrl + "/adb.zip"), scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/scrcpy/latest")))
            {
                var first = await installer.InstallAsync(new[] { ToolKind.Adb, ToolKind.Scrcpy });
                Check(first.Installed.Count == 2, "repeat: first install succeeds");
                server.Requests.Clear();
                var second = await installer.InstallAsync(new[] { ToolKind.Adb, ToolKind.Scrcpy });
                Check(second.Installed.Count == 2, "repeat: second install succeeds");
            }
            Check(server.Requests.Contains("/adb.zip") && server.Requests.Contains("/scrcpy/latest") && server.Requests.Contains("/scrcpy.zip"),
                "repeat: second launch downloads both packages again");
            var repeatAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, rootRepeat);
            var repeatScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, rootRepeat);
            Check(repeatAdb is { NotFound: false, Version: "ADB 1.0.41" } && repeatScrcpy is { NotFound: false, Version: "scrcpy 5.1" },
                "repeat: both tools still pass version checks after reinstall");
            Check(!HasTempDirs(rootRepeat), "repeat: no temp directories left after reinstall");

            // Retry after a cancelled download.
            server.Requests.Clear();
            using (var installer = new ToolInstaller(rootCancel, adbUrl: new Uri(server.BaseUrl + "/adb.zip")))
            {
                var retry = await installer.InstallAsync(new[] { ToolKind.Adb });
                Check(retry.Installed.SequenceEqual(new[] { ToolKind.Adb }), "retry after cancel succeeds");
            }
            var retryResolved = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, rootCancel);
            Check(retryResolved is { NotFound: false, Version: "ADB 1.0.41" } && !HasTempDirs(rootCancel), "retry after cancel: adb works and no temp left");
        }
        catch (Exception ex)
        {
            Failures.Add("unexpected exception: " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine("  FAIL unexpected exception: " + ex);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE", oldMode);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH", oldMatch);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_LOG", oldLog);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_STATE", oldState);
        }

        Check(SnapshotTree(realManagedRoot) == realManagedBefore, "real %LOCALAPPDATA%\\FancyADBMirror tree (settings/tools) untouched");
        Check(SnapshotFile(Path.Combine(realManagedRoot, "settings.json")) == realSettingsBefore, "real user settings file untouched");

        Console.WriteLine($"QA downloader checks: passed={_passed}, failed={Failures.Count}");
        foreach (var failure in Failures) Console.WriteLine("  FAILED: " + failure);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static async Task<ToolInstallException?> ExpectInstallError(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (ToolInstallException ex)
        {
            return ex;
        }
    }
}
