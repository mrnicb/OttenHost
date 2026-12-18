namespace OttenHost.Core.Models;

/// <summary>
/// Bounded RCON/Telnet command history supporting shell-style Up/Down navigation and draft preservation.
/// </summary>
public sealed class ConsoleCommandHistory
{
    private readonly List<string> _entries = [];
    private readonly int _maxEntries;
    private int _cursor;
    private string _draft = string.Empty;

    public ConsoleCommandHistory(int maxEntries = 100)
    {
        _maxEntries = Math.Max(5, maxEntries);
    }

    public IReadOnlyList<string> Entries => _entries;
    public int Count => _entries.Count;

    public void Record(string? command)
    {
        var trimmed = command?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return;

        if (_entries.Count == 0 || !string.Equals(_entries[^1], trimmed, StringComparison.Ordinal))
        {
            _entries.Add(trimmed);
            if (_entries.Count > _maxEntries)
                _entries.RemoveAt(0);
        }

        _cursor = _entries.Count;
        _draft = string.Empty;
    }

    public string? NavigateUp(string? currentInput)
    {
        if (_entries.Count == 0)
            return null;

        if (_cursor >= _entries.Count)
            _draft = currentInput ?? string.Empty;

        _cursor = Math.Max(0, _cursor - 1);
        return _entries[_cursor];
    }

    public string? NavigateDown()
    {
        if (_entries.Count == 0 || _cursor >= _entries.Count)
            return null;

        _cursor++;
        if (_cursor < _entries.Count)
            return _entries[_cursor];

        var restored = _draft;
        _draft = string.Empty;
        return restored;
    }

    public void Clear()
    {
        _entries.Clear();
        _cursor = 0;
        _draft = string.Empty;
    }
}
