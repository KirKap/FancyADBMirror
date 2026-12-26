using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FancyADBMirror.Core;

public enum ToolInstallStage
{
    Preparing,
    ResolvingRelease,
    Downloading,
    Extracting,
    Verifying,
    Installing,
    Completed,
}

/// <summary>Этап установки одного инструмента. Тексты интерфейса строятся в UI по коду этапа.</summary>
public sealed record ToolInstallProgress(ToolKind Tool, ToolInstallStage Stage, long BytesReceived = 0, long? TotalBytes = null)
{
    public double? Fraction => Stage == ToolInstallStage.Downloading && TotalBytes is > 0
        ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0d, 1d)
        : null;
}

public enum ToolInstallError
{
    Cancelled,
    Network,
    Timeout,
    HttpStatus,
    ApiUnavailable,
    ApiInvalid,
    ApiAssetMissing,
    TooLarge,
    ArchiveInvalid,
    ArchiveUnsafe,
    RequiredFilesMissing,
    VerificationFailed,
    Io,
}

public sealed class ToolInstallException : Exception
{
    public ToolInstallError Error { get; }
    public ToolKind? Tool { get; }
    public IReadOnlyList<ToolKind> Installed { get; }
    public int? StatusCode { get; }
    /// <summary>Безопасная техническая деталь: имя exe/файла, статус или короткий код; не содержит путей пользователя.</summary>
    public string? Detail { get; }

    public ToolInstallException(
        ToolInstallError error,
        ToolKind? tool = null,
        IReadOnlyList<ToolKind>? installed = null,
        int? statusCode = null,
        string? detail = null,
        Exception? inner = null)
        : base($"{error}:{tool}:{detail}", inner)
    {
        Error = error;
        Tool = tool;
        Installed = installed ?? Array.Empty<ToolKind>();
        StatusCode = statusCode;
        Detail = detail;
    }
}

public sealed record ToolInstallResult(IReadOnlyList<ToolKind> Requested, IReadOnlyList<ToolKind> Installed);

/// <summary>
/// Загружает официальные platform-tools и scrcpy в пользовательскую папку %LOCALAPPDATA%\FancyADBMirror\tools
/// без прав администратора. Временные файлы находятся в той же папке и удаляются при любом исходе.
/// </summary>
public sealed class ToolInstaller : IDisposable
{
    public static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(25);
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(25);
    public const long MaxDownloadBytes = 256L * 1024 * 1024;
    public const long MaxExtractedBytes = 300L * 1024 * 1024;
    public const int MaxArchiveEntries = 4000;
    public const int MaxMetadataBytes = 2 * 1024 * 1024;
    private const string UserAgent = "FancyADBMirror/1.0";

