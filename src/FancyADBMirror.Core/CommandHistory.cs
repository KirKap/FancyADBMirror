namespace FancyADBMirror.Core;

/// <summary>История запусков одного устройства: не более 100 команд, последовательные дубликаты объединяются, вероятные секреты не записываются.</summary>
public sealed class CommandHistory
{
    public const int Capacity = 100;
    private readonly List<string> _items = new();

    public IReadOnlyList<string> Items => _items;

    public bool Add(string? command)
    {
        if (!ShellCommand.TryNormalize(command, out var normalized)) return false;
        if (ShellCommand.LooksSensitive(normalized)) return false;
        if (_items.Count > 0 && string.Equals(_items[^1], normalized, StringComparison.Ordinal)) return false;
        _items.Add(normalized);
        if (_items.Count > Capacity) _items.RemoveRange(0, _items.Count - Capacity);
        return true;
    }
}

/// <summary>Навигация ↑/↓ по истории с восстановлением черновика при ↓ за последней командой.</summary>
public sealed class CommandHistoryNavigator
{
    private readonly CommandHistory _history;
    private int _index = -1;
    private string _draft = string.Empty;
    private bool _hasDraft;

    public CommandHistoryNavigator(CommandHistory history) => _history = history;

    public bool IsBrowsing => _index >= 0;
    public string Draft => _draft;

    public void Reset()
    {
        _index = -1;
        _draft = string.Empty;
        _hasDraft = false;
    }

    public string? Up(string? currentText)
    {
        var items = _history.Items;
        if (items.Count == 0) return null;
        if (_index < 0)
        {
            _draft = currentText ?? string.Empty;
            _hasDraft = true;
            _index = items.Count - 1;
            return items[_index];
        }
        if (_index >= items.Count) _index = items.Count - 1;
        if (_index > 0) _index--;
        return items[_index];
    }

    public string? Down(string? currentText)
    {
        var items = _history.Items;
        if (_index < 0) return null;
        if (_index < items.Count - 1)
        {
            _index++;
            return items[_index];
        }
        var draft = _hasDraft ? _draft : string.Empty;
        Reset();
        return draft;
    }
}
