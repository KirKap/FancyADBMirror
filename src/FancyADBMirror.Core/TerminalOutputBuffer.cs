using System.Text;

namespace FancyADBMirror.Core;

public enum TerminalLineKind
{
    Echo,
    Stdout,
    Stderr,
    StatusSuccess,
    StatusError,
    StatusWarning,
    StatusMuted,
}

public sealed record TerminalLine(TerminalLineKind Kind, string Text, string? RightText = null);

/// <summary>
/// Журнал вывода терминала: хранит строки в порядке поступления, ограничивает журнал
/// 10 000 строками и 4 МиБ, при переполнении удаляет ранние строки и выставляет Truncated.
/// </summary>
public sealed class TerminalOutputBuffer
{
    public const int MaxLines = 10000;
    public const int MaxBytes = 4 * 1024 * 1024;

    private readonly LinkedList<TerminalLine> _lines = new();
    private readonly StringBuilder _pendingOut = new();
    private readonly StringBuilder _pendingErr = new();
    private long _bytes;

    public bool Truncated { get; private set; }
    public int LineCount => _lines.Count;
    public long ByteCount => _bytes;

    public event Action<TerminalLine>? LineAdded;
    public event Action<int>? LinesRemoved;
    public event Action? Cleared;

    public static string DisplayText(TerminalLine line) => line.Kind switch
    {
        TerminalLineKind.Echo => "$ " + line.Text,
        TerminalLineKind.Stderr => "stderr: " + line.Text,
        TerminalLineKind.StatusSuccess or TerminalLineKind.StatusError or TerminalLineKind.StatusWarning or TerminalLineKind.StatusMuted
            => line.RightText is null ? line.Text : line.Text + "  " + line.RightText,
        _ => line.Text,
    };

    public void AppendOutput(bool isError, string? chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;
        var pending = isError ? _pendingErr : _pendingOut;
        foreach (var ch in chunk)
        {
            if (ch == '\n')
            {
                var text = pending.ToString();
                if (text.EndsWith('\r')) text = text[..^1];
                pending.Clear();
                AppendLine(new TerminalLine(isError ? TerminalLineKind.Stderr : TerminalLineKind.Stdout, text));
                continue;
            }
            pending.Append(ch);
            if (pending.Length >= MaxBytes)
            {
                var text = pending.ToString();
                pending.Clear();
                AppendLine(new TerminalLine(isError ? TerminalLineKind.Stderr : TerminalLineKind.Stdout, text));
            }
        }
    }

    public void AppendLine(TerminalLine line)
    {
        _lines.AddLast(line);
        _bytes += Encoding.UTF8.GetByteCount(DisplayText(line)) + 1;
        LineAdded?.Invoke(line);
        Trim();
    }

    public void FlushPending()
    {
        if (_pendingOut.Length > 0)
        {
            var text = _pendingOut.ToString();
            _pendingOut.Clear();
            AppendLine(new TerminalLine(TerminalLineKind.Stdout, text));
        }
        if (_pendingErr.Length > 0)
        {
            var text = _pendingErr.ToString();
            _pendingErr.Clear();
            AppendLine(new TerminalLine(TerminalLineKind.Stderr, text));
        }
    }

    private void Trim()
    {
        var removed = 0;
        while ((_lines.Count > MaxLines || _bytes > MaxBytes) && _lines.First is not null)
        {
            var first = _lines.First.Value;
            _lines.RemoveFirst();
            _bytes -= Encoding.UTF8.GetByteCount(DisplayText(first)) + 1;
            removed++;
        }
        if (_bytes < 0) _bytes = 0;
        if (removed == 0) return;
        Truncated = true;
        LinesRemoved?.Invoke(removed);
    }

    public void Clear()
    {
        _lines.Clear();
        _pendingOut.Clear();
        _pendingErr.Clear();
        _bytes = 0;
        Truncated = false;
        Cleared?.Invoke();
    }

    public IReadOnlyList<TerminalLine> Snapshot() => _lines.ToList();

    public string PlainText() => string.Join("\n", _lines.Select(DisplayText));
}