    private static readonly Regex ScrcpyAssetName = new(@"^scrcpy-win64-v\d+(?:\.\d+)*\.zip$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Uri _adbUrl;
    private readonly Uri _scrcpyApiUrl;
    private readonly bool _officialAdb;
    private readonly bool _officialScrcpyApi;

    public string ToolsRoot { get; }

    public ToolInstaller(
        string? localToolsRoot = null,
        HttpClient? httpClient = null,
        Uri? adbUrl = null,
        Uri? scrcpyReleaseApiUrl = null)
    {
        ToolsRoot = ToolLocator.GetLocalToolsRoot(localToolsRoot);
        _adbUrl = adbUrl ?? new Uri(ToolLocator.DefaultAdbUrl);
        _scrcpyApiUrl = scrcpyReleaseApiUrl ?? new Uri(ToolLocator.DefaultScrcpyReleaseApiUrl);
        _officialAdb = adbUrl is null;
        _officialScrcpyApi = scrcpyReleaseApiUrl is null;
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            // Системный прокси и стандартные перенаправления; общий таймаут контролируется на каждом этапе.
            var handler = new HttpClientHandler
            {
                UseProxy = true,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttp = true;
        }
    }

    public async Task<ToolInstallResult> InstallAsync(IEnumerable<ToolKind> tools, IProgress<ToolInstallProgress>? progress = null, CancellationToken ct = default)
    {
        var requested = tools.Distinct().OrderBy(k => k == ToolKind.Adb ? 0 : 1).ToList();
        var installed = new List<ToolKind>();
        foreach (var tool in requested)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await InstallOneAsync(tool, progress, ct).ConfigureAwait(false);
                installed.Add(tool);
                progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.Completed));
            }
            catch (ToolInstallException ex)
            {
                throw new ToolInstallException(ex.Error, ex.Tool ?? tool, installed, ex.StatusCode, ex.Detail, ex);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw new ToolInstallException(ToolInstallError.Cancelled, tool, installed, detail: "cancelled");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ToolInstallException(ToolInstallError.Io, tool, installed, detail: ex.GetType().Name, inner: ex);
            }
        }
        return new ToolInstallResult(requested, installed);
    }

    private async Task InstallOneAsync(ToolKind tool, IProgress<ToolInstallProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.Preparing));
        var stagingRoot = Path.Combine(ToolsRoot, ".staging-" + Guid.NewGuid().ToString("N"));
        var extractDir = Path.Combine(stagingRoot, "content");
        var backupDir = Path.Combine(ToolsRoot, ".backup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(extractDir);

            Uri packageUrl;
            if (tool == ToolKind.Adb)
            {
                ValidateConfiguredEndpoint(_adbUrl, _officialAdb, tool);
                packageUrl = _adbUrl;
            }
            else
            {
                progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.ResolvingRelease));
                packageUrl = await ResolveScrcpyPackageUrlAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            var zipPath = Path.Combine(stagingRoot, tool == ToolKind.Adb ? "platform-tools.zip" : "scrcpy.zip");
            await DownloadFileAsync(packageUrl, zipPath, tool, progress, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.Extracting));
            await ExtractRuntimeFilesAsync(tool, zipPath, extractDir, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.Verifying));
            var stagedExe = Path.Combine(extractDir, ToolLocator.ExeName(tool));
            var stagedVersion = await ToolLocator.GetVersionAsync(tool, stagedExe, ct).ConfigureAwait(false);
            if (stagedVersion is null)
                throw new ToolInstallException(ToolInstallError.VerificationFailed, tool, detail: ToolLocator.ExeName(tool));

            ct.ThrowIfCancellationRequested();
            progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.Installing));
            await SwapIntoPlaceAsync(tool, extractDir, backupDir).ConfigureAwait(false);
            TryDeleteDirectory(backupDir);
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
        }
    }

    // ───────────────────────── официальные источники и метаданные ─────────────────────────

    private async Task<Uri> ResolveScrcpyPackageUrlAsync(CancellationToken ct)
    {
        ValidateConfiguredEndpoint(_scrcpyApiUrl, _officialScrcpyApi, ToolKind.Scrcpy);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(HeaderTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, _scrcpyApiUrl);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex) { throw new ToolInstallException(ToolInstallError.Timeout, ToolKind.Scrcpy, detail: "api", inner: ex); }
        catch (HttpRequestException ex) { throw new ToolInstallException(ToolInstallError.Network, ToolKind.Scrcpy, detail: "api", inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new ToolInstallException(ToolInstallError.ApiUnavailable, ToolKind.Scrcpy, statusCode: (int)response.StatusCode);
            var metadata = await ReadMetadataBytesAsync(response, ct).ConfigureAwait(false);
            try
            {
                using var doc = JsonDocument.Parse(metadata);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                    throw new ToolInstallException(ToolInstallError.ApiInvalid, ToolKind.Scrcpy, detail: "assets");
                var tag = root.TryGetProperty("tag_name", out var tagEl) && tagEl.ValueKind == JsonValueKind.String ? tagEl.GetString() : null;
                Uri? exact = null, fallback = null;
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object) continue;
                    if (!asset.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String) continue;
                    if (!asset.TryGetProperty("browser_download_url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String) continue;
                    var name = nameEl.GetString() ?? string.Empty;
                    var url = urlEl.GetString();
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    if (!string.IsNullOrEmpty(tag) && name.Equals($"scrcpy-win64-{tag}.zip", StringComparison.OrdinalIgnoreCase))
                    {
                        exact = ValidateScrcpyAssetUrl(url);
                        break;
                    }
                    if (fallback is null && ScrcpyAssetName.IsMatch(name))
                        fallback = ValidateScrcpyAssetUrl(url);
                }
                var selected = exact ?? fallback;
                if (selected is null)
                    throw new ToolInstallException(ToolInstallError.ApiAssetMissing, ToolKind.Scrcpy, detail: "scrcpy-win64");
                return selected;
            }
            catch (JsonException ex)
            {
                throw new ToolInstallException(ToolInstallError.ApiInvalid, ToolKind.Scrcpy, detail: "json", inner: ex);
            }
            catch (UriFormatException ex)
            {
                throw new ToolInstallException(ToolInstallError.ApiInvalid, ToolKind.Scrcpy, detail: "url", inner: ex);
            }
        }
    }

    private Uri ValidateScrcpyAssetUrl(string raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            throw new ToolInstallException(ToolInstallError.ApiInvalid, ToolKind.Scrcpy, detail: "url");
        if (_officialScrcpyApi)
        {
            if (uri.Scheme != Uri.UriSchemeHttps
                || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || !uri.AbsolutePath.StartsWith("/Genymobile/scrcpy/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new ToolInstallException(ToolInstallError.ApiInvalid, ToolKind.Scrcpy, detail: "host");
        }
        else if (!IsAllowedTransport(uri))
        {
            throw new ToolInstallException(ToolInstallError.ApiInvalid, ToolKind.Scrcpy, detail: "scheme");
        }
        return uri;
    }

    private void ValidateConfiguredEndpoint(Uri uri, bool official, ToolKind tool)
    {
        if (!IsAllowedTransport(uri))
            throw new ToolInstallException(ToolInstallError.Network, tool, detail: "scheme");
        if (!official) return;
        if (tool == ToolKind.Adb)
        {
            if (uri.Scheme != Uri.UriSchemeHttps
                || !uri.Host.Equals("dl.google.com", StringComparison.OrdinalIgnoreCase)
                || !uri.AbsolutePath.Equals("/android/repository/platform-tools-latest-windows.zip", StringComparison.OrdinalIgnoreCase))
                throw new ToolInstallException(ToolInstallError.Network, tool, detail: "host");
        }
        else if (uri.Scheme != Uri.UriSchemeHttps
                 || !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
                 || !uri.AbsolutePath.Equals("/repos/Genymobile/scrcpy/releases/latest", StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolInstallException(ToolInstallError.ApiInvalid, tool, detail: "host");
        }
    }

    private static bool IsAllowedTransport(Uri uri)
    {
        if (!uri.IsAbsoluteUri) return false;
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        return uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback; // локальный тестовый сервер
    }

    // ───────────────────────── загрузка ─────────────────────────

    private async Task DownloadFileAsync(Uri uri, string destPath, ToolKind tool, IProgress<ToolInstallProgress>? progress, CancellationToken ct)
    {
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(HeaderTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex) { throw new ToolInstallException(ToolInstallError.Timeout, tool, detail: "headers", inner: ex); }
        catch (HttpRequestException ex) { throw new ToolInstallException(ToolInstallError.Network, tool, detail: "headers", inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new ToolInstallException(ToolInstallError.HttpStatus, tool, statusCode: (int)response.StatusCode);
            var declared = response.Content.Headers.ContentLength;
            if (declared is > MaxDownloadBytes)
                throw new ToolInstallException(ToolInstallError.TooLarge, tool, detail: "content-length");

            long? total = declared is > 0 ? declared : null;
            progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.Downloading, 0, total));

            Stream source;
            try
            {
                source = await response.Content.ReadAsStreamAsync(headerCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException ex) { throw new ToolInstallException(ToolInstallError.Timeout, tool, detail: "stream", inner: ex); }
            catch (HttpRequestException ex) { throw new ToolInstallException(ToolInstallError.Network, tool, detail: "stream", inner: ex); }

            using (source)
            using (var file = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                long received = 0;
                var lastReport = Stopwatch.StartNew();
                while (true)
                {
                    var read = await ReadNetworkAsync(source, buffer, tool, ct).ConfigureAwait(false);
                    if (read == 0) break;
                    received += read;
                    if (received > MaxDownloadBytes)
                        throw new ToolInstallException(ToolInstallError.TooLarge, tool, detail: "stream");
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    if (lastReport.ElapsedMilliseconds >= 100)
                    {
                        progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.Downloading, received, total));
                        lastReport.Restart();
                    }
                }
                await file.FlushAsync(ct).ConfigureAwait(false);
                if (total is > 0 && received != total.Value)
                    throw new ToolInstallException(ToolInstallError.Network, tool, detail: "truncated");
                progress?.Report(new ToolInstallProgress(tool, ToolInstallStage.Downloading, received, total ?? received));
            }
        }
    }

    private async Task<byte[]> ReadMetadataBytesAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var declared = response.Content.Headers.ContentLength;
        if (declared is > MaxMetadataBytes)
            throw new ToolInstallException(ToolInstallError.ApiInvalid, ToolKind.Scrcpy, detail: "metadata-size");
        Stream stream;
        try
        {
            stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex) { throw new ToolInstallException(ToolInstallError.Timeout, ToolKind.Scrcpy, detail: "metadata", inner: ex); }
        catch (HttpRequestException ex) { throw new ToolInstallException(ToolInstallError.Network, ToolKind.Scrcpy, detail: "metadata", inner: ex); }
        using (stream)
        using (var ms = new MemoryStream())
        {
            var buffer = new byte[16384];
            while (true)
            {
                var read = await ReadNetworkAsync(stream, buffer, ToolKind.Scrcpy, ct).ConfigureAwait(false);
                if (read == 0) break;
                if (ms.Length + read > MaxMetadataBytes)
                    throw new ToolInstallException(ToolInstallError.ApiInvalid, ToolKind.Scrcpy, detail: "metadata-size");
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }
    }

    private static async Task<int> ReadNetworkAsync(Stream stream, Memory<byte> buffer, ToolKind tool, CancellationToken ct)
    {
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(ReadTimeout);
        try
        {
            return await stream.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex) { throw new ToolInstallException(ToolInstallError.Timeout, tool, detail: "read", inner: ex); }
        catch (IOException ex) { throw new ToolInstallException(ToolInstallError.Network, tool, detail: "read", inner: ex); }
        catch (HttpRequestException ex) { throw new ToolInstallException(ToolInstallError.Network, tool, detail: "read", inner: ex); }
    }

    // ───────────────────────── архив и атомарная установка ─────────────────────────

    private static async Task ExtractRuntimeFilesAsync(ToolKind tool, string zipPath, string extractDir, CancellationToken ct)
    {
        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(zipPath);
        }
        catch (InvalidDataException ex)
        {
            throw new ToolInstallException(ToolInstallError.ArchiveInvalid, tool, detail: "open", inner: ex);
        }

        using (archive)
        {
            // Сначала проверяем весь архив: небезопасные пути и превышение лимитов отклоняются до записи файлов.
            var entries = new List<(ZipArchiveEntry Entry, string[] Segments, string Name)>();
            long declaredTotal = 0;
            foreach (var entry in archive.Entries)
            {
                if (entries.Count >= MaxArchiveEntries)
                    throw new ToolInstallException(ToolInstallError.ArchiveInvalid, tool, detail: "entries");
                var raw = entry.FullName.Replace('\\', '/');
                if (raw.StartsWith('/') || raw.Contains(':') || raw.Contains('\0'))
                    throw new ToolInstallException(ToolInstallError.ArchiveUnsafe, tool, detail: raw);
                var segments = raw.Split('/');
                if (segments.Any(s => s == ".."))
                    throw new ToolInstallException(ToolInstallError.ArchiveUnsafe, tool, detail: raw);
                if (entry.Length > MaxExtractedBytes || (declaredTotal += entry.Length) > MaxExtractedBytes)
                    throw new ToolInstallException(ToolInstallError.ArchiveInvalid, tool, detail: "size");
                entries.Add((entry, segments, segments.Length > 0 ? segments[^1] : string.Empty));
            }

            var selected = new List<(ZipArchiveEntry Entry, string Name)>();
            if (tool == ToolKind.Adb)
            {
                foreach (var item in entries)
                {
                    if (item.Segments.Length != 2 || !item.Segments[0].Equals("platform-tools", StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsRuntimeName(tool, item.Name)) selected.Add((item.Entry, item.Name));
                }
                if (!selected.Any(x => x.Name.Equals("adb.exe", StringComparison.OrdinalIgnoreCase)))
                    throw new ToolInstallException(ToolInstallError.RequiredFilesMissing, tool, detail: "adb.exe");
            }
            else
            {
                var scrcpyExe = entries.FirstOrDefault(x => x.Segments.Length == 2 && x.Name.Equals("scrcpy.exe", StringComparison.OrdinalIgnoreCase));
                if (scrcpyExe.Entry is null)
                    throw new ToolInstallException(ToolInstallError.RequiredFilesMissing, tool, detail: "scrcpy.exe");
                var root = scrcpyExe.Segments[0];
                foreach (var item in entries)
                {
                    if (item.Segments.Length != 2 || !item.Segments[0].Equals(root, StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsRuntimeName(tool, item.Name) || item.Name.Equals("scrcpy-server", StringComparison.OrdinalIgnoreCase))
                        selected.Add((item.Entry, item.Name));
                }
                if (!selected.Any(x => x.Name.Equals("scrcpy-server", StringComparison.OrdinalIgnoreCase)))
                    throw new ToolInstallException(ToolInstallError.RequiredFilesMissing, tool, detail: "scrcpy-server");
            }

            var extractFull = Path.GetFullPath(extractDir);
            var prefix = extractFull.EndsWith(Path.DirectorySeparatorChar) ? extractFull : extractFull + Path.DirectorySeparatorChar;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long writtenTotal = 0;
            foreach (var (entry, name) in selected)
            {
                ct.ThrowIfCancellationRequested();
                if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || name.Contains(':') || name is "." or "..")
                    throw new ToolInstallException(ToolInstallError.ArchiveUnsafe, tool, detail: name);
                var dest = Path.GetFullPath(Path.Combine(extractFull, name));
                if (!dest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new ToolInstallException(ToolInstallError.ArchiveUnsafe, tool, detail: name);
                if (!seen.Add(name))
                    throw new ToolInstallException(ToolInstallError.ArchiveInvalid, tool, detail: "duplicate:" + name);

                using var input = entry.Open();
                using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var buffer = new byte[81920];
                while (true)
                {
                    var read = await ReadZipAsync(input, buffer, ct).ConfigureAwait(false);
                    if (read == 0) break;
                    writtenTotal += read;
                    if (writtenTotal > MaxExtractedBytes)
                        throw new ToolInstallException(ToolInstallError.ArchiveInvalid, tool, detail: "size");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }
        }
    }

    private static bool IsRuntimeName(ToolKind tool, string name)
    {
        if (tool == ToolKind.Adb && name.Equals("adb.exe", StringComparison.OrdinalIgnoreCase)) return true;
        if (tool == ToolKind.Scrcpy && name.Equals("scrcpy.exe", StringComparison.OrdinalIgnoreCase)) return true;
        return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<int> ReadZipAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        try
        {
            return await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new ToolInstallException(ToolInstallError.ArchiveInvalid, detail: "entry", inner: ex);
        }
        catch (IOException ex)
        {
            throw new ToolInstallException(ToolInstallError.ArchiveInvalid, detail: "entry-io", inner: ex);
        }
    }

    private async Task SwapIntoPlaceAsync(ToolKind tool, string extractDir, string backupDir)
    {
        var target = ToolLocator.ManagedToolDirectory(tool, ToolsRoot);
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var movedOld = false;
        var placedNew = false;
        try
        {
            if (Directory.Exists(target))
            {
                Directory.Move(target, backupDir);
                movedOld = true;
            }
            Directory.Move(extractDir, target);
            placedNew = true;

            var verified = await ToolLocator.GetVersionAsync(tool, Path.Combine(target, ToolLocator.ExeName(tool)), CancellationToken.None).ConfigureAwait(false);
            if (verified is null)
                throw new ToolInstallException(ToolInstallError.VerificationFailed, tool, detail: ToolLocator.ExeName(tool));
        }
        catch
        {
            if (placedNew)
            {
                TryDeleteDirectory(target);
                placedNew = false;
            }
            if (movedOld && Directory.Exists(backupDir) && !Directory.Exists(target))
            {
                try
                {
                    Directory.Move(backupDir, target);
                    movedOld = false;
                }
                catch
                {
                    // Если восстановить старую папку не удалось, не удаляем резервную копию.
                }
            }
            if (movedOld && Directory.Exists(backupDir)) throw new ToolInstallException(ToolInstallError.Io, tool, detail: "restore");
            TryDeleteDirectory(backupDir);
            throw;
        }
        if (movedOld) TryDeleteDirectory(backupDir);
    }

    private static void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(40);
            }
        }
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
