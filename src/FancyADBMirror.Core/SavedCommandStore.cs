using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FancyADBMirror.Core;

public enum SavedCommandAddResult
{
    Added,
    Duplicate,
    Invalid,
    Failed,
}

public enum SavedCommandRemoveResult
{
    Removed,
    NotFound,
    Failed,
}

/// <summary>
/// Локальное общее для пользователя хранилище сохранённых команд: только команды, без serial и результатов.
/// Файл шифруется DPAPI CurrentUser и заменяется атомарно; сетевого взаимодействия нет.
/// </summary>
public sealed class SavedCommandStore
{
    public const string DirectoryEnv = "FANCYADBMIRROR_CONSOLE_STORE";
    public const string FileName = "saved-commands.dat";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class Payload
    {
        public int Version { get; set; } = 1;
        public List<string> Commands { get; set; } = new();
    }

    private readonly object _gate = new();
    private readonly List<string> _items = new();

    public string DirectoryPath { get; }
    public string FilePath => Path.Combine(DirectoryPath, FileName);
    public bool CorruptOnLoad { get; private set; }

    public SavedCommandStore(string directoryPath)
    {
        DirectoryPath = Path.GetFullPath(directoryPath);
    }

    /// <summary>Обычный режим — LocalAppData\FancyADBMirror\console; FANCYADBMIRROR_CONSOLE_STORE — только для тестов/QA.</summary>
    public static SavedCommandStore ForApp()
    {
        var raw = Environment.GetEnvironmentVariable(DirectoryEnv);
        var dir = !string.IsNullOrWhiteSpace(raw)
            ? Path.GetFullPath(raw)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FancyADBMirror", "console");
        return new SavedCommandStore(dir);
    }

    public IReadOnlyList<string> Items
    {
        get { lock (_gate) return _items.ToArray(); }
    }

    public bool Contains(string? raw)
    {
        if (!ShellCommand.TryNormalize(raw, out var normalized)) return false;
        lock (_gate) return _items.Contains(normalized, StringComparer.Ordinal);
    }

    public IReadOnlyList<string> Load()
    {
        lock (_gate)
        {
            _items.Clear();
            CorruptOnLoad = false;
            if (!File.Exists(FilePath)) return _items.ToArray();
            try
            {
                var encrypted = File.ReadAllBytes(FilePath);
                var plain = DpapiProtector.Unprotect(encrypted);
                var payload = JsonSerializer.Deserialize<Payload>(plain);
                if (payload is null || payload.Version != 1 || payload.Commands is null)
                    throw new JsonException("Invalid saved command payload");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var raw in payload.Commands)
                {
                    if (!ShellCommand.TryNormalize(raw, out var normalized)) continue;
                    if (seen.Add(normalized)) _items.Add(normalized);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or NotSupportedException)
            {
                _items.Clear();
                CorruptOnLoad = true;
            }
            return _items.ToArray();
        }
    }

    public SavedCommandAddResult Add(string? raw)
    {
        if (!ShellCommand.TryNormalize(raw, out var normalized)) return SavedCommandAddResult.Invalid;
        lock (_gate)
        {
            if (_items.Contains(normalized, StringComparer.Ordinal)) return SavedCommandAddResult.Duplicate;
            var backup = _items.ToList();
            _items.Insert(0, normalized);
            try
            {
                SaveLocked();
                return SavedCommandAddResult.Added;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
            {
                _items.Clear();
                _items.AddRange(backup);
                return SavedCommandAddResult.Failed;
            }
        }
    }

    public SavedCommandRemoveResult Remove(string? raw)
    {
        if (!ShellCommand.TryNormalize(raw, out var normalized)) return SavedCommandRemoveResult.NotFound;
        lock (_gate)
        {
            var index = _items.IndexOf(normalized);
            if (index < 0) return SavedCommandRemoveResult.NotFound;
            var backup = _items.ToList();
            _items.RemoveAt(index);
            try
            {
                SaveLocked();
                return SavedCommandRemoveResult.Removed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
            {
                _items.Clear();
                _items.AddRange(backup);
                return SavedCommandRemoveResult.Failed;
            }
        }
    }

    private void SaveLocked()
    {
        Directory.CreateDirectory(DirectoryPath);
        var payload = new Payload { Version = 1, Commands = _items.ToList() };
        var plain = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var encrypted = DpapiProtector.Protect(plain);
        var tmp = Path.Combine(DirectoryPath, "." + FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, FilePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
